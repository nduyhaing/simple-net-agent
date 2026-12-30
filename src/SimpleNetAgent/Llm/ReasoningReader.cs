using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using OpenAI.Chat;

namespace SimpleNetAgent.Llm;

/// <summary>
/// Picks up a model's thoughts from Ollama, which streams them in a field called "reasoning".
/// The client library only knows the name other servers use, "reasoning_content".
/// </summary>
public sealed class ReasoningReader(IChatClient inner) : DelegatingChatClient(inner)
{
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            if (update.RawRepresentation is StreamingChatCompletionUpdate raw && Read(raw) is { Length: > 0 } thought)
                update.Contents.Add(new TextReasoningContent(thought));
            yield return update;
        }
    }

    internal static string? Read(StreamingChatCompletionUpdate raw)
    {
#pragma warning disable SCME0001 // Reading unknown fields is marked as experimental.
        return raw.Patch.TryGetValue("$.choices[0].delta.reasoning"u8, out string? thought) ? thought : null;
#pragma warning restore SCME0001
    }
}
