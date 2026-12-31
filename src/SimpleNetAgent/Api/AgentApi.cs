using System.Text;
using SimpleNetAgent.Agents;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;
using SimpleNetAgent.Knowledge;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Api;

public static class AgentApi
{
    private const int MaxDocumentBytes = 20_000_000;
    private const int MaxPreview = 200_000;

    public sealed record FolderInput(string? Folder);
    public sealed record TextInput(string? Name, string? Text, string? Folder);
    public sealed record ThingInput(string? Name);
    public sealed record PageInput(string? Address, string? Folder);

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

        // The copy starts as a draft, so that nobody uses it before it is adjusted. Chats stay with the original.
        agents.MapPost("/{id:guid}/copy", async (Guid id, Store store, PageReader reader, CancellationToken ct) =>
        {
            if (await store.FindAgentAsync(id, ct) is not { } original) return Results.NotFound();
            var name = original.Name.Length <= 90 ? original.Name : original.Name[..90].TrimEnd();
            var copy = original with { Id = Guid.NewGuid(), Name = $"{name} (copy)", Published = false };
            await store.SaveAgentAsync(copy, ct);
            await store.CopyDocumentsAsync(id, copy.Id, ct);
            reader.Wake(); // In case some pages are still to be read.
            return Results.Ok(copy);
        });

        signedIn.MapGet("/{id:guid}/conversations", (Guid id, CurrentUser user, Store store, CancellationToken ct) =>
            store.ListConversationsAsync(id, user.Id, ct));

        agents.MapGet("/{id:guid}/documents", (Guid id, Store store, LlmConnection llm, CancellationToken ct) =>
            store.ListDocumentsAsync(id, llm.EmbeddingModel, ct));

        agents.MapPost("/{id:guid}/documents/text", (Guid id, TextInput input, CurrentUser me, Store store, KnowledgeBase knowledge, CancellationToken ct) =>
            AddTextAsync(id, me.Id, input.Folder, store, knowledge, () => Task.FromResult((input.Name?.Trim() ?? "", input.Text ?? "")), ct));

        agents.MapPost("/{id:guid}/documents/page", (Guid id, PageInput input, CurrentUser me, Store store, KnowledgeBase knowledge, WebTools web, CancellationToken ct) =>
            AddTextAsync(id, me.Id, input.Folder, store, knowledge, async () =>
            {
                var address = input.Address?.Trim() ?? "";
                var page = await web.ImportPageAsync(address, ct);
                if (page.Text.Length == 0) throw new FormatException("No text was found on this page. It may need a browser to show its content.");
                return (page.Title.Length == 0 ? new Uri(address).Host : page.Title, $"{page.Title}\nSource: {address}\n\n{page.Text}");
            }, ct));

