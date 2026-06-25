using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Moq;
using RagNet.Abstractions;
using RagNet.Core.Retrieval.Rerankers;
using Xunit;

namespace RagNet.Core.Tests.Retrieval.Rerankers;

public class CrossEncoderRerankerTests
{
    [Fact]
    public async Task RerankAsync_ParsesScoresWithTolerantRegex()
    {
        // Arrange
        var mockChatClient = new Mock<IChatClient>();
        
        // Mock two different responses: one with conversational text containing a dot decimal, one simple number
        var response1 = "I would score this match: 0.85. Explanation: very close match.";
        var response2 = "0.45";

        mockChatClient.SetupSequence(c => c.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(), 
                It.IsAny<ChatOptions>(), 
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, response1)))
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, response2)));

        var reranker = new CrossEncoderReranker(mockChatClient.Object);
        var docs = new[]
        {
            new RagDocument("doc0", "Content 0", System.ReadOnlyMemory<float>.Empty, new Dictionary<string, object>()),
            new RagDocument("doc1", "Content 1", System.ReadOnlyMemory<float>.Empty, new Dictionary<string, object>())
        };

        // Act
        var result = (await reranker.RerankAsync("query", docs, 2)).ToList();

        // Assert
        result.Should().HaveCount(2);
        // doc0 is scored 0.85, doc1 is scored 0.45, so the order is doc0 then doc1
        result[0].Id.Should().Be("doc0");
        result[0].Metadata["_score"].Should().Be(0.85);
        result[1].Id.Should().Be("doc1");
        result[1].Metadata["_score"].Should().Be(0.45);
    }
}
