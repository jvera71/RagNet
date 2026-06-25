using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.VectorData;
using RagNet.Abstractions;

namespace RagNet.Core.Caching;

/// <summary>
/// Semantic cache to prevent re-processing semantically similar queries.
/// </summary>
public class SemanticCache
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddings;
    private readonly VectorStoreCollection<string, CacheRecord> _cache;
    private readonly double _similarityThreshold;
    private readonly TimeSpan? _maxAge;
    private readonly ILogger<SemanticCache>? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SemanticCache"/> class.
    /// </summary>
    /// <param name="embeddings">Embedding generator used to vectorize queries.</param>
    /// <param name="cache">Vector collection backing the cache.</param>
    /// <param name="similarityThreshold">Minimum cosine similarity to treat as a hit.</param>
    /// <param name="maxAge">Optional maximum age before a cached entry is considered stale.</param>
    /// <param name="logger">Optional logger.</param>
    public SemanticCache(
        IEmbeddingGenerator<string, Embedding<float>> embeddings,
        VectorStoreCollection<string, CacheRecord> cache,
        double similarityThreshold = 0.95,
        TimeSpan? maxAge = null,
        ILogger<SemanticCache>? logger = null)
    {
        _embeddings = embeddings;
        _cache = cache;
        _similarityThreshold = similarityThreshold;
        _maxAge = maxAge;
        _logger = logger;
    }

    /// <summary>
    /// Retrieves a cached response if a semantically similar (and non-stale) query exists.
    /// </summary>
    public async Task<RagResponse?> GetAsync(string query, CancellationToken ct = default)
    {
        try
        {
            await _cache.EnsureCollectionExistsAsync(cancellationToken: ct);

            var queryVector = await _embeddings.GenerateAsync(query, cancellationToken: ct);

            var searchOptions = new VectorSearchOptions<CacheRecord>();
            var results = _cache.SearchAsync(queryVector.Vector, 1, searchOptions, ct);

            VectorSearchResult<CacheRecord>? bestMatch = null;
            await foreach (var res in results.WithCancellation(ct))
            {
                bestMatch = res;
                break;
            }

            if (bestMatch is null || bestMatch.Score is not double score || score < _similarityThreshold)
            {
                return null; // Cache miss
            }

            // Honor TTL if configured.
            if (_maxAge is not null && DateTimeOffset.UtcNow - bestMatch.Record.CreatedAt > _maxAge)
            {
                _logger?.LogDebug("Semantic cache entry expired for query '{Query}'. Deleting from store.", query);
                try
                {
                    await _cache.DeleteAsync(bestMatch.Record.Id, ct);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Failed to delete expired semantic cache entry '{Id}'.", bestMatch.Record.Id);
                }
                return null;
            }

            return JsonSerializer.Deserialize<RagResponse>(bestMatch.Record.ResponseJson);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Semantic cache lookup failed; treating as miss.");
            return null;
        }
    }

    /// <summary>
    /// Saves a response into the semantic cache.
    /// </summary>
    public async Task SetAsync(string query, RagResponse response, CancellationToken ct = default)
    {
        try
        {
            await _cache.EnsureCollectionExistsAsync(cancellationToken: ct);

            var queryVector = await _embeddings.GenerateAsync(query, cancellationToken: ct);

            await _cache.UpsertAsync(new CacheRecord
            {
                Id = Guid.NewGuid().ToString(),
                QueryVector = queryVector.Vector,
                ResponseJson = JsonSerializer.Serialize(response),
                CreatedAt = DateTimeOffset.UtcNow
            }, cancellationToken: ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Semantic cache write failed; continuing without caching.");
        }
    }
}

/// <summary>
/// Internal record representing a cached RAG response.
/// </summary>
public class CacheRecord
{
    /// <summary>Unique identifier of the cache entry.</summary>
    [VectorStoreKey]
    public string Id { get; set; } = string.Empty;

    /// <summary>Embedding of the original query.</summary>
    [VectorStoreVector(1536, DistanceFunction = DistanceFunction.CosineSimilarity)]
    public ReadOnlyMemory<float> QueryVector { get; set; }

    /// <summary>Serialized cached <see cref="RagResponse"/>.</summary>
    [VectorStoreData]
    public string ResponseJson { get; set; } = string.Empty;

    /// <summary>Timestamp when the entry was created (used for TTL).</summary>
    [VectorStoreData]
    public DateTimeOffset CreatedAt { get; set; }
}
