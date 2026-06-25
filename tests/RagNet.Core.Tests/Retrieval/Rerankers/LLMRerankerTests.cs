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

public class LLMRerankerTests
{
    [Fact]
    public async Task RerankAsync_PassesJsonOptionsAndParsesRobustly()
    {
        // Arrange
        var mockChatClient = new Mock<IChatClient>();
        
        // Mock a response that contains the JSON list surrounded by extra conversational text
        var rawResponse = "Here is the response you asked for:\n[{\"doc\": 0, \"score\": 9.5}, {\"doc\": 1, \"score\": 4.2}]\nHope this helps!";
        var chatResponse = new ChatResponse(new ChatMessage(ChatRole.Assistant, rawResponse));

        ChatOptions? capturedOptions = null;
        mockChatClient.Setup(c => c.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(), 
                It.IsAny<ChatOptions>(), 
                It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, options, ct) => capturedOptions = options)
            .ReturnsAsync(chatResponse);

        var reranker = new LLMReranker(mockChatClient.Object);
        var docs = new[]
        {
            new RagDocument("doc0", "Content 0", System.ReadOnlyMemory<float>.Empty, new Dictionary<string, object>()),
            new RagDocument("doc1", "Content 1", System.ReadOnlyMemory<float>.Empty, new Dictionary<string, object>())
        };

        // Act
        var result = (await reranker.RerankAsync("query", docs, 2)).ToList();

        // Assert
        result.Should().HaveCount(2);
        result[0].Id.Should().Be("doc0");
        result[0].Metadata["_score"].Should().Be(9.5);
        result[1].Id.Should().Be("doc1");
        result[1].Metadata["_score"].Should().Be(4.2);

        capturedOptions.Should().NotBeNull();
        capturedOptions!.ResponseFormat.Should().Be(ChatResponseFormat.Json);
    }
}
