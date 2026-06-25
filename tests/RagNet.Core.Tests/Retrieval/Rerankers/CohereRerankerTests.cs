using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Protected;
using RagNet.Abstractions;
using RagNet.Core.Options;
using RagNet.Core.Retrieval.Rerankers;
using Xunit;

namespace RagNet.Core.Tests.Retrieval.Rerankers;

public class CohereRerankerTests
{
    [Fact]
    public async Task RerankAsync_SendsPostRequest_AndReranksDocuments()
    {
        // Arrange
        var options = new CohereRerankerOptions
        {
            ApiKey = "fake-cohere-key",
            Model = "rerank-v3.0",
            BaseUrl = "https://api.cohere.com/v2/rerank"
        };

        var originalDocs = new List<RagDocument>
        {
            new RagDocument("doc-1", "Doc 1 content", ReadOnlyMemory<float>.Empty, new Dictionary<string, object>()),
            new RagDocument("doc-2", "Doc 2 content", ReadOnlyMemory<float>.Empty, new Dictionary<string, object>())
        };

        var apiResponse = new
        {
            results = new[]
            {
                new { index = 1, relevance_score = 0.95 },
                new { index = 0, relevance_score = 0.35 }
            }
        };

        var responseJson = JsonSerializer.Serialize(apiResponse);

        var mockHandler = new Mock<HttpMessageHandler>();
        mockHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.Is<HttpRequestMessage>(req =>
                    req.Method == HttpMethod.Post &&
                    req.RequestUri!.ToString() == options.BaseUrl &&
                    req.Headers.Authorization!.Scheme == "Bearer" &&
                    req.Headers.Authorization!.Parameter == options.ApiKey),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent(responseJson, System.Text.Encoding.UTF8, "application/json")
            });

        var httpClient = new HttpClient(mockHandler.Object);
        var reranker = new CohereReranker(httpClient, Microsoft.Extensions.Options.Options.Create(options));

        // Act
        var result = (await reranker.RerankAsync("what is RAG?", originalDocs, 2)).ToList();

        // Assert
        result.Should().HaveCount(2);
        
        result[0].Id.Should().Be("doc-2");
        result[0].Metadata["_score"].Should().Be(0.95);
        result[0].Metadata["_cohere_score"].Should().Be(0.95);

        result[1].Id.Should().Be("doc-1");
        result[1].Metadata["_score"].Should().Be(0.35);
        result[1].Metadata["_cohere_score"].Should().Be(0.35);
    }
}
