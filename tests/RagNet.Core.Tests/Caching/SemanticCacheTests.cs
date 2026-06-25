using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using Moq;
using RagNet.Abstractions;
using RagNet.Core.Caching;
using Xunit;

namespace RagNet.Core.Tests.Caching;

public class SemanticCacheTests
{
    private readonly Mock<IEmbeddingGenerator<string, Embedding<float>>> _mockEmbeddings;
    private readonly Mock<VectorStoreCollection<string, CacheRecord>> _mockCollection;

    public SemanticCacheTests()
    {
        _mockEmbeddings = new Mock<IEmbeddingGenerator<string, Embedding<float>>>();
        _mockCollection = new Mock<VectorStoreCollection<string, CacheRecord>>();
    }

    [Fact]
    public async Task GetAsync_WhenHitAndNotExpired_ReturnsResponse()
    {
        // Arrange
        var query = "what is RAG?";
        var vector = new float[] { 0.1f, 0.2f };
        var embedding = new Embedding<float>(vector);
        
        _mockEmbeddings
            .Setup(x => x.GenerateAsync(
                It.IsAny<IEnumerable<string>>(), 
                It.IsAny<EmbeddingGenerationOptions>(), 
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedEmbeddings<Embedding<float>>(new[] { embedding }));

        var expectedResponse = new RagResponse { Answer = "RAG is Retrieval-Augmented Generation" };
        var record = new CacheRecord
        {
            Id = "cache-1",
            QueryVector = vector,
            ResponseJson = System.Text.Json.JsonSerializer.Serialize(expectedResponse),
            CreatedAt = DateTimeOffset.UtcNow
        };

        var searchResult = new VectorSearchResult<CacheRecord>(record, 0.98);
        var searchResults = new[] { searchResult }.ToAsyncEnumerable();

        _mockCollection
            .Setup(x => x.SearchAsync(
                It.Is<ReadOnlyMemory<float>>(v => v.ToArray().SequenceEqual(vector)),
                It.IsAny<int>(),
                It.IsAny<VectorSearchOptions<CacheRecord>>(),
                It.IsAny<CancellationToken>()))
            .Returns(searchResults);

        var cache = new SemanticCache(_mockEmbeddings.Object, _mockCollection.Object, similarityThreshold: 0.95, maxAge: TimeSpan.FromMinutes(10));

        // Act
        var result = await cache.GetAsync(query);

        // Assert
        result.Should().NotBeNull();
        result!.Answer.Should().Be(expectedResponse.Answer);
        _mockCollection.Verify(x => x.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAsync_WhenHitAndExpired_DeletesEntryAndReturnsNull()
    {
        // Arrange
        var query = "what is RAG?";
        var vector = new float[] { 0.1f, 0.2f };
        var embedding = new Embedding<float>(vector);
        
        _mockEmbeddings
            .Setup(x => x.GenerateAsync(
                It.IsAny<IEnumerable<string>>(), 
                It.IsAny<EmbeddingGenerationOptions>(), 
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedEmbeddings<Embedding<float>>(new[] { embedding }));

        var expectedResponse = new RagResponse { Answer = "RAG is Retrieval-Augmented Generation" };
        var record = new CacheRecord
        {
            Id = "cache-expired",
            QueryVector = vector,
            ResponseJson = System.Text.Json.JsonSerializer.Serialize(expectedResponse),
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-15) // Created 15 minutes ago
        };

        var searchResult = new VectorSearchResult<CacheRecord>(record, 0.98);
        var searchResults = new[] { searchResult }.ToAsyncEnumerable();

        _mockCollection
            .Setup(x => x.SearchAsync(
                It.Is<ReadOnlyMemory<float>>(v => v.ToArray().SequenceEqual(vector)),
                It.IsAny<int>(),
                It.IsAny<VectorSearchOptions<CacheRecord>>(),
                It.IsAny<CancellationToken>()))
            .Returns(searchResults);

        _mockCollection
            .Setup(x => x.DeleteAsync(record.Id, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var cache = new SemanticCache(_mockEmbeddings.Object, _mockCollection.Object, similarityThreshold: 0.95, maxAge: TimeSpan.FromMinutes(10));

        // Act
        var result = await cache.GetAsync(query);

        // Assert
        result.Should().BeNull();
        _mockCollection.Verify(x => x.DeleteAsync(record.Id, It.IsAny<CancellationToken>()), Times.Once);
    }
}

internal static class AsyncEnumerableExtensions
{
    public static async IAsyncEnumerable<T> ToAsyncEnumerable<T>(this IEnumerable<T> enumerable)
    {
        foreach (var item in enumerable)
        {
            yield return item;
            await Task.Yield();
        }
    }
}
