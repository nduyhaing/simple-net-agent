using Npgsql;

namespace SimpleNetAgent.Data;

/// <param name="ProtectedToken">The bearer token, encrypted by <see cref="Agents.McpConnector"/>. Null when the server needs none.</param>
public sealed record McpServerRecord(Guid Id, string Name, string Endpoint, string? ProtectedToken);

public sealed partial class Store
{
    private const string McpSchema = """
        CREATE TABLE IF NOT EXISTS mcp_servers (
            id uuid PRIMARY KEY,
            name text NOT NULL,
            endpoint text NOT NULL,
            protected_token text,
            created_at timestamptz NOT NULL DEFAULT now());
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS mcp_servers uuid[] NOT NULL DEFAULT '{}';
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS mcp_tools text[] NOT NULL DEFAULT '{}';
        """;

    public Task<List<McpServerRecord>> ListMcpServersAsync(CancellationToken ct) =>
        QueryAsync("SELECT id, name, endpoint, protected_token FROM mcp_servers ORDER BY created_at, id", ReadMcpServer, ct);

    public async Task<McpServerRecord?> FindMcpServerAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync("SELECT id, name, endpoint, protected_token FROM mcp_servers WHERE id = $1", ReadMcpServer, ct, id)).FirstOrDefault();

    public Task SaveMcpServerAsync(McpServerRecord s, CancellationToken ct) => ExecuteAsync("""
        INSERT INTO mcp_servers (id, name, endpoint, protected_token) VALUES ($1, $2, $3, $4)
        ON CONFLICT (id) DO UPDATE SET name = $2, endpoint = $3, protected_token = $4
        """, ct, s.Id, s.Name, s.Endpoint, s.ProtectedToken);

    /// <summary>Deletes the server and takes it away from the agents that used it.</summary>
    public async Task<bool> DeleteMcpServerAsync(Guid id, CancellationToken ct) => (await QueryAsync("""
        WITH freed AS (UPDATE agents SET mcp_servers = array_remove(mcp_servers, $1) WHERE $1 = ANY (mcp_servers))
        DELETE FROM mcp_servers WHERE id = $1 RETURNING id
        """, r => r.GetGuid(0), ct, id)).Count > 0;

    private static McpServerRecord ReadMcpServer(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3));
}
