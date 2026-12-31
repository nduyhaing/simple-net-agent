using Npgsql;

namespace SimpleNetAgent.Data;

/// <param name="Rating">1 for good, -1 for bad, 0 when not rated.</param>
/// <param name="Attachments">The names of the files that came with a question.</param>
public sealed record MessageRecord(long Id, string Role, string Content, DateTime CreatedAt, int Rating, string Comment, string Thoughts, string[] Attachments);

/// <param name="MediaType">Null for text, which is stored as UTF-8. Otherwise the type of a picture.</param>
public sealed record Attachment(string Name, string? MediaType, byte[] Content);

public sealed record SearchHit(Guid ConversationId, Guid AgentId, string Title, string Excerpt, DateTime UpdatedAt);

/// <param name="AnswerOnly">True when the link shows one answer with its question instead of the chat.</param>
public sealed record ShareRecord(Guid Id, DateTime CreatedAt, DateTime ExpiresAt, bool AnswerOnly, Guid ConversationId, Guid AgentId, string Title);

public sealed record SharedMessage(string Role, string Content);

public sealed record FeedbackRecord(string Agent, int Rating, string Comment, DateTime RatedAt);

public sealed partial class Store
{
    private const string ConversationSchema = """
        ALTER TABLE messages ADD COLUMN IF NOT EXISTS rating smallint NOT NULL DEFAULT 0;
        ALTER TABLE messages ADD COLUMN IF NOT EXISTS comment text NOT NULL DEFAULT '';
        ALTER TABLE messages ADD COLUMN IF NOT EXISTS rated_at timestamptz;
        ALTER TABLE messages ADD COLUMN IF NOT EXISTS thoughts text NOT NULL DEFAULT '';
        ALTER TABLE conversations ADD COLUMN IF NOT EXISTS summary text NOT NULL DEFAULT '';
        ALTER TABLE conversations ADD COLUMN IF NOT EXISTS summarized_until bigint NOT NULL DEFAULT 0;
        CREATE TABLE IF NOT EXISTS attachments (
            message_id bigint NOT NULL REFERENCES messages ON DELETE CASCADE,
            position int NOT NULL,
            name text NOT NULL,
            media_type text,
            content bytea NOT NULL,
            PRIMARY KEY (message_id, position));
        CREATE TABLE IF NOT EXISTS shares (
            id uuid PRIMARY KEY,
            token_hash bytea NOT NULL UNIQUE,
            conversation_id uuid NOT NULL REFERENCES conversations ON DELETE CASCADE,
            last_message_id bigint NOT NULL,
            expires_at timestamptz NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now());
        -- Set for a link to a single answer: the question it belongs to.
        ALTER TABLE shares ADD COLUMN IF NOT EXISTS first_message_id bigint;
        ALTER TABLE users ADD COLUMN IF NOT EXISTS preferences text NOT NULL DEFAULT '';
        """;

    public Task<List<ConversationRecord>> ListConversationsAsync(Guid agentId, Guid ownerId, CancellationToken ct) =>
        QueryAsync("SELECT id, agent_id, owner_id, title, updated_at FROM conversations WHERE agent_id = $1 AND owner_id = $2 ORDER BY updated_at DESC LIMIT 100",
            ReadConversation, ct, agentId, ownerId);

