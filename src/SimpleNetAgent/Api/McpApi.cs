using SimpleNetAgent.Agents;
using SimpleNetAgent.Auth;
using SimpleNetAgent.Data;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Api;

public static class McpApi
{
    /// <param name="Token">Empty keeps the stored token.</param>
    public sealed record McpServerInput(string? Name, string? Endpoint, string? Token);

    public static void MapMcpApi(this IEndpointRouteBuilder app)
    {
        var servers = app.MapGroup("/api/mcp-servers").RequireAuthorization(CurrentUser.AdminPolicy);

        servers.MapGet("/", async (Store store, CancellationToken ct) => (await store.ListMcpServersAsync(ct)).Select(Public));

        servers.MapPost("/", (McpServerInput input, Store store, McpConnector mcp, CancellationToken ct) => SaveAsync(null, input, store, mcp, ct));

        servers.MapPut("/{id:guid}", async (Guid id, McpServerInput input, Store store, McpConnector mcp, CancellationToken ct) =>
            await store.FindMcpServerAsync(id, ct) is { } existing ? await SaveAsync(existing, input, store, mcp, ct) : Results.NotFound());

        servers.MapDelete("/{id:guid}", async (Guid id, Store store, CancellationToken ct) =>
            await store.DeleteMcpServerAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        servers.MapPost("/{id:guid}/tools", async (Guid id, Store store, McpConnector mcp, ILoggerFactory loggers, CancellationToken ct) =>
        {
            if (await store.FindMcpServerAsync(id, ct) is not { } server) return Results.NotFound();
            try
            {
                var (client, tools) = await mcp.ConnectAsync(server, ct);
                await using (client)
                    return Results.Ok(tools.Select(t => new { t.Name, t.Description }).ToArray());
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                loggers.CreateLogger("Mcp").LogWarning(ex, "Testing MCP server {ServerId} failed", id);
                return Results.Problem($"{server.Name} did not answer as an MCP server. Check the address and token.", statusCode: 502);
            }
        });
    }

    private static async Task<IResult> SaveAsync(McpServerRecord? existing, McpServerInput input, Store store, McpConnector mcp, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return Results.Problem("A server needs a name.", statusCode: 400);
        if (!ProviderKinds.IsWebAddress(input.Endpoint))
            return Results.Problem("The address must start with http:// or https:// and have no query.", statusCode: 400);

        var endpoint = input.Endpoint!.Trim();
        var keepsToken = string.IsNullOrWhiteSpace(input.Token);
        // Otherwise a stored token could be read by pointing its entry at another server.
        if (keepsToken && existing?.ProtectedToken is not null && endpoint != existing.Endpoint)
            return Results.Problem("Enter the access token again when you change the address.", statusCode: 400);

        var server = new McpServerRecord(existing?.Id ?? Guid.NewGuid(), input.Name.Trim(), endpoint,
            keepsToken ? existing?.ProtectedToken : mcp.Protect(input.Token!.Trim()));
        await store.SaveMcpServerAsync(server, ct);
        return Results.Ok(Public(server));
    }

    /// <summary>The token never goes back to the browser, only whether there is one.</summary>
    private static object Public(McpServerRecord s) => new { s.Id, s.Name, s.Endpoint, HasToken = s.ProtectedToken is not null };
}
