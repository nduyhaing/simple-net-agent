using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace SimpleNetAgent.Llm;

/// <summary>Adds up the tokens of one reply, over every model call it takes, including those of helper agents.</summary>
public sealed class UsageMeter
{
    private readonly ConcurrentDictionary<string, (long Input, long Output)> _totals = new();

    public IReadOnlyDictionary<string, (long Input, long Output)> Totals => _totals;

    public void Add(string model, UsageDetails? usage)
    {
        var (input, output) = (usage?.InputTokenCount ?? 0, usage?.OutputTokenCount ?? 0);
        if (input + output > 0)
            _totals.AddOrUpdate(model, (input, output), (_, sum) => (sum.Input + input, sum.Output + output));
    }

    public IChatClient Watch(IChatClient client, string model) => new MeteredClient(client, model, this);

    private sealed class MeteredClient(IChatClient inner, string model, UsageMeter meter) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken);
            meter.Add(model, response.Usage);
            return response;
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                foreach (var usage in update.Contents.OfType<UsageContent>())
                    meter.Add(model, usage.Details);
                yield return update;
            }
        }
    }
}
