using System.Text;
using Microsoft.Extensions.AI;
using SimpleNetAgent.Data;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Agents;

/// <summary>
/// Keeps long chats within what a model can read: the older part becomes a summary, the newest messages stay as they are.
/// The full chat stays stored, so people still see everything.
/// </summary>
public sealed class ChatMemory(Store store, ChatClients clients, IHostApplicationLifetime lifetime, ILogger<ChatMemory> log)
{
    /// <summary>How many messages can wait for a summary. Also a safety limit in case summaries keep failing.</summary>
    public const int MaxMessages = 40;
    private const int MaxSummary = 2000;
    private const int ShortMessage = 300;

    /// <summary>What to tell the model about the summarized part, or an empty text, and the last message it covers.</summary>
    public async Task<(string Text, long Until)> RecallAsync(AgentRecord agent, Guid conversationId, CancellationToken ct)
    {
        var (summary, until) = await store.GetSummaryAsync(conversationId, ct);
        if (summary.Length == 0) return ("", 0);
        var written = await store.ListShortQuestionsAsync(conversationId, until, ShortMessage, ct);
        return (Compose(summary, written, await clients.ChatCharactersAsync(agent, ct) / 4), until);
    }

    /// <summary>
    /// Adds the user's own short messages word for word. That is where names and numbers usually are, and small models
    /// lose some of them in a summary.
    /// </summary>
    internal static string Compose(string summary, IEnumerable<string> newestFirst, int room)
    {
        var kept = newestFirst.TakeWhile(m => (room -= m.Length) >= 0).Reverse().ToList();
        var text = $"These are the notes of the earlier part of our chat:\n{summary}";
        return kept.Count == 0 ? text : $"{text}\n\nIn that part I also wrote, word for word:\n" + string.Join('\n', kept.Select(m => "- " + m.ReplaceLineEndings(" ")));
    }

    /// <summary>
    /// Summarizes in the background, so that nobody waits for it. When the next question comes first, or the app stops,
    /// the messages are still there and a later reply tries again.
    /// </summary>
    public void CondenseLater(AgentRecord agent, Guid conversationId, Guid userId) => _ = Task.Run(async () =>
    {
        try
        {
            await CondenseAsync(agent, conversationId, userId, lifetime.ApplicationStopping);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Summarizing chat {ConversationId} failed", conversationId);
        }
    });

    private async Task CondenseAsync(AgentRecord agent, Guid conversationId, Guid userId, CancellationToken ct)
    {
        var limit = await clients.ChatCharactersAsync(agent, ct);
        var (summary, until) = await store.GetSummaryAsync(conversationId, ct);
        var messages = await store.ListMessagesAsync(conversationId, 5 * MaxMessages, ct, after: until);
        var older = CountOlder([.. messages.Select(m => m.Content.Length)], limit);
        if (older == 0) return;

        var text = new StringBuilder();
        if (summary.Length > 0) text.Append($"Notes so far:\n{summary}\n\n");
        foreach (var message in messages.Take(older))
            text.Append($"{(message.Role == "user" ? "User" : "Assistant")}: {Start(message.Content, limit / 4)}\n\n");

        var meter = new UsageMeter();
        using var client = await clients.ForAgentAsync(agent with { Temperature = null, Thinking = false, MaxTokens = null }, meter, ct);
        var reply = await client.GetResponseAsync(
        [
            new(ChatRole.System, "You keep the notes of a chat. Write new notes that replace the old ones, in the language of the chat, in at most 150 words. "
                + "Keep every name, number, date, decision and wish of the user, also those from the notes so far. "
                + "Write only what was really said: never guess, and leave out what is unknown. Write plain sentences and nothing but the notes."),
            new(ChatRole.User, text + "New notes:"),
        ], cancellationToken: ct);
        foreach (var (model, tokens) in meter.Totals)
            await store.AddUsageAsync(userId, agent.Id, model, tokens.Input, tokens.Output, ct);

        if (Start(reply.Text.Trim(), MaxSummary) is { Length: > 0 } notes)
            await store.SaveSummaryAsync(conversationId, until, messages[older - 1].Id, notes, ct);
    }

    /// <summary>
    /// How many of the oldest messages to summarize: none while the chat fits, otherwise all but the newest pairs of
    /// question and answer that fill half the room. The last pair always stays.
    /// </summary>
    internal static int CountOlder(IReadOnlyList<int> lengths, int limit)
    {
        if (lengths.Count <= MaxMessages && lengths.Sum() <= limit) return 0;
        var (kept, room) = (0, limit / 2);
        for (var i = lengths.Count - 2; i >= 0; i -= 2)
        {
            room -= lengths[i] + lengths[i + 1];
            if (kept > 0 && (room < 0 || kept >= MaxMessages / 2)) break;
            kept += 2;
        }
        return Math.Max(0, lengths.Count - kept);
    }

    private static string Start(string text, int length) => text.Length <= length ? text : text[..length] + "…";
}
