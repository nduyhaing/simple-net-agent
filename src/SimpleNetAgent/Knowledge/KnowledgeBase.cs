using Microsoft.Extensions.AI;
using SimpleNetAgent.Data;
using SimpleNetAgent.Llm;

namespace SimpleNetAgent.Knowledge;

public sealed class KnowledgeBase(Store store, IEmbeddingGenerator<string, Embedding<float>> embedder, LlmConnection llm)
{
    private const int BatchSize = 16;

    public async Task<Guid> AddAsync(Guid agentId, string folder, string name, byte[] file, string text, CancellationToken ct)
    {
        var embedded = new List<(string, ReadOnlyMemory<float>)>();
        foreach (var batch in TextChunker.Split(text).Chunk(BatchSize))
        {
            var vectors = await embedder.GenerateAsync(batch, cancellationToken: ct);
            embedded.AddRange(batch.Zip(vectors, (chunk, vector) => (chunk, vector.Vector)));
        }

        var id = Guid.NewGuid();
        await store.AddDocumentAsync(id, agentId, folder, name, file, llm.EmbeddingModel, embedded, ct);
        return id;
    }

    public async Task<List<Passage>> SearchAsync(Guid agentId, string query, CancellationToken ct)
    {
        var vector = await embedder.GenerateVectorAsync(query, cancellationToken: ct);
        return await store.SearchAsync(agentId, llm.EmbeddingModel, query, vector, limit: 4, ct);
    }
}
