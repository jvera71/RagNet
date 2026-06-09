using Microsoft.Extensions.VectorData;
using RagNet.Core.Caching;

namespace RagNet.Core.Models;

/// <summary>
/// Builds <see cref="VectorStoreCollectionDefinition"/> instances for RagNet's built-in records,
/// allowing the embedding vector dimension to be configured at runtime instead of being fixed by
/// the compile-time <c>[VectorStoreVector]</c> attribute (which defaults to 1536).
/// </summary>
public static class RagNetVectorSchema
{
    /// <summary>
    /// Creates a collection definition for <see cref="DefaultRagVectorRecord"/> with the given vector dimension.
    /// </summary>
    /// <param name="dimensions">Number of dimensions of the embedding vector.</param>
    /// <param name="distanceFunction">Distance function (defaults to cosine similarity).</param>
    public static VectorStoreCollectionDefinition CreateDocumentDefinition(int dimensions, string? distanceFunction = null)
    {
        distanceFunction ??= DistanceFunction.CosineSimilarity;
        return new VectorStoreCollectionDefinition
        {
            Properties =
            {
                new VectorStoreKeyProperty("Id", typeof(string)),
                new VectorStoreDataProperty("Content", typeof(string)) { IsIndexed = true },
                new VectorStoreDataProperty("Source", typeof(string)) { IsIndexed = true },
                new VectorStoreDataProperty("Keywords", typeof(string)) { IsFullTextIndexed = true },
                new VectorStoreDataProperty("Summary", typeof(string)),
                new VectorStoreDataProperty("Section", typeof(string)) { IsIndexed = true },
                new VectorStoreDataProperty("EntitiesJson", typeof(string)),
                new VectorStoreDataProperty("MetadataJson", typeof(string)),
                new VectorStoreVectorProperty("Vector", typeof(ReadOnlyMemory<float>), dimensions)
                {
                    DistanceFunction = distanceFunction
                },
            }
        };
    }

    /// <summary>
    /// Creates a collection definition for <see cref="CacheRecord"/> with the given vector dimension.
    /// </summary>
    /// <param name="dimensions">Number of dimensions of the embedding vector.</param>
    /// <param name="distanceFunction">Distance function (defaults to cosine similarity).</param>
    public static VectorStoreCollectionDefinition CreateCacheDefinition(int dimensions, string? distanceFunction = null)
    {
        distanceFunction ??= DistanceFunction.CosineSimilarity;
        return new VectorStoreCollectionDefinition
        {
            Properties =
            {
                new VectorStoreKeyProperty("Id", typeof(string)),
                new VectorStoreVectorProperty("QueryVector", typeof(ReadOnlyMemory<float>), dimensions)
                {
                    DistanceFunction = distanceFunction
                },
                new VectorStoreDataProperty("ResponseJson", typeof(string)),
                new VectorStoreDataProperty("CreatedAt", typeof(DateTimeOffset)),
            }
        };
    }
}
