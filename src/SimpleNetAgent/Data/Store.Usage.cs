namespace SimpleNetAgent.Data;

/// <param name="Name">A day, agent, model or person, depending on the list it is in.</param>
/// <param name="Cost">In US dollars. Null when no model in this row has a price.</param>
public sealed record UsageRow(string Name, long Replies, long InputTokens, long OutputTokens, decimal? Cost);

/// <summary>What a million tokens of a model cost in US dollars. Null when nobody has said so.</summary>
public sealed record ModelPrice(string Model, decimal? Input, decimal? Output);

public sealed partial class Store
{
    private const string UsageSchema = """
        CREATE TABLE IF NOT EXISTS usage (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            user_id uuid REFERENCES users ON DELETE SET NULL,
            is_guest boolean NOT NULL,
            agent_id uuid REFERENCES agents ON DELETE SET NULL,
            model text NOT NULL,
            input_tokens bigint NOT NULL,
            output_tokens bigint NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE INDEX IF NOT EXISTS usage_by_time ON usage (created_at);
        CREATE TABLE IF NOT EXISTS prices (model text PRIMARY KEY, input numeric NOT NULL, output numeric NOT NULL);
        -- Kept with each reply, so that a new price does not change what earlier replies cost.
        ALTER TABLE usage ADD COLUMN IF NOT EXISTS cost numeric;
        """;

    /// <param name="userId">Null for a guest.</param>
    public Task AddUsageAsync(Guid? userId, Guid agentId, string model, long input, long output, CancellationToken ct) =>
        // The subqueries turn a user or agent deleted during the reply into null instead of an error.
        ExecuteAsync("""
            INSERT INTO usage (user_id, is_guest, agent_id, model, input_tokens, output_tokens, cost)
            VALUES ((SELECT id FROM users WHERE id = $1), $2, (SELECT id FROM agents WHERE id = $3), $4, $5, $6,
                    (SELECT (input * $5 + output * $6) / 1000000 FROM prices WHERE model = $4))
            """, ct, userId ?? Guid.Empty, userId is null, agentId, model, input, output);

    public Task<List<UsageRow>> UsageByDayAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
        UsageAsync("to_char(u.created_at AT TIME ZONE 'UTC', 'YYYY-MM-DD')", byName: true, from, to, ct);

    public Task<List<UsageRow>> UsageByAgentAsync(DateOnly from, DateOnly to, CancellationToken ct) => UsageAsync("coalesce(a.name, '(deleted)')", byName: false, from, to, ct);

    public Task<List<UsageRow>> UsageByModelAsync(DateOnly from, DateOnly to, CancellationToken ct) => UsageAsync("u.model", byName: false, from, to, ct);

    public Task<List<UsageRow>> UsageByUserAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
        UsageAsync("CASE WHEN u.is_guest THEN '(guests)' ELSE coalesce(p.name, '(deleted)') END", byName: false, from, to, ct);

    public async Task<UsageRow> UsageTotalAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
        (await UsageAsync("'All'", byName: false, from, to, ct)).FirstOrDefault(new UsageRow("All", 0, 0, 0, null));

    /// <summary>Every model that was used or has a price.</summary>
    public Task<List<ModelPrice>> ListPricesAsync(CancellationToken ct) => QueryAsync("""
        SELECT model, max(input), max(output) FROM (
            SELECT model, input, output FROM prices UNION ALL SELECT DISTINCT model, NULL::numeric, NULL::numeric FROM usage) known
        GROUP BY model ORDER BY model
        """, r => new ModelPrice(r.GetString(0), r.IsDBNull(1) ? null : r.GetDecimal(1), r.IsDBNull(2) ? null : r.GetDecimal(2)), ct);

    /// <summary>Counts from now on, and for earlier replies that had no price yet.</summary>
    public Task SavePriceAsync(string model, decimal input, decimal output, CancellationToken ct) => ExecuteAsync("""
        WITH saved AS (INSERT INTO prices (model, input, output) VALUES ($1, $2, $3) ON CONFLICT (model) DO UPDATE SET input = $2, output = $3)
        UPDATE usage SET cost = ($2 * input_tokens + $3 * output_tokens) / 1000000 WHERE model = $1 AND cost IS NULL
        """, ct, model, input, output);

    /// <summary>What earlier replies cost stays known.</summary>
    public Task DeletePriceAsync(string model, CancellationToken ct) => ExecuteAsync("DELETE FROM prices WHERE model = $1", ct, model);

    /// <param name="name">SQL from the methods above, never from outside.</param>
    private Task<List<UsageRow>> UsageAsync(string name, bool byName, DateOnly from, DateOnly to, CancellationToken ct) => QueryAsync($"""
        SELECT name, replies, input, output, cost FROM (
            SELECT {name} AS name, count(*) AS replies, sum(u.input_tokens)::bigint AS input, sum(u.output_tokens)::bigint AS output,
                   round(sum(u.cost), 6) AS cost
            FROM usage u LEFT JOIN agents a ON a.id = u.agent_id LEFT JOIN users p ON p.id = u.user_id
            WHERE u.created_at >= $1::date::timestamp AT TIME ZONE 'UTC' AND u.created_at < ($2::date + 1)::timestamp AT TIME ZONE 'UTC' GROUP BY 1) rows
        ORDER BY {(byName ? "name DESC" : "input + output DESC")} LIMIT 400
        """, r => new UsageRow(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.IsDBNull(4) ? null : r.GetDecimal(4)), ct, from, to);
}
