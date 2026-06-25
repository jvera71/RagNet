using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Moq;
using RagNet.Abstractions;
using RagNet.Core.Ingestion.Chunkers;
using RagNet.Core.Options;
using Xunit;

namespace RagNet.Core.Tests.Ingestion.Chunkers;

public class EmbeddingSimilarityChunkerTests
{
    [Fact]
    public async Task ChunkAsync_BatchesEmbeddingGeneration()
    {
        // Arrange
        var mockGenerator = new Mock<IEmbeddingGenerator<string, Embedding<float>>>();
        
        mockGenerator
            .Setup(x => x.GenerateAsync(
                It.IsAny<IEnumerable<string>>(),
                It.IsAny<EmbeddingGenerationOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string> inputs, EmbeddingGenerationOptions opts, CancellationToken ct) =>
            {
                var embeddings = inputs.Select(text => new Embedding<float>(new float[1536])).ToList();
                return new GeneratedEmbeddings<Embedding<float>>(embeddings);
            });

        var options = new EmbeddingSimilarityChunkerOptions
        {
            MaxBatchSize = 2,
            WindowSize = 1
        };

        var chunker = new EmbeddingSimilarityChunker(mockGenerator.Object, Microsoft.Extensions.Options.Options.Create(options));

        var rootNode = new DocumentNode
        {
            NodeType = DocumentNodeType.Document,
            Content = string.Empty,
            Children = Enumerable.Range(1, 5).Select(i => new DocumentNode
            {
                NodeType = DocumentNodeType.Paragraph,
                Content = $"Paragraph {i} content text."
            }).ToList()
        };

        // Act
        var result = await chunker.ChunkAsync(rootNode);

        // Assert
        result.Should().NotBeEmpty();
        
        // 5 paragraphs with MaxBatchSize = 2 -> 3 batches (2 + 2 + 1)
        mockGenerator.Verify(
            x => x.GenerateAsync(
                It.IsAny<IEnumerable<string>>(),
                It.IsAny<EmbeddingGenerationOptions>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(3));
    }
}