        // The file is the request body and its name a header. Other websites cannot send such a request with
        // the user's cookie, which they could with a normal form upload.
        agents.MapPost("/{id:guid}/documents", async (Guid id, HttpRequest request, CurrentUser me, Store store, KnowledgeBase knowledge, PageReader reader, CancellationToken ct) =>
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
                var content = file.ToArray();
                var (text, pages) = await Task.Run(() => DocumentReader.ReadWithScans(name, content), ct);
                var added = await knowledge.AddAsync(id, me.Id, folder, name, content, text, pages, ct);
                if (pages is not null) reader.Wake();
                return Results.Ok(new { Id = added });
            }
            catch (FormatException ex)
            {
                return Results.Problem(ex.Message, statusCode: 400);
            }
        });

        // Always sent as a download: opened in the browser, an uploaded web page could act as the administrator.
        agents.MapGet("/{id:guid}/documents/{documentId:guid}/file", async (Guid id, Guid documentId, Store store, CancellationToken ct) =>
            await store.ReadDocumentFileAsync(id, documentId, ct) is { } file
                ? Results.File(file.Content, "application/octet-stream", file.Name) : Results.NotFound());

        // The text the agent works with, which also shows whether a file was read correctly.
        agents.MapGet("/{id:guid}/documents/{documentId:guid}/text", async (Guid id, Guid documentId, Store store, CancellationToken ct) =>
        {
            string text;
            if (await store.FindDocumentPagesAsync(id, documentId, ct) is { Count: > 0 } pages)
                text = string.Join("\n\n", pages.Select((p, i) => p ?? $"[Page {i + 1} is not read yet.]").Where(p => p.Length > 0));
            else if (await store.ReadDocumentFileAsync(id, documentId, ct) is { } file)
            {
                try
                {
                    text = await Task.Run(() => DocumentReader.Read(file.Name, file.Content), ct);
                }
                catch (FormatException ex)
                {
                    return Results.Problem(ex.Message, statusCode: 400);
                }
            }
            else if (await store.ListPassagesAsync(id, documentId, ct) is { Count: > 0 } passages)
                text = string.Join("\n\n[…]\n\n", passages); // From before the app kept the original files.
            else
                return Results.NotFound();
            return Results.Ok(new { Text = text.Length > MaxPreview ? text[..MaxPreview] : text, Shortened = text.Length > MaxPreview });
        });

        agents.MapPost("/{id:guid}/documents/{documentId:guid}/read", async (Guid id, Guid documentId, Store store, PageReader reader, CancellationToken ct) =>
        {
            if (!await store.RetryScanAsync(id, documentId, ct)) return Results.NotFound();
            reader.Wake();
            return Results.NoContent();
        });

        agents.MapGet("/{id:guid}/graph", async (Guid id, Store store, CancellationToken ct) =>
            new { State = await store.GetGraphStateAsync(id, ct), Things = await store.ListGraphThingsAsync(id, ct) });

        agents.MapPost("/{id:guid}/graph/facts", (Guid id, ThingInput input, Store store, CancellationToken ct) =>
            store.ListFactsAboutAsync(id, input.Name ?? "", ct));

        // For a new model, which may find other connections.
        agents.MapDelete("/{id:guid}/graph", async (Guid id, Store store, CancellationToken ct) =>
        {
            await store.ResetGraphAsync(id, ct);
            return Results.NoContent();
        });

        agents.MapPut("/{id:guid}/documents/{documentId:guid}/folder", async (Guid id, Guid documentId, FolderInput input, Store store, CancellationToken ct) =>
            CleanFolder(input.Folder) is not { } folder ? FolderTooLong()
            : await store.MoveDocumentAsync(id, documentId, folder, ct) ? Results.NoContent() : Results.NotFound());

        agents.MapDelete("/{id:guid}/documents/{documentId:guid}", async (Guid id, Guid documentId, Store store, CancellationToken ct) =>
            await store.DeleteDocumentAsync(id, documentId, ct) ? Results.NoContent() : Results.NotFound());
    }

    /// <summary>Adds text that did not come as a file. The text itself becomes the file to download.</summary>
    private static async Task<IResult> AddTextAsync(
        Guid agentId, Guid addedBy, string? folderInput, Store store, KnowledgeBase knowledge, Func<Task<(string Name, string Text)>> read, CancellationToken ct)
    {
        if (CleanFolder(folderInput) is not { } folder)
            return FolderTooLong();
        if (await store.FindAgentAsync(agentId, ct) is null)
            return Results.NotFound();
        try
        {
            var (title, raw) = await read();
            var text = DocumentReader.Clean(raw, "The text is empty.");
            var name = TextFileName(title);
            return Results.Ok(new { Id = await knowledge.AddAsync(agentId, addedBy, folder, name, Encoding.UTF8.GetBytes(text), text, null, ct) });
        }
        catch (FormatException ex)
        {
            return Results.Problem(ex.Message, statusCode: 400);
        }
    }

    internal static string TextFileName(string title)
    {
        var name = string.Join(' ', title.Replace("\0", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0) name = "Untitled";
        if (name.Length > 150) name = name[..150].TrimEnd();
        return name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name : name + ".txt";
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

        if (input.MaxTokens is < 50 or > 100_000)
            return Results.Problem("The longest answer can have 50 to 100,000 tokens.", statusCode: 400);

        var mcpServers = (input.McpServers ?? []).Distinct().ToArray();
        if (mcpServers.Except((await store.ListMcpServersAsync(ct)).Select(s => s.Id)).Any())
            return Results.Problem("That MCP server no longer exists.", statusCode: 400);

        var mcpTools = (input.McpTools ?? []).Where(t => mcpServers.Any(s => t.StartsWith($"{s}/", StringComparison.Ordinal))).Distinct().ToArray();
        if (mcpTools.Length > 500 || mcpTools.Any(t => t.Length > 300))
            return Results.Problem("Those are too many MCP tools, or their names are too long.", statusCode: 400);

        var skills = (input.Skills ?? []).Distinct().ToArray();
        if (skills.Except((await store.ListSkillsAsync(ct)).Select(s => s.Id)).Any())
            return Results.Problem("That skill no longer exists.", statusCode: 400);

        var agent = new AgentRecord(id, input.Name.Trim(), input.Description?.Trim() ?? "", input.Instructions?.Trim() ?? "",
            [.. tools.Distinct()], [.. (input.Helpers ?? []).Where(h => h != id).Distinct()], access, AccountApi.CleanRoles(input.Roles),
            provider?.Id, provider is null ? null : input.Model, input.Temperature, mcpServers, skills, input.Thinking ?? false, input.MaxTokens, input.Published ?? true, mcpTools, input.Cards ?? false, input.Graph ?? false);
        await store.SaveAgentAsync(agent, ct);
        return Results.Ok(agent);
    }
}
