using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using RagNet.Abstractions;
using RagNet.Core.Models;

namespace RagNet.Core.Retrieval.Retrievers;

/// <summary>
/// Retrieves documents based on vector similarity search using MEVD.
/// </summary>
public class VectorRetriever<TRecord> : IRetriever where TRecord : class
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly VectorStoreCollection<string, TRecord> _collection;
    private readonly IRagDocumentMapper<TRecord> _mapper;

    /// <summary>
    /// Initializes a new instance of the <see cref="VectorRetriever{TRecord}"/> class.
    /// </summary>
    public VectorRetriever(
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        VectorStoreCollection<string, TRecord> collection,
        IRagDocumentMapper<TRecord> mapper)
    {
        _embeddingGenerator = embeddingGenerator;
        _collection = collection;
        _mapper = mapper;
    }

    /// <summary>
    /// Searches for and returns the most relevant documents for the given query using vector similarity.
    /// </summary>
    public async Task<IEnumerable<RagDocument>> RetrieveAsync(string query, int topK, CancellationToken ct = default)
    {
        // 1. Generate query embedding
        var queryEmbedding = await _embeddingGenerator.GenerateAsync(query, cancellationToken: ct);

        // 2. Search for similar vectors in MEVD
        var searchResults = _collection.SearchAsync(
            queryEmbedding.Vector,
            topK,
            new VectorSearchOptions<TRecord>(),
            ct);

        // 3. Map results to RagDocument
        var results = new List<RagDocument>();
        await foreach (var result in searchResults.WithCancellation(ct))
        {
            var doc = _mapper.FromRecord(result.Record);
            
            // Include score in Metadata["_score"]
            var newMetadata = new Dictionary<string, object>(doc.Metadata)
            {
                ["_score"] = result.Score ?? 0.0
            };

            results.Add(doc with { Metadata = newMetadata });
        }

        return results;
    }
}

/// <summary>
/// Retrieves documents based on vector similarity search using MEVD (DefaultRagVectorRecord version).
/// </summary>
public class VectorRetriever : VectorRetriever<DefaultRagVectorRecord>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VectorRetriever"/> class.
    /// </summary>
    public VectorRetriever(
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        VectorStoreCollection<string, DefaultRagVectorRecord> collection,
        IRagDocumentMapper<DefaultRagVectorRecord> mapper)
        : base(embeddingGenerator, collection, mapper)
    {
    }
}
