using SimpleNetAgent.Knowledge;

namespace SimpleNetAgent.Data;

/// <summary>Two things a passage names and how they are connected.</summary>
public sealed record Fact(string Subject, string Relation, string Object);

public sealed record FoundFact(string Subject, string Relation, string Object, string Document);

public sealed record GraphPassage(Guid DocumentId, int Position, string Text, string Document, Guid AgentId, Guid UserId);

public sealed record GraphThing(string Name, long Facts);

/// <param name="Failed">Passages the model could not read after several tries.</param>
public sealed record GraphState(int Passages, int Read, int Failed);

/// <summary>
/// The knowledge graph of an agent. Only the connections are stored; a thing exists by being part of one, and the same
/// name in several documents is the same thing.
/// </summary>
public sealed partial class Store
{
    private const int GraphTries = 5;

    private const string GraphSchema = """
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS graph boolean NOT NULL DEFAULT false;
        ALTER TABLE chunks ADD COLUMN IF NOT EXISTS graphed boolean NOT NULL DEFAULT false;
        ALTER TABLE chunks ADD COLUMN IF NOT EXISTS graph_tries smallint NOT NULL DEFAULT 0;
        CREATE TABLE IF NOT EXISTS facts (
            document_id uuid NOT NULL,
            position int NOT NULL,
            subject text NOT NULL,
            relation text NOT NULL,
            object text NOT NULL,
            subject_key text NOT NULL,
            object_key text NOT NULL,
            FOREIGN KEY (document_id, position) REFERENCES chunks ON DELETE CASCADE);
        CREATE INDEX IF NOT EXISTS facts_by_passage ON facts (document_id, position);
        """;

    public async Task<GraphPassage?> NextGraphPassageAsync(CancellationToken ct) => (await QueryAsync("""
        SELECT c.document_id, c.position, c.content, d.name, d.agent_id, coalesce(d.added_by, gen_random_uuid())
        FROM agents a JOIN documents d ON d.agent_id = a.id JOIN chunks c ON c.document_id = d.id
        WHERE a.graph AND d.state <> 'reading' AND NOT c.graphed AND c.graph_tries < $1
        ORDER BY c.graph_tries, d.created_at, d.id, c.position LIMIT 1
        """, r => new GraphPassage(r.GetGuid(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetGuid(4), r.GetGuid(5)), ct, GraphTries)).FirstOrDefault();

    public Task CountGraphTryAsync(GraphPassage p, CancellationToken ct) =>
        ExecuteAsync("UPDATE chunks SET graph_tries = graph_tries + 1 WHERE document_id = $1 AND position = $2", ct, p.DocumentId, p.Position);

    /// <summary>Does nothing when the passage was deleted, replaced or already read meanwhile.</summary>
    public Task SaveFactsAsync(GraphPassage p, IReadOnlyList<Fact> facts, CancellationToken ct) => ExecuteAsync("""
        WITH done AS (
            UPDATE chunks SET graphed = true WHERE document_id = $1 AND position = $2 AND content = $3 AND NOT graphed RETURNING document_id, position)
        INSERT INTO facts (document_id, position, subject, relation, object, subject_key, object_key)
        SELECT done.document_id, done.position, f.* FROM done, unnest($4::text[], $5::text[], $6::text[], $7::text[], $8::text[]) AS f
        """, ct, p.DocumentId, p.Position, p.Text,
        facts.Select(f => f.Subject).ToArray(), facts.Select(f => f.Relation).ToArray(), facts.Select(f => f.Object).ToArray(),
        facts.Select(f => Facts.Key(f.Subject)).ToArray(), facts.Select(f => Facts.Key(f.Object)).ToArray());

    /// <summary>Forgets the connections of an agent, so that all its passages are read again.</summary>
    public async Task ResetGraphAsync(Guid agentId, CancellationToken ct) => await ExecuteAsync("""
        WITH gone AS (DELETE FROM facts WHERE document_id IN (SELECT id FROM documents WHERE agent_id = $1))
        UPDATE chunks SET graphed = false, graph_tries = 0 WHERE document_id IN (SELECT id FROM documents WHERE agent_id = $1)
        """, ct, agentId);

    public async Task<GraphState> GetGraphStateAsync(Guid agentId, CancellationToken ct) => (await QueryAsync("""
        SELECT count(*)::int, (count(*) FILTER (WHERE c.graphed))::int, (count(*) FILTER (WHERE NOT c.graphed AND c.graph_tries >= $2))::int
        FROM chunks c JOIN documents d ON d.id = c.document_id WHERE d.agent_id = $1
        """, r => new GraphState(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2)), ct, agentId, GraphTries))[0];

