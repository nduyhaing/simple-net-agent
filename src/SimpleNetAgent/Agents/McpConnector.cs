using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using ModelContextProtocol.Client;
using SimpleNetAgent.Data;

namespace SimpleNetAgent.Agents;

/// <summary>Opens connections to MCP servers, which offer tools over HTTP.</summary>
public sealed partial class McpConnector(IDataProtectionProvider protection, ILoggerFactory loggers) : IDisposable
{
    // Without redirects, a server cannot pass our token on to another address.
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false });
    private readonly IDataProtector _protector = protection.CreateProtector("mcp-tokens");

    public string Protect(string token) => _protector.Protect(token);

    /// <summary>Connects and lists the tools. The caller disposes the client when it no longer needs them.</summary>
    public async Task<(McpClient Client, IList<McpClientTool> Tools)> ConnectAsync(McpServerRecord server, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        var options = new HttpClientTransportOptions
        {
            Endpoint = new Uri(server.Endpoint),
            TransportMode = HttpTransportMode.StreamableHttp,
        };
        if (server.ProtectedToken is not null)
            options.AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + _protector.Unprotect(server.ProtectedToken) };

        var client = await McpClient.CreateAsync(new HttpClientTransport(options, _http, loggers), loggerFactory: loggers, cancellationToken: timeout.Token);
        try
        {
            return (client, await client.ListToolsAsync(cancellationToken: timeout.Token));
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    /// <summary>Models accept only short, plain tool names; the number keeps equal names from two servers apart.</summary>
    public static string ToolName(int server, string tool)
    {
        var name = $"mcp{server}_{NotAllowed().Replace(tool, "_")}";
        return name.Length <= 64 ? name : name[..64];
    }

    /// <summary>The tools an agent may use on a server, or null for all of them.</summary>
    public static HashSet<string>? ChosenTools(string[]? entries, Guid serverId)
    {
        var prefix = $"{serverId}/";
        var chosen = (entries ?? []).Where(e => e.StartsWith(prefix, StringComparison.Ordinal)).Select(e => e[prefix.Length..]).ToHashSet();
        return chosen.Count == 0 ? null : chosen;
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex("[^a-zA-Z0-9_-]")]
    private static partial Regex NotAllowed();
}
