using Npgsql;

namespace SimpleNetAgent.Data;

/// <param name="ProtectedKey">The API key, encrypted by <see cref="Llm.ChatClients"/>. Null when the server needs none.</param>
public sealed record ProviderRecord(Guid Id, string Name, string Kind, string Endpoint, string? ProtectedKey, string[] Models);

public sealed partial class Store
{
    private const string ProviderSchema = """
        CREATE TABLE IF NOT EXISTS providers (
            id uuid PRIMARY KEY,
            name text NOT NULL,
            kind text NOT NULL,
            endpoint text NOT NULL,
            protected_key text,
            models text[] NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now());
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS provider_id uuid REFERENCES providers;
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS model text;
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS temperature real;
        """;

    private const string ProviderColumns = "id, name, kind, endpoint, protected_key, models";

    public Task<List<ProviderRecord>> ListProvidersAsync(CancellationToken ct) =>
        QueryAsync($"SELECT {ProviderColumns} FROM providers ORDER BY created_at, id", ReadProvider, ct);

    public async Task<ProviderRecord?> FindProviderAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync($"SELECT {ProviderColumns} FROM providers WHERE id = $1", ReadProvider, ct, id)).FirstOrDefault();

    public Task SaveProviderAsync(ProviderRecord p, CancellationToken ct) => ExecuteAsync("""
        INSERT INTO providers (id, name, kind, endpoint, protected_key, models) VALUES ($1, $2, $3, $4, $5, $6)
        ON CONFLICT (id) DO UPDATE SET name = $2, kind = $3, endpoint = $4, protected_key = $5, models = $6
        """, ct, p.Id, p.Name, p.Kind, p.Endpoint, p.ProtectedKey, p.Models);

    /// <summary>Returns null when agents still use the provider, otherwise whether it existed.</summary>
    public async Task<bool?> DeleteProviderAsync(Guid id, CancellationToken ct)
    {
        try
        {
            return await ExecuteAsync("DELETE FROM providers WHERE id = $1", ct, id) > 0;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return null;
        }
    }

    private static ProviderRecord ReadProvider(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetFieldValue<string[]>(5));
}