    public async Task<ConversationRecord?> FindConversationAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync("SELECT id, agent_id, owner_id, title, updated_at FROM conversations WHERE id = $1", ReadConversation, ct, id)).FirstOrDefault();

    public Task CreateConversationAsync(Guid id, Guid agentId, Guid ownerId, string title, CancellationToken ct) =>
        ExecuteAsync("INSERT INTO conversations (id, agent_id, owner_id, title) VALUES ($1, $2, $3, $4)", ct, id, agentId, ownerId, title);

    public Task RenameConversationAsync(Guid id, string title, CancellationToken ct) =>
        ExecuteAsync("UPDATE conversations SET title = $2 WHERE id = $1", ct, id, title);

    /// <summary>Changes the title only while it is still the old one, so a name the owner chose meanwhile stays.</summary>
    public async Task<bool> ReplaceTitleAsync(Guid id, string old, string title, CancellationToken ct) =>
        await ExecuteAsync("UPDATE conversations SET title = $3 WHERE id = $1 AND title = $2", ct, id, old, title) > 0;

    public async Task<bool> DeleteConversationAsync(Guid id, CancellationToken ct) =>
        await ExecuteAsync("DELETE FROM conversations WHERE id = $1", ct, id) > 0;

    /// <summary>The newest messages, oldest first.</summary>
    public async Task<List<MessageRecord>> ListMessagesAsync(Guid conversationId, int limit, CancellationToken ct, long after = 0)
    {
        var rows = await QueryAsync("""
            SELECT id, role, content, created_at, rating, comment, thoughts, ARRAY(SELECT name FROM attachments WHERE message_id = m.id ORDER BY position)
            FROM messages m WHERE conversation_id = $1 AND id > $3 ORDER BY id DESC LIMIT $2
            """,
            r => new MessageRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetDateTime(3), r.GetInt16(4), r.GetString(5), r.GetString(6), r.GetFieldValue<string[]>(7)), ct, conversationId, limit, after);
        rows.Reverse();
        return rows;
    }

    /// <summary>
    /// Saves a question together with its answer, so a failed reply never leaves half a turn behind.
    /// Returns the id of the answer, or null when the conversation was deleted meanwhile.
    /// </summary>
    public async Task<long?> AddTurnAsync(Guid conversationId, string question, string answer, string thoughts, IReadOnlyList<Attachment> attachments, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var ids = new List<long>();
        await using (var insert = Command("""
            WITH touched AS (UPDATE conversations SET updated_at = now() WHERE id = $1 RETURNING id)
            INSERT INTO messages (conversation_id, role, content, thoughts)
            SELECT touched.id, turn.role, turn.content, turn.thoughts
            FROM touched, (VALUES (1, 'user', $2, ''), (2, 'assistant', $3, $4)) AS turn (n, role, content, thoughts)
            ORDER BY turn.n
            RETURNING id
            """, [conversationId, question, answer, thoughts]))
        {
            insert.Connection = connection;
            await using var reader = await insert.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) ids.Add(reader.GetInt64(0));
        }
        if (ids.Count == 0) return null;
        for (var i = 0; i < attachments.Count; i++)
        {
            await using var insert = Command("INSERT INTO attachments (message_id, position, name, media_type, content) VALUES ($1, $2, $3, $4::text, $5)",
                [ids.Min(), i, attachments[i].Name, attachments[i].MediaType, attachments[i].Content]);
            insert.Connection = connection;
            await insert.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return ids.Max();
    }

    /// <summary>The newest files of a chat, newest question first.</summary>
    public Task<List<(long MessageId, Attachment File)>> ListAttachmentsAsync(Guid conversationId, int limit, CancellationToken ct) =>
        QueryAsync("""
            SELECT a.message_id, a.name, a.media_type, a.content FROM attachments a JOIN messages m ON m.id = a.message_id
            WHERE m.conversation_id = $1 ORDER BY a.message_id DESC, a.position LIMIT $2
            """,
            r => (r.GetInt64(0), new Attachment(r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetFieldValue<byte[]>(3))), ct, conversationId, limit);

    // ---- Summaries ----

    /// <summary>The summary of the older part of a chat, and the last message it covers.</summary>
    public async Task<(string Text, long Until)> GetSummaryAsync(Guid conversationId, CancellationToken ct) =>
        (await QueryAsync("SELECT summary, summarized_until FROM conversations WHERE id = $1", r => (r.GetString(0), r.GetInt64(1)), ct, conversationId))
            .FirstOrDefault(("", 0L));

    /// <summary>What the user wrote in short messages of the summarized part, newest first.</summary>
    public Task<List<string>> ListShortQuestionsAsync(Guid conversationId, long until, int maxLength, CancellationToken ct) => QueryAsync("""
        SELECT content FROM messages WHERE conversation_id = $1 AND id <= $2 AND role = 'user' AND length(content) <= $3 ORDER BY id DESC LIMIT 50
        """, r => r.GetString(0), ct, conversationId, until, maxLength);

    /// <summary>Does nothing when another summary was saved meanwhile.</summary>
    public Task SaveSummaryAsync(Guid conversationId, long oldUntil, long until, string summary, CancellationToken ct) =>
        ExecuteAsync("UPDATE conversations SET summary = $4, summarized_until = $3 WHERE id = $1 AND summarized_until = $2", ct, conversationId, oldUntil, until, summary);

    /// <summary>Finds the user's own chats by title or by anything said in them.</summary>
    public Task<List<SearchHit>> SearchConversationsAsync(Guid ownerId, string text, CancellationToken ct)
    {
        var pattern = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        return QueryAsync("""
            SELECT c.id, c.agent_id, c.title,
                   coalesce(substring(m.content FROM greatest(1, strpos(lower(m.content), lower($3)) - 40) FOR 140), ''), c.updated_at
            FROM conversations c
            LEFT JOIN LATERAL (
                SELECT content FROM messages WHERE conversation_id = c.id AND content ILIKE $2 ORDER BY id DESC LIMIT 1) m ON true
            WHERE c.owner_id = $1 AND (c.title ILIKE $2 OR m.content IS NOT NULL)
            ORDER BY c.updated_at DESC LIMIT 30
            """, r => new SearchHit(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetDateTime(4)), ct, ownerId, pattern, text);
    }

    // ---- Ratings ----

    public async Task<bool> RateMessageAsync(long id, Guid ownerId, int rating, string comment, CancellationToken ct) => await ExecuteAsync("""
        UPDATE messages m SET rating = $3, comment = $4, rated_at = now() FROM conversations c
        WHERE m.id = $1 AND m.role = 'assistant' AND c.id = m.conversation_id AND c.owner_id = $2
        """, ct, id, ownerId, (short)rating, comment) > 0;

    /// <summary>What administrators see: the verdict and comment, but not the chat, which stays private to its owner.</summary>
    public Task<List<FeedbackRecord>> ListFeedbackAsync(CancellationToken ct) => QueryAsync("""
        SELECT a.name, m.rating, m.comment, m.rated_at
        FROM messages m JOIN conversations c ON c.id = m.conversation_id JOIN agents a ON a.id = c.agent_id
        WHERE m.rating <> 0 ORDER BY m.rated_at DESC LIMIT 100
        """, r => new FeedbackRecord(r.GetString(0), r.GetInt16(1), r.GetString(2), r.GetDateTime(3)), ct);

    // ---- Share links ----

    /// <summary>Shares the chat as it is now; what is said later stays private. Returns false for an empty chat.</summary>
    public async Task<bool> CreateShareAsync(Guid id, byte[] tokenHash, Guid conversationId, int days, CancellationToken ct) => await ExecuteAsync("""
        INSERT INTO shares (id, token_hash, conversation_id, last_message_id, expires_at)
        SELECT $1, $2, $3, max(id), now() + make_interval(days => $4) FROM messages WHERE conversation_id = $3 HAVING max(id) IS NOT NULL
        """, ct, id, tokenHash, conversationId, days) > 0;

    /// <summary>Shares one answer together with its question. Returns false when the chat has no such answer.</summary>
    public async Task<bool> CreateAnswerShareAsync(Guid id, byte[] tokenHash, Guid conversationId, long answerId, int days, CancellationToken ct) => await ExecuteAsync("""
        INSERT INTO shares (id, token_hash, conversation_id, first_message_id, last_message_id, expires_at)
        SELECT $1, $2, $3, (SELECT max(q.id) FROM messages q WHERE q.conversation_id = $3 AND q.role = 'user' AND q.id < m.id), m.id, now() + make_interval(days => $5)
        FROM messages m WHERE m.id = $4 AND m.conversation_id = $3 AND m.role = 'assistant'
        """, ct, id, tokenHash, conversationId, answerId, days) > 0;

    /// <summary>The links that still work, of one chat or of all chats of their owner.</summary>
    public Task<List<ShareRecord>> ListSharesAsync(Guid ownerId, Guid? conversationId, CancellationToken ct) => QueryAsync("""
        SELECT s.id, s.created_at, s.expires_at, s.first_message_id IS NOT NULL, c.id, c.agent_id, c.title
        FROM shares s JOIN conversations c ON c.id = s.conversation_id
        WHERE c.owner_id = $1 AND ($2::uuid IS NULL OR c.id = $2::uuid) AND s.expires_at > now() ORDER BY s.created_at DESC
        """, r => new ShareRecord(r.GetGuid(0), r.GetDateTime(1), r.GetDateTime(2), r.GetBoolean(3), r.GetGuid(4), r.GetGuid(5), r.GetString(6)), ct, ownerId, conversationId);

    /// <summary>Lets a link that still works end so many days from now.</summary>
    public async Task<bool> ExtendShareAsync(Guid id, Guid ownerId, int days, CancellationToken ct) => await ExecuteAsync("""
        UPDATE shares s SET expires_at = now() + make_interval(days => $3) FROM conversations c
        WHERE s.id = $1 AND c.id = s.conversation_id AND c.owner_id = $2 AND s.expires_at > now()
        """, ct, id, ownerId, days) > 0;

    public async Task<bool> DeleteShareAsync(Guid id, Guid ownerId, CancellationToken ct) => await ExecuteAsync("""
        DELETE FROM shares s USING conversations c WHERE s.id = $1 AND c.id = s.conversation_id AND c.owner_id = $2
        """, ct, id, ownerId) > 0;

    public async Task<(string Title, List<SharedMessage> Messages)?> OpenShareAsync(byte[] tokenHash, CancellationToken ct)
    {
        var found = await QueryAsync("""
            SELECT c.id, c.title, s.last_message_id, coalesce(s.first_message_id, 0) FROM shares s JOIN conversations c ON c.id = s.conversation_id
            WHERE s.token_hash = $1 AND s.expires_at > now()
            """, r => (Id: r.GetGuid(0), Title: r.GetString(1), Last: r.GetInt64(2), First: r.GetInt64(3)), ct, tokenHash);
        if (found is not [var share]) return null;
        // The title can tell what the rest of the chat is about, so a single answer goes without it.
        return (share.First > 0 ? "Shared answer" : share.Title, await QueryAsync(
            "SELECT role, content FROM messages WHERE conversation_id = $1 AND id BETWEEN $2 AND $3 ORDER BY id",
            r => new SharedMessage(r.GetString(0), r.GetString(1)), ct, share.Id, share.First, share.Last));
    }

    // ---- Preferences ----

    public async Task<string> GetPreferencesAsync(Guid userId, CancellationToken ct) =>
        (await QueryAsync("SELECT preferences FROM users WHERE id = $1", r => r.GetString(0), ct, userId)).FirstOrDefault() ?? "";

    public Task SavePreferencesAsync(Guid userId, string preferences, CancellationToken ct) =>
        ExecuteAsync("UPDATE users SET preferences = $2 WHERE id = $1", ct, userId, preferences);

    private static ConversationRecord ReadConversation(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetDateTime(4));
}
