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
        """;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await ExecuteAsync(Schema, ct);
        await ExecuteAsync(UserSchema, ct);
        await ExecuteAsync(ProviderSchema, ct);
        await ExecuteAsync(McpSchema, ct);
        await ExecuteAsync("""
            INSERT INTO agents (id, name, description, instructions, tools, helpers)
            SELECT $1, 'Assistant', 'General purpose assistant',
                   'You are a helpful assistant. Answer briefly, in the language the user writes in.',
                   ARRAY['current_time', 'calculate'], ARRAY[]::uuid[]
            WHERE NOT EXISTS (SELECT 1 FROM agents)
            """, ct, Guid.NewGuid());
    }

    // ---- Agents ----

    private const string AgentColumns = "id, name, description, instructions, tools, helpers, access, roles, provider_id, model, temperature, mcp_servers";

    public Task<List<AgentRecord>> ListAgentsAsync(CancellationToken ct) =>
        QueryAsync($"SELECT {AgentColumns} FROM agents ORDER BY created_at, id", ReadAgent, ct);

    public async Task<AgentRecord?> FindAgentAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync($"SELECT {AgentColumns} FROM agents WHERE id = $1", ReadAgent, ct, id)).FirstOrDefault();

    public Task SaveAgentAsync(AgentRecord a, CancellationToken ct) => ExecuteAsync("""
        INSERT INTO agents (id, name, description, instructions, tools, helpers, access, roles, provider_id, model, temperature, mcp_servers)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)
        ON CONFLICT (id) DO UPDATE SET name = $2, description = $3, instructions = $4, tools = $5, helpers = $6, access = $7, roles = $8,
            provider_id = $9, model = $10, temperature = $11, mcp_servers = $12
        """, ct, a.Id, a.Name, a.Description, a.Instructions, a.Tools, a.Helpers, a.Access, a.Roles, a.ProviderId, a.Model, a.Temperature,
        a.McpServers ?? []);

    public async Task<bool> DeleteAgentAsync(Guid id, CancellationToken ct) =>
        await ExecuteAsync("DELETE FROM agents WHERE id = $1", ct, id) > 0;

    // ---- Conversations ----

    public Task<List<ConversationRecord>> ListConversationsAsync(Guid agentId, Guid ownerId, CancellationToken ct) =>
        QueryAsync("SELECT id, agent_id, owner_id, title, updated_at FROM conversations WHERE agent_id = $1 AND owner_id = $2 ORDER BY updated_at DESC LIMIT 100",
            ReadConversation, ct, agentId, ownerId);

    public async Task<ConversationRecord?> FindConversationAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync("SELECT id, agent_id, owner_id, title, updated_at FROM conversations WHERE id = $1", ReadConversation, ct, id)).FirstOrDefault();

    public Task CreateConversationAsync(Guid id, Guid agentId, Guid ownerId, string title, CancellationToken ct) =>
        ExecuteAsync("INSERT INTO conversations (id, agent_id, owner_id, title) VALUES ($1, $2, $3, $4)", ct, id, agentId, ownerId, title);

    public async Task<bool> DeleteConversationAsync(Guid id, CancellationToken ct) =>
        await ExecuteAsync("DELETE FROM conversations WHERE id = $1", ct, id) > 0;

    /// <summary>The newest messages, oldest first.</summary>
    public async Task<List<MessageRecord>> ListMessagesAsync(Guid conversationId, int limit, CancellationToken ct)
    {
        var rows = await QueryAsync(
            "SELECT role, content, created_at FROM messages WHERE conversation_id = $1 ORDER BY id DESC LIMIT $2",
            r => new MessageRecord(r.GetString(0), r.GetString(1), r.GetDateTime(2)), ct, conversationId, limit);
        rows.Reverse();
        return rows;
    }

    /// <summary>Saves a question together with its answer, so a failed reply never leaves half a turn behind.</summary>
    public Task AddTurnAsync(Guid conversationId, string question, string answer, CancellationToken ct) => ExecuteAsync("""
        WITH touched AS (UPDATE conversations SET updated_at = now() WHERE id = $1 RETURNING id)
        INSERT INTO messages (conversation_id, role, content)
        SELECT touched.id, turn.role, turn.content
        FROM touched, (VALUES (1, 'user', $2), (2, 'assistant', $3)) AS turn (n, role, content)
        ORDER BY turn.n
        """, ct, conversationId, question, answer);

    // ---- Documents ----

    public Task<List<DocumentRecord>> ListDocumentsAsync(Guid agentId, string embeddingModel, CancellationToken ct) =>
        QueryAsync("""
            SELECT d.id, d.name, (SELECT count(*)::int FROM chunks c WHERE c.document_id = d.id), d.embedding_model = $2, d.created_at
            FROM documents d WHERE d.agent_id = $1 ORDER BY d.created_at DESC
            """,
            r => new DocumentRecord(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetBoolean(3), r.GetDateTime(4)),
            ct, agentId, embeddingModel);

    public async Task AddDocumentAsync(Guid id, Guid agentId, string name, string embeddingModel,
        IReadOnlyList<(string Text, ReadOnlyMemory<float> Vector)> chunks, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var insert = Command("INSERT INTO documents (id, agent_id, name, embedding_model) VALUES ($1, $2, $3, $4)",
            [id, agentId, name, embeddingModel]))
        {
            insert.Connection = connection;
            await insert.ExecuteNonQueryAsync(ct);
        }
        for (var i = 0; i < chunks.Count; i++)
        {
            await using var insert = Command("INSERT INTO chunks (document_id, position, content, embedding) VALUES ($1, $2, $3, $4::text::vector)",
                [id, i, chunks[i].Text, ToLiteral(chunks[i].Vector)]);
            insert.Connection = connection;
            await insert.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    public async Task<bool> DeleteDocumentAsync(Guid agentId, Guid id, CancellationToken ct) =>
        await ExecuteAsync("DELETE FROM documents WHERE id = $1 AND agent_id = $2", ct, id, agentId) > 0;

    public Task<List<Passage>> SearchAsync(Guid agentId, string embeddingModel, ReadOnlyMemory<float> query, int limit, CancellationToken ct) =>
        // MATERIALIZED keeps vectors from other models (and of other sizes) away from the distance operator.
        QueryAsync("""
            WITH candidates AS MATERIALIZED (
                SELECT d.name, c.content, c.embedding
                FROM chunks c JOIN documents d ON d.id = c.document_id
                WHERE d.agent_id = $1 AND d.embedding_model = $2)
            SELECT name, content, 1 - (embedding <=> $3::text::vector) AS score
            FROM candidates ORDER BY score DESC LIMIT $4
            """,
            r => new Passage(r.GetString(0), r.GetString(1), r.GetDouble(2)), ct, agentId, embeddingModel, ToLiteral(query), limit);

    // ---- Plumbing ----

    private static string ToLiteral(ReadOnlyMemory<float> vector) =>
        "[" + string.Join(',', vector.ToArray().Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + "]";

    private static AgentRecord ReadAgent(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<string[]>(4), r.GetFieldValue<Guid[]>(5), r.GetString(6), r.GetFieldValue<string[]>(7),
            r.IsDBNull(8) ? null : r.GetGuid(8), r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetFloat(10), r.GetFieldValue<Guid[]>(11));

    private static ConversationRecord ReadConversation(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetDateTime(4));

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
