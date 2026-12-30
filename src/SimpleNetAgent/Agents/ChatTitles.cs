using Microsoft.Extensions.AI;
using SimpleNetAgent.Data;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Agents;

/// <summary>Names a chat after its first question, or lets the agent's model find something better.</summary>
public sealed class ChatTitles(ChatClients clients)
{
    private const int MaxLength = 60;
    private const int MaxInput = 1000;

    public static string FromQuestion(string question) => Shorten(question.ReplaceLineEndings(" ").Trim());

    /// <summary>Returns null when the model gives nothing usable.</summary>
    public async Task<string?> SuggestAsync(AgentRecord agent, string question, string answer, UsageMeter meter, CancellationToken ct)
    {
        using var client = await clients.ForAgentAsync(agent with { Temperature = null, Thinking = false, MaxTokens = null }, meter, ct);
        var reply = await client.GetResponseAsync(
        [
            new(ChatRole.System, "You name chats. Reply with a title of 2 to 6 words for the chat below, in the language of the question. "
                + "Reply with the title only. Do not answer the question."),
            new(ChatRole.User, $"Question: {Start(question)}\n\nAnswer: {Start(answer)}\n\nTitle:"),
        ], cancellationToken: ct);
        return Clean(reply.Text);

        static string Start(string text) => text.Length <= MaxInput ? text : text[..MaxInput];
    }

    /// <summary>Models like to add quotes, Markdown or "Title:" even when asked not to.</summary>
    internal static string? Clean(string reply)
    {
        var line = reply.Split('\n').Select(l => l.Trim(' ', '\r', '\t', '#', '*', '"', '“', '”', '`')).FirstOrDefault(l => l.Length > 0) ?? "";
        if (line.StartsWith("Title:", StringComparison.OrdinalIgnoreCase)) line = line["Title:".Length..];
        line = line.Trim(' ', '*', '"', '“', '”', '.');
        return line.Length == 0 ? null : Shorten(line);
    }

    private static string Shorten(string line) => line.Length <= MaxLength ? line : line[..(MaxLength - 1)].TrimEnd() + "…";
}
