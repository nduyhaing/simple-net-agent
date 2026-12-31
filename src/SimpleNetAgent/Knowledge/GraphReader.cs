using Microsoft.Extensions.AI;
using SimpleNetAgent.Data;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Knowledge;

/// <summary>
/// Looks for connections in the documents of agents that ask for it, passage by passage in the background. What is
/// done is stored with each passage, so after a restart the work goes on where it stopped.
/// </summary>
public sealed class GraphReader(Store store, ChatClients clients, ILogger<GraphReader> log) : BackgroundService
{
    private const int MaxTokens = 1000;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(15);

    private const string Instructions = """
        You find connections in a text. Write one per line, exactly like this:
        thing | relation | thing

        For example, "Marie Curie, born in Warsaw, led the Radium Institute" gives:
        Marie Curie | was born in | Warsaw
        Marie Curie | led | Radium Institute

        Things are people, organizations, places, products, dates, amounts and important terms. Name them exactly as the
        text does, in its language. Write the name instead of words such as he, it or the company. Leave out what the text
        does not say. Write at most 15 lines and nothing else. If there is no connection, write NONE.
        """;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var pause = Pause;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // One passage at a time, so that people can still chat with a local model in between.
                while (await store.NextGraphPassageAsync(ct) is { } passage)
                {
                    await ReadAsync(passage, ct);
                    pause = Pause;
                }
                await Task.Delay(pause, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Mostly a model that is not running, so ask less and less often.
                log.LogWarning(ex, "Finding connections failed, trying again in {Pause}", pause);
                await Task.Delay(pause, ct);
                pause = pause * 2 < LongestPause ? pause * 2 : LongestPause;
            }
        }
    }

    private async Task ReadAsync(GraphPassage passage, CancellationToken ct)
    {
        if (await store.FindAgentAsync(passage.AgentId, ct) is not { } agent) return;
        // Counted first, so that a passage which always fails cannot hold up the others.
        await store.CountGraphTryAsync(passage, ct);
        var meter = new UsageMeter();
        using var client = await clients.ForAgentAsync(await clients.PreciseAsync(agent, MaxTokens, ct), meter, ct);
        var reply = await client.GetStreamingResponseAsync(
            [new(ChatRole.System, Instructions), new(ChatRole.User, $"Document: {passage.Document}\n\n{passage.Text}")], cancellationToken: ct).ToChatResponseAsync(ct);
        foreach (var (model, tokens) in meter.Totals)
            await store.AddUsageAsync(passage.UserId, agent.Id, model, tokens.Input, tokens.Output, ct);
        await store.SaveFactsAsync(passage, Facts.Parse(reply.Text, $"{passage.Document}\n{passage.Text}"), ct);
    }
}
