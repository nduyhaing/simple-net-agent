using Microsoft.Extensions.AI;
using SimpleNetAgent.Data;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Knowledge;

public sealed class KnowledgeBase(Store store, IEmbeddingGenerator<string, Embedding<float>> embedder, LlmConnection llm)
{
    private const int BatchSize = 16;

    /// <param name="pages">For a document with scanned pages, which <see cref="PageReader"/> completes later.</param>
    public async Task<Guid> AddAsync(
        Guid agentId, Guid addedBy, string folder, string name, byte[] file, string text, IReadOnlyList<string?>? pages, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await store.AddDocumentAsync(id, agentId, addedBy, folder, name, file, llm.EmbeddingModel, await EmbedAsync(text, ct), pages, ct);
        return id;
    }

    public async Task FinishAsync(Guid documentId, string text, CancellationToken ct) =>
        await store.FinishScanAsync(documentId, llm.EmbeddingModel, await EmbedAsync(text, ct), ct);

    private async Task<List<(string, ReadOnlyMemory<float>)>> EmbedAsync(string text, CancellationToken ct)
    {
        var embedded = new List<(string, ReadOnlyMemory<float>)>();
        foreach (var batch in TextChunker.Split(text).Chunk(BatchSize))
        {
            var vectors = await embedder.GenerateAsync(batch, cancellationToken: ct);
            embedded.AddRange(batch.Zip(vectors, (chunk, vector) => (chunk, vector.Vector)));
        }
        return embedded;
    }

    public async Task<List<Passage>> SearchAsync(Guid agentId, string query, CancellationToken ct)
    {
        var vector = await embedder.GenerateVectorAsync(query, cancellationToken: ct);
        return await store.SearchAsync(agentId, llm.EmbeddingModel, query, vector, limit: 4, ct);
    }

    /// <summary>Connections from elsewhere in the documents that belong to the question or to the passages found for it.</summary>
    public Task<List<FoundFact>> SearchFactsAsync(Guid agentId, string query, IReadOnlyList<Passage> passages, CancellationToken ct) =>
        store.SearchFactsAsync(agentId, llm.EmbeddingModel, query, passages, limit: 20, ct);
}
