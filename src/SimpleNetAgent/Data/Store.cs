using System.Globalization;
using Npgsql;

namespace SimpleNetAgent.Data;

/// <summary>All SQL lives here. Postgres holds agents, chats and (through pgvector) document embeddings.</summary>
public sealed partial class Store(NpgsqlDataSource db)
{
    private const string Schema = """
        CREATE EXTENSION IF NOT EXISTS vector;
        CREATE TABLE IF NOT EXISTS agents (
            id uuid PRIMARY KEY,
            name text NOT NULL,
            description text NOT NULL,
            instructions text NOT NULL,
            tools text[] NOT NULL,
            helpers uuid[] NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS conversations (
            id uuid PRIMARY KEY,
            agent_id uuid NOT NULL REFERENCES agents ON DELETE CASCADE,
            title text NOT NULL,
            updated_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS messages (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            conversation_id uuid NOT NULL REFERENCES conversations ON DELETE CASCADE,
            role text NOT NULL,
            content text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE INDEX IF NOT EXISTS messages_by_conversation ON messages (conversation_id, id);
        CREATE TABLE IF NOT EXISTS documents (
            id uuid PRIMARY KEY,
            agent_id uuid NOT NULL REFERENCES agents ON DELETE CASCADE,
            name text NOT NULL,
            embedding_model text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now());
        -- The vector column has no fixed size because each embedding model has its own.
        CREATE TABLE IF NOT EXISTS chunks (
            document_id uuid NOT NULL REFERENCES documents ON DELETE CASCADE,
            position int NOT NULL,
            content text NOT NULL,
            embedding vector NOT NULL,
            PRIMARY KEY (document_id, position));
        ALTER TABLE documents ADD COLUMN IF NOT EXISTS folder text NOT NULL DEFAULT '';
        -- "simple" splits words without grammar rules, so it works the same for every language.
        ALTER TABLE chunks ADD COLUMN IF NOT EXISTS words tsvector GENERATED ALWAYS AS (to_tsvector('simple', content)) STORED;
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS thinking boolean NOT NULL DEFAULT false;
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS max_tokens int;
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS published boolean NOT NULL DEFAULT true;
        ALTER TABLE agents ADD COLUMN IF NOT EXISTS cards boolean NOT NULL DEFAULT false;
        CREATE TABLE IF NOT EXISTS document_files (
            document_id uuid PRIMARY KEY REFERENCES documents ON DELETE CASCADE,
            content bytea NOT NULL);
        ALTER TABLE documents ADD COLUMN IF NOT EXISTS state text NOT NULL DEFAULT 'ready';
        ALTER TABLE documents ADD COLUMN IF NOT EXISTS problem text NOT NULL DEFAULT '';
        ALTER TABLE documents ADD COLUMN IF NOT EXISTS added_by uuid;
        -- Only for documents with scanned pages. A page without content still has to be read.
        CREATE TABLE IF NOT EXISTS document_pages (
            document_id uuid NOT NULL REFERENCES documents ON DELETE CASCADE,
            page int NOT NULL,
            content text,
            PRIMARY KEY (document_id, page));
        """;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await ExecuteAsync(Schema, ct);
        await ExecuteAsync(GraphSchema, ct);
        await ExecuteAsync(UserSchema, ct);
        await ExecuteAsync(SettingsSchema, ct);
        await ExecuteAsync(ProviderSchema, ct);
        await ExecuteAsync(McpSchema, ct);
        await ExecuteAsync(SkillSchema, ct);
        await ExecuteAsync(ConversationSchema, ct);
        await ExecuteAsync(UsageSchema, ct);
        await ExecuteAsync("""
            INSERT INTO agents (id, name, description, instructions, tools, helpers)
            SELECT $1, 'Assistant', 'General purpose assistant',
                   'You are a helpful assistant. Answer briefly, in the language the user writes in.',
                   ARRAY['current_time', 'calculate'], ARRAY[]::uuid[]
            WHERE NOT EXISTS (SELECT 1 FROM agents)
            """, ct, Guid.NewGuid());
    }

    // ---- Agents ----

    private const string AgentColumns = "id, name, description, instructions, tools, helpers, access, roles, provider_id, model, temperature, mcp_servers, skills, thinking, max_tokens, published, mcp_tools, cards, graph";

    public Task<List<AgentRecord>> ListAgentsAsync(CancellationToken ct) =>
        QueryAsync($"SELECT {AgentColumns} FROM agents ORDER BY created_at, id", ReadAgent, ct);

    public async Task<AgentRecord?> FindAgentAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync($"SELECT {AgentColumns} FROM agents WHERE id = $1", ReadAgent, ct, id)).FirstOrDefault();

    public Task SaveAgentAsync(AgentRecord a, CancellationToken ct) => ExecuteAsync("""
        INSERT INTO agents (id, name, description, instructions, tools, helpers, access, roles, provider_id, model, temperature, mcp_servers, skills, thinking, max_tokens, published, mcp_tools, cards, graph)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19)
        ON CONFLICT (id) DO UPDATE SET name = $2, description = $3, instructions = $4, tools = $5, helpers = $6, access = $7, roles = $8,
            provider_id = $9, model = $10, temperature = $11, mcp_servers = $12, skills = $13, thinking = $14, max_tokens = $15, published = $16, mcp_tools = $17, cards = $18, graph = $19
        """, ct, a.Id, a.Name, a.Description, a.Instructions, a.Tools, a.Helpers, a.Access, a.Roles, a.ProviderId, a.Model, a.Temperature,
        a.McpServers ?? [], a.Skills ?? [], a.Thinking, a.MaxTokens, a.Published, a.McpTools ?? [], a.Cards, a.Graph);

    public async Task<bool> DeleteAgentAsync(Guid id, CancellationToken ct) =>
        await ExecuteAsync("DELETE FROM agents WHERE id = $1", ct, id) > 0;

    /// <summary>Copies the documents of an agent to another one, passages and vectors included, so nothing is indexed again.</summary>
    public async Task CopyDocumentsAsync(Guid fromAgentId, Guid toAgentId, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await RunAsync("CREATE TEMP TABLE copies ON COMMIT DROP AS SELECT id AS old_id, gen_random_uuid() AS new_id FROM documents WHERE agent_id = $1", fromAgentId);
        await RunAsync("""
            INSERT INTO documents (id, agent_id, folder, name, embedding_model, created_at, state, problem, added_by)
            SELECT new_id, $1, folder, name, embedding_model, created_at, state, problem, added_by FROM documents JOIN copies ON old_id = id
            """, toAgentId);
        await RunAsync("INSERT INTO document_files (document_id, content) SELECT new_id, content FROM document_files JOIN copies ON old_id = document_id");
        await RunAsync("INSERT INTO document_pages (document_id, page, content) SELECT new_id, page, content FROM document_pages JOIN copies ON old_id = document_id");
        await RunAsync("INSERT INTO chunks (document_id, position, content, embedding, graphed) SELECT new_id, position, content, embedding, graphed FROM chunks JOIN copies ON old_id = document_id");
        await RunAsync("""
            INSERT INTO facts (document_id, position, subject, relation, object, subject_key, object_key)
            SELECT new_id, f.position, subject, relation, object, subject_key, object_key
            FROM facts f JOIN copies ON old_id = f.document_id JOIN chunks c ON c.document_id = new_id AND c.position = f.position WHERE c.graphed
            """);
        await transaction.CommitAsync(ct);

        async Task RunAsync(string sql, params object?[] args)
        {
            await using var command = Command(sql, args);
            command.Connection = connection;
            await command.ExecuteNonQueryAsync(ct);
        }
    }

    // ---- Documents ----

    public Task<List<DocumentRecord>> ListDocumentsAsync(Guid agentId, string embeddingModel, CancellationToken ct) =>
        QueryAsync("""
            SELECT d.id, d.folder, d.name, (SELECT count(*)::int FROM chunks c WHERE c.document_id = d.id), d.embedding_model = $2, d.created_at,
                   EXISTS (SELECT 1 FROM document_files f WHERE f.document_id = d.id), d.state, d.problem,
                   (SELECT count(*)::int FROM document_pages p WHERE p.document_id = d.id AND p.content IS NULL)
            FROM documents d WHERE d.agent_id = $1 ORDER BY lower(d.folder), d.created_at DESC
            """,
            r => new DocumentRecord(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4), r.GetDateTime(5), r.GetBoolean(6),
                r.GetString(7), r.GetString(8), r.GetInt32(9)),
            ct, agentId, embeddingModel);

    public async Task<(string Name, byte[] Content)?> ReadDocumentFileAsync(Guid agentId, Guid id, CancellationToken ct) =>
        await QueryAsync("SELECT d.name, f.content FROM documents d JOIN document_files f ON f.document_id = d.id WHERE d.id = $1 AND d.agent_id = $2",
            r => (r.GetString(0), r.GetFieldValue<byte[]>(1)), ct, id, agentId) is [var file] ? file : null;

    public Task<List<string>> ListPassagesAsync(Guid agentId, Guid documentId, CancellationToken ct) => QueryAsync(
        "SELECT c.content FROM chunks c JOIN documents d ON d.id = c.document_id WHERE d.id = $1 AND d.agent_id = $2 ORDER BY c.position",
        r => r.GetString(0), ct, documentId, agentId);

    /// <param name="pages">For a document with scanned pages: the text of each page, null for those still to be read.</param>
    public async Task AddDocumentAsync(Guid id, Guid agentId, Guid addedBy, string folder, string name, byte[] file, string embeddingModel,
        IReadOnlyList<(string Text, ReadOnlyMemory<float> Vector)> chunks, IReadOnlyList<string?>? pages, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var insert = Command("INSERT INTO documents (id, agent_id, folder, name, embedding_model, added_by, state) VALUES ($1, $2, $3, $4, $5, $6, $7)",
            [id, agentId, folder, name, embeddingModel, addedBy, pages is null ? ScanState.Ready : ScanState.Reading]))
        {
            insert.Connection = connection;
            await insert.ExecuteNonQueryAsync(ct);
        }
        await using (var insert = Command("INSERT INTO document_files (document_id, content) VALUES ($1, $2)", [id, file]))
        {
            insert.Connection = connection;
            await insert.ExecuteNonQueryAsync(ct);
        }
        for (var i = 0; i < (pages?.Count ?? 0); i++)
        {
            await using var insert = Command("INSERT INTO document_pages (document_id, page, content) VALUES ($1, $2, $3::text)", [id, i, pages![i]]);
            insert.Connection = connection;
            await insert.ExecuteNonQueryAsync(ct);
        }
        await InsertChunksAsync(connection, id, chunks, ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task InsertChunksAsync(
        NpgsqlConnection connection, Guid id, IReadOnlyList<(string Text, ReadOnlyMemory<float> Vector)> chunks, CancellationToken ct)
    {
        for (var i = 0; i < chunks.Count; i++)
        {
            await using var insert = Command("INSERT INTO chunks (document_id, position, content, embedding) VALUES ($1, $2, $3, $4::text::vector)",
                [id, i, chunks[i].Text, ToLiteral(chunks[i].Vector)]);
            insert.Connection = connection;
            await insert.ExecuteNonQueryAsync(ct);
        }
    }

    // ---- Scanned pages ----

    public async Task<ScanRecord?> NextScanAsync(CancellationToken ct) =>
        (await QueryAsync("SELECT id, agent_id, coalesce(added_by, gen_random_uuid()) FROM documents WHERE state = 'reading' ORDER BY created_at, id LIMIT 1",
            r => new ScanRecord(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2)), ct)).FirstOrDefault();

    public Task<List<int>> ListUnreadPagesAsync(Guid documentId, CancellationToken ct) =>
        QueryAsync("SELECT page FROM document_pages WHERE document_id = $1 AND content IS NULL ORDER BY page", r => r.GetInt32(0), ct, documentId);

    public Task<List<string?>> ListPagesAsync(Guid documentId, CancellationToken ct) =>
        QueryAsync("SELECT content FROM document_pages WHERE document_id = $1 ORDER BY page", r => r.IsDBNull(0) ? null : r.GetString(0), ct, documentId);

    public Task<List<string?>> FindDocumentPagesAsync(Guid agentId, Guid documentId, CancellationToken ct) => QueryAsync(
        "SELECT p.content FROM document_pages p JOIN documents d ON d.id = p.document_id WHERE d.id = $1 AND d.agent_id = $2 ORDER BY p.page",
        r => r.IsDBNull(0) ? null : r.GetString(0), ct, documentId, agentId);

    /// <returns>False when the document is gone.</returns>
    public async Task<bool> SavePageAsync(Guid documentId, int page, string text, CancellationToken ct) =>
        await ExecuteAsync("UPDATE document_pages SET content = $3 WHERE document_id = $1 AND page = $2", ct, documentId, page, text) > 0;

    public Task FailScanAsync(Guid documentId, string problem, CancellationToken ct) =>
        ExecuteAsync("UPDATE documents SET state = 'failed', problem = $2 WHERE id = $1", ct, documentId, problem);

    /// <summary>Lets the pages that are still unread be read again, or all of them when nothing was found the first time.</summary>
    public async Task<bool> RetryScanAsync(Guid agentId, Guid documentId, CancellationToken ct) => (await QueryAsync("""
        WITH retried AS (
            UPDATE documents SET state = 'reading', problem = '' WHERE id = $1 AND agent_id = $2 AND state = 'failed' RETURNING id),
        emptied AS (
            UPDATE document_pages SET content = NULL WHERE document_id IN (SELECT id FROM retried)
                AND NOT EXISTS (SELECT 1 FROM document_pages WHERE document_id = $1 AND content <> ''))
        SELECT id FROM retried
        """, r => r.GetGuid(0), ct, documentId, agentId)).Count > 0;

    /// <summary>Replaces what can be searched with the passages of the complete text.</summary>
    public async Task FinishScanAsync(Guid documentId, string embeddingModel, IReadOnlyList<(string Text, ReadOnlyMemory<float> Vector)> chunks, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var update = Command("UPDATE documents SET state = 'ready', problem = '', embedding_model = $2 WHERE id = $1", [documentId, embeddingModel]);
        update.Connection = connection;
        if (await update.ExecuteNonQueryAsync(ct) == 0) return; // Deleted in the meantime.
        await using var clear = Command("DELETE FROM chunks WHERE document_id = $1", [documentId]);
        clear.Connection = connection;
        await clear.ExecuteNonQueryAsync(ct);
        await InsertChunksAsync(connection, documentId, chunks, ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<bool> MoveDocumentAsync(Guid agentId, Guid id, string folder, CancellationToken ct) =>
        await ExecuteAsync("UPDATE documents SET folder = $3 WHERE id = $1 AND agent_id = $2", ct, id, agentId, folder) > 0;

    public async Task<bool> DeleteDocumentAsync(Guid agentId, Guid id, CancellationToken ct) =>
        await ExecuteAsync("DELETE FROM documents WHERE id = $1 AND agent_id = $2", ct, id, agentId) > 0;

    /// <summary>
    /// Ranks passages by meaning (vectors) and by shared words (names, codes), then adds up 1 / (60 + rank) from
    /// both lists. Working with ranks avoids having to compare two unrelated kinds of score.
    /// </summary>
    public Task<List<Passage>> SearchAsync(Guid agentId, string embeddingModel, string query, ReadOnlyMemory<float> vector, int limit, CancellationToken ct) =>
        // MATERIALIZED keeps vectors from other models (and of other sizes) away from the distance operator.
        QueryAsync("""
            WITH candidates AS MATERIALIZED (
                SELECT CASE d.folder WHEN '' THEN d.name ELSE d.folder || '/' || d.name END AS name,
                       c.document_id, c.position, c.content, c.embedding, c.words
                FROM chunks c JOIN documents d ON d.id = c.document_id
                WHERE d.agent_id = $1 AND d.embedding_model = $2),
            wanted AS (SELECT replace(plainto_tsquery('simple', $4)::text, ' & ', ' | ')::tsquery AS any_word),
            by_meaning AS (
                SELECT document_id, position, row_number() OVER (ORDER BY embedding <=> $3::text::vector) AS place
                FROM candidates ORDER BY place LIMIT 30),
            by_words AS (
                SELECT document_id, position, row_number() OVER (ORDER BY ts_rank(words, any_word) DESC) AS place
                FROM candidates, wanted WHERE words @@ any_word ORDER BY place LIMIT 30),
            ranked AS (
                SELECT document_id, position,
                       (coalesce(1.0 / (60 + m.place), 0) + coalesce(1.0 / (60 + w.place), 0))::float8 AS score
                FROM by_meaning m FULL JOIN by_words w USING (document_id, position))
            SELECT name, content, score, document_id, position
            FROM ranked JOIN candidates USING (document_id, position) ORDER BY score DESC LIMIT $5
            """,
            r => new Passage(r.GetString(0), r.GetString(1), r.GetDouble(2), r.GetGuid(3), r.GetInt32(4)), ct, agentId, embeddingModel, ToLiteral(vector), query, limit);

    // ---- Plumbing ----

    private static string ToLiteral(ReadOnlyMemory<float> vector) =>
        "[" + string.Join(',', vector.ToArray().Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + "]";

    private static AgentRecord ReadAgent(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<string[]>(4), r.GetFieldValue<Guid[]>(5), r.GetString(6), r.GetFieldValue<string[]>(7),
            r.IsDBNull(8) ? null : r.GetGuid(8), r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetFloat(10), r.GetFieldValue<Guid[]>(11), r.GetFieldValue<Guid[]>(12), r.GetBoolean(13),
            r.IsDBNull(14) ? null : r.GetInt32(14), r.GetBoolean(15), r.GetFieldValue<string[]>(16), r.GetBoolean(17), r.GetBoolean(18));

    private static NpgsqlCommand Command(string sql, object?[] args)
    {
        var command = new NpgsqlCommand(sql);
        foreach (var arg in args)
            command.Parameters.Add(new NpgsqlParameter { Value = arg ?? DBNull.Value });
        return command;
    }

    private async Task<int> ExecuteAsync(string sql, CancellationToken ct, params object?[] args)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var command = Command(sql, args);
        command.Connection = connection;
        return await command.ExecuteNonQueryAsync(ct);
    }

    private async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> read, CancellationToken ct, params object?[] args)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var command = Command(sql, args);
        command.Connection = connection;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(ct))
            rows.Add(read(reader));
        return rows;
    }
}
