using SimpleNetAgent.Agents;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;
using SimpleNetAgent.Knowledge;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Api;

public static class AgentApi
{
    private const int MaxDocumentBytes = 20_000_000;

    public sealed record FolderInput(string? Folder);

    public static void MapAgentApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/info", (LlmConnection llm, ToolBox toolBox) => new
        {
            llm.Provider,
            llm.ChatModel,
            llm.EmbeddingModel,
            ProviderKinds = ProviderKinds.All,
            Tools = toolBox.All.Values.Select(t => new { t.Name, t.Description }),
        }).RequireAuthorization();

        var signedIn = app.MapGroup("/api/agents").RequireAuthorization();
        var agents = app.MapGroup("/api/agents").RequireAuthorization(CurrentUser.AdminPolicy);

        // Instructions and settings are for administrators; everybody else only needs to pick an agent.
        signedIn.MapGet("/", async (CurrentUser user, Store store, CancellationToken ct) =>
        {
            var all = await store.ListAgentsAsync(ct);
            return user.IsAdmin
                ? Results.Ok(all)
                : Results.Ok(all.Where(user.CanUse).Select(a => new { a.Id, a.Name, a.Description }));
        });

        agents.MapPost("/", (AgentInput input, Store store, ToolBox toolBox, CancellationToken ct) =>
            SaveAsync(Guid.NewGuid(), input, store, toolBox, ct));

        agents.MapPut("/{id:guid}", async (Guid id, AgentInput input, Store store, ToolBox toolBox, CancellationToken ct) =>
            await store.FindAgentAsync(id, ct) is null ? Results.NotFound() : await SaveAsync(id, input, store, toolBox, ct));

        agents.MapDelete("/{id:guid}", async (Guid id, Store store, CancellationToken ct) =>
            await store.DeleteAgentAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        signedIn.MapGet("/{id:guid}/conversations", (Guid id, CurrentUser user, Store store, CancellationToken ct) =>
            store.ListConversationsAsync(id, user.Id, ct));

        agents.MapGet("/{id:guid}/documents", (Guid id, Store store, LlmConnection llm, CancellationToken ct) =>
            store.ListDocumentsAsync(id, llm.EmbeddingModel, ct));

        // The file is the request body and its name a header. Other websites cannot send such a request with
        // the user's cookie, which they could with a normal form upload.
        agents.MapPost("/{id:guid}/documents", async (Guid id, HttpRequest request, Store store, KnowledgeBase knowledge, CancellationToken ct) =>
        {
            var name = Uri.UnescapeDataString(request.Headers["X-File-Name"].ToString()).Trim();
            if (name.Length is 0 or > 200)
                return Results.Problem("A document needs a name of at most 200 characters.", statusCode: 400);
            if (CleanFolder(Uri.UnescapeDataString(request.Headers["X-Folder"].ToString())) is not { } folder)
                return FolderTooLong();
            if (request.ContentLength is null or > MaxDocumentBytes)
                return Results.Problem($"A file can have at most {MaxDocumentBytes / 1_000_000} MB.", statusCode: 413);
            if (await store.FindAgentAsync(id, ct) is null)
                return Results.NotFound();

            using var file = new MemoryStream();
            await request.Body.CopyToAsync(file, ct);
            try
            {
                var text = await Task.Run(() => DocumentReader.Read(name, file.ToArray()), ct);
                return Results.Ok(new { Id = await knowledge.AddAsync(id, folder, name, text, ct) });
            }
            catch (FormatException ex)
            {
                return Results.Problem(ex.Message, statusCode: 400);
            }
        });

        agents.MapPut("/{id:guid}/documents/{documentId:guid}/folder", async (Guid id, Guid documentId, FolderInput input, Store store, CancellationToken ct) =>
            CleanFolder(input.Folder) is not { } folder ? FolderTooLong()
            : await store.MoveDocumentAsync(id, documentId, folder, ct) ? Results.NoContent() : Results.NotFound());

        agents.MapDelete("/{id:guid}/documents/{documentId:guid}", async (Guid id, Guid documentId, Store store, CancellationToken ct) =>
            await store.DeleteDocumentAsync(id, documentId, ct) ? Results.NoContent() : Results.NotFound());

        var conversations = app.MapGroup("/api/conversations").RequireAuthorization();

        conversations.MapGet("/{id:guid}/messages", async (Guid id, CurrentUser user, Store store, CancellationToken ct) =>
            await store.FindConversationAsync(id, ct) is { } c && c.OwnerId == user.Id
                ? Results.Ok(await store.ListMessagesAsync(id, 500, ct))
                : Results.NotFound());

        conversations.MapDelete("/{id:guid}", async (Guid id, CurrentUser user, Store store, CancellationToken ct) =>
            await store.FindConversationAsync(id, ct) is { } c && c.OwnerId == user.Id && await store.DeleteConversationAsync(id, ct) ? Results.NoContent() : Results.NotFound());
    }

    /// <summary>Tidies "a / b/" to "a/b". Returns null when it is too long.</summary>
    internal static string? CleanFolder(string? folder)
    {
        var clean = string.Join('/', (folder ?? "").Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= 200 ? clean : null;
    }

    private static IResult FolderTooLong() => Results.Problem("A folder name can have at most 200 characters.", statusCode: 400);

    private static async Task<IResult> SaveAsync(Guid id, AgentInput input, Store store, ToolBox toolBox, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            return Results.Problem("An agent needs a name.", statusCode: 400);
        var tools = input.Tools ?? [];
        if (tools.FirstOrDefault(t => !toolBox.All.ContainsKey(t)) is { } unknown)
            return Results.Problem($"There is no tool called '{unknown}'.", statusCode: 400);

        var access = input.Access ?? AgentAccess.Members;
        if (!AgentAccess.IsValid(access))
            return Results.Problem($"'{access}' is not a kind of access.", statusCode: 400);

        var provider = input.ProviderId is { } providerId ? await store.FindProviderAsync(providerId, ct) : null;
        if (input.ProviderId is not null && provider is null)
            return Results.Problem("That provider no longer exists.", statusCode: 400);
        if (provider is not null && !provider.Models.Contains(input.Model))
            return Results.Problem($"Choose one of the models of {provider.Name}.", statusCode: 400);
        if (input.Temperature is < 0 or > 2)
            return Results.Problem("The temperature goes from 0 to 2.", statusCode: 400);

        var mcpServers = (input.McpServers ?? []).Distinct().ToArray();
        if (mcpServers.Except((await store.ListMcpServersAsync(ct)).Select(s => s.Id)).Any())
            return Results.Problem("That MCP server no longer exists.", statusCode: 400);

        var skills = (input.Skills ?? []).Distinct().ToArray();
        if (skills.Except((await store.ListSkillsAsync(ct)).Select(s => s.Id)).Any())
            return Results.Problem("That skill no longer exists.", statusCode: 400);

        var agent = new AgentRecord(id, input.Name.Trim(), input.Description?.Trim() ?? "", input.Instructions?.Trim() ?? "",
            [.. tools.Distinct()], [.. (input.Helpers ?? []).Where(h => h != id).Distinct()], access, AccountApi.CleanRoles(input.Roles),
            provider?.Id, provider is null ? null : input.Model, input.Temperature, mcpServers, skills);
        await store.SaveAgentAsync(agent, ct);
        return Results.Ok(agent);
    }
}