    /// <summary>The things with the most connections, under the spelling that is used most.</summary>
    public Task<List<GraphThing>> ListGraphThingsAsync(Guid agentId, CancellationToken ct) => QueryAsync("""
        SELECT mode() WITHIN GROUP (ORDER BY name), count(*) FROM (
            SELECT f.subject AS name, f.subject_key AS key FROM facts f JOIN documents d ON d.id = f.document_id WHERE d.agent_id = $1
            UNION ALL SELECT f.object, f.object_key FROM facts f JOIN documents d ON d.id = f.document_id WHERE d.agent_id = $1) named
        GROUP BY key ORDER BY 2 DESC, 1 LIMIT 1000
        """, r => new GraphThing(r.GetString(0), r.GetInt64(1)), ct, agentId);

    public Task<List<FoundFact>> ListFactsAboutAsync(Guid agentId, string name, CancellationToken ct) => QueryAsync("""
        SELECT min(f.subject), min(f.relation), min(f.object), string_agg(DISTINCT d.name, ', ')
        FROM facts f JOIN documents d ON d.id = f.document_id
        WHERE d.agent_id = $1 AND $2 IN (f.subject_key, f.object_key)
        GROUP BY f.subject_key, lower(f.relation), f.object_key ORDER BY count(*) DESC, 1, 3 LIMIT 100
        """, ReadFact, ct, agentId, Facts.Key(name));

    /// <summary>
    /// Finds connections that the passages alone do not show: about things the question names, then about things in the
    /// passages, then one step further from what the question names. Those from the passages themselves are left out.
    /// </summary>
    public Task<List<FoundFact>> SearchFactsAsync(Guid agentId, string embeddingModel, string query, IReadOnlyList<Passage> passages, int limit, CancellationToken ct) => QueryAsync("""
        WITH own AS MATERIALIZED (
            SELECT f.*, CASE d.folder WHEN '' THEN d.name ELSE d.folder || '/' || d.name END AS document
            FROM facts f JOIN documents d ON d.id = f.document_id WHERE d.agent_id = $1 AND d.embedding_model = $2),
        shown AS (SELECT * FROM unnest($4::uuid[], $5::int[]) AS s (document_id, position)),
        named AS (
            SELECT key FROM (SELECT subject_key AS key FROM own UNION SELECT object_key FROM own) things
            WHERE strpos(' ' || $3 || ' ', ' ' || key || ' ') > 0),
        reached AS (
            SELECT key, 0 AS far FROM named
            UNION ALL SELECT unnest(ARRAY[subject_key, object_key]), 1 FROM own JOIN shown USING (document_id, position)
            UNION ALL SELECT unnest(ARRAY[subject_key, object_key]), 2 FROM own WHERE subject_key IN (SELECT key FROM named) OR object_key IN (SELECT key FROM named)),
        nearest AS (SELECT key, min(far) AS far FROM reached GROUP BY key),
        wanted AS (SELECT replace(plainto_tsquery('simple', $3)::text, ' & ', ' | ')::tsquery AS any_word),
        found AS (
            SELECT DISTINCT ON (o.subject_key, lower(o.relation), o.object_key) o.subject, o.relation, o.object, o.document, n.far,
                   ts_rank(to_tsvector('simple', o.subject || ' ' || o.relation || ' ' || o.object), any_word) AS fit
            FROM own o CROSS JOIN wanted JOIN nearest n ON n.key IN (o.subject_key, o.object_key)
            WHERE (o.document_id, o.position) NOT IN (SELECT document_id, position FROM shown)
            ORDER BY o.subject_key, lower(o.relation), o.object_key, n.far)
        SELECT subject, relation, object, document FROM found ORDER BY far, fit DESC, subject, object LIMIT $6
        """, ReadFact, ct, agentId, embeddingModel, Facts.Key(query), passages.Select(p => p.DocumentId).ToArray(), passages.Select(p => p.Position).ToArray(), limit);

    private static FoundFact ReadFact(Npgsql.NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3));
}
