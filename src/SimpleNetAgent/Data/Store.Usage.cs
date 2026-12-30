namespace SimpleNetAgent.Data;

/// <param name="Name">A day, agent, model or person, depending on the list it is in.</param>
public sealed record UsageRow(string Name, long Replies, long InputTokens, long OutputTokens);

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
        """;

    /// <param name="userId">Null for a guest.</param>
    public Task AddUsageAsync(Guid? userId, Guid agentId, string model, long input, long output, CancellationToken ct) =>
        // The subqueries turn a user or agent deleted during the reply into null instead of an error.
        ExecuteAsync("""
            INSERT INTO usage (user_id, is_guest, agent_id, model, input_tokens, output_tokens)
            VALUES ((SELECT id FROM users WHERE id = $1), $2, (SELECT id FROM agents WHERE id = $3), $4, $5, $6)
            """, ct, userId ?? Guid.Empty, userId is null, agentId, model, input, output);

    public Task<List<UsageRow>> UsageByDayAsync(int days, CancellationToken ct) => UsageAsync("to_char(u.created_at, 'YYYY-MM-DD')", byName: true, days, ct);

    public Task<List<UsageRow>> UsageByAgentAsync(int days, CancellationToken ct) => UsageAsync("coalesce(a.name, '(deleted)')", byName: false, days, ct);

    public Task<List<UsageRow>> UsageByModelAsync(int days, CancellationToken ct) => UsageAsync("u.model", byName: false, days, ct);

    public Task<List<UsageRow>> UsageByUserAsync(int days, CancellationToken ct) =>
        UsageAsync("CASE WHEN u.is_guest THEN '(guests)' ELSE coalesce(p.name, '(deleted)') END", byName: false, days, ct);

    /// <param name="name">SQL from the methods above, never from outside.</param>
    private Task<List<UsageRow>> UsageAsync(string name, bool byName, int days, CancellationToken ct) => QueryAsync($"""
        SELECT name, replies, input, output FROM (
            SELECT {name} AS name, count(*) AS replies, sum(u.input_tokens)::bigint AS input, sum(u.output_tokens)::bigint AS output
            FROM usage u LEFT JOIN agents a ON a.id = u.agent_id LEFT JOIN users p ON p.id = u.user_id
            WHERE u.created_at > now() - make_interval(days => $1) GROUP BY 1) rows
        ORDER BY {(byName ? "name DESC" : "input + output DESC")} LIMIT 100
        """, r => new UsageRow(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)), ct, days);
}
