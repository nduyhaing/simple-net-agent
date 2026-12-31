using Microsoft.Extensions.AI;
using SimpleNetAgent.Data;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Knowledge;

/// <summary>
/// Reads scanned pages and pictures with the agent's model, in the background because a page can take minutes.
/// Every page is stored once it is read, so after a restart the work goes on where it stopped.
/// </summary>
public sealed class PageReader(Store store, ChatClients clients, KnowledgeBase knowledge, ILogger<PageReader> log) : BackgroundService
{
    private const int Attempts = 2;
    private const int MaxPageTokens = 4000; // Small models sometimes repeat themselves without end.
    private const string Nothing = "NO TEXT";

    private readonly SemaphoreSlim _work = new(0);

    /// <summary>Call this after adding something to read.</summary>
    public void Wake() => _work.Release();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // One page at a time: a local model gains nothing from more, and people still want to chat with it.
                while (await store.NextScanAsync(ct) is { } scan) await ReadAsync(scan, ct);
                await _work.WaitAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Reading pages stopped, trying again soon");
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
            }
        }
    }

    private async Task ReadAsync(ScanRecord scan, CancellationToken ct)
    {
        try
        {
            if (await store.FindAgentAsync(scan.AgentId, ct) is not { } agent) return; // Deleted, and its documents with it.
            if (await store.ReadDocumentFileAsync(scan.AgentId, scan.DocumentId, ct) is not { } file) return;
            foreach (var page in await store.ListUnreadPagesAsync(scan.DocumentId, ct))
            {
                var text = await ReadPageAsync(agent, scan.UserId, file.Content, page, ct);
                if (!await store.SavePageAsync(scan.DocumentId, page, text, ct)) return;
            }
            var pages = await store.ListPagesAsync(scan.DocumentId, ct);
            await knowledge.FinishAsync(scan.DocumentId, DocumentReader.Clean(DocumentReader.Join(pages), "No text was found in this file."), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Document {DocumentId} could not be read", scan.DocumentId);
            await store.FailScanAsync(scan.DocumentId, ex is FormatException ? ex.Message
                : "The model could not read this file. Check that it is running and that it can see pictures.", ct);
        }
    }

    private async Task<string> ReadPageAsync(AgentRecord agent, Guid userId, byte[] file, int page, CancellationToken ct)
    {
        var picture = await Task.Run(() => PagePictures.Render(file, page), ct);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var meter = new UsageMeter();
                using var client = await clients.ForAgentAsync(await clients.PreciseAsync(agent, MaxPageTokens, ct), meter, ct);
                // Streamed, because a slow computer may need longer for a page than the client waits for a complete answer.
                var reply = await client.GetStreamingResponseAsync(
                [
                    new(ChatRole.User,
                    [
                        new TextContent("Copy all text in this picture exactly as it is written, line by line, in its original language. "
                            + $"Do not translate, explain, correct or add anything. If there is no text, reply only with: {Nothing}"),
                        new DataContent(picture, "image/jpeg"),
                    ]),
                ], cancellationToken: ct).ToChatResponseAsync(ct);
                foreach (var (model, tokens) in meter.Totals)
                    await store.AddUsageAsync(userId, agent.Id, model, tokens.Input, tokens.Output, ct);
                return CleanReply(reply.Text, cut: reply.FinishReason == ChatFinishReason.Length);
            }
            catch (Exception ex) when (attempt < Attempts && !ct.IsCancellationRequested)
            {
                log.LogInformation(ex, "Reading a page failed, trying again");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    internal static string CleanReply(string reply, bool cut)
    {
        var text = reply.Replace("\0", "").Trim();
        // Some models put what they copied into a Markdown code block.
        if (text.StartsWith("```") && text.EndsWith("```") && text.IndexOf('\n') is > 0 and var start && start < text.Length - 3)
            text = text[(start + 1)..^3].Trim();
        if (text.Trim('.', '"', '*', ' ').Equals(Nothing, StringComparison.OrdinalIgnoreCase)) return "";
        return cut ? text + "\n[The rest of this page could not be read.]" : text;
    }
}
