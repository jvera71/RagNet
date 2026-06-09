using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using RagNet.Abstractions;
using Xunit;

namespace RagNet.Tests;

/// <summary>
/// End-to-end tests that exercise the full pipeline composition (retrieval → reranking →
/// generation) through the public builder API and dependency injection. These guard the
/// wiring that previously failed at runtime (missing ServiceProvider on the context).
/// </summary>
public class RagPipelineEndToEndTests
{
    [Fact]
    public async Task ExecuteAsync_RunsRetrievalRerankingAndGeneration()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddAdvancedRag(rag =>
        {
            rag.AddPipeline("default", pipeline =>
            {
                pipeline
                    .UseRetrieval<FakeRetriever>(topK: 10)
                    .UseReranking<FakeReranker>(topK: 2)
                    .UseGenerator<FakeGenerator>();
            });
        });

        var provider = services.BuildServiceProvider();
        var pipeline = provider.GetRequiredService<IRagPipeline>();

        // Act
        var response = await pipeline.ExecuteAsync("what is rag?");

        // Assert
        response.Should().NotBeNull();
        // FakeRetriever returns 3 docs, FakeReranker keeps the top 2.
        response.Answer.Should().Contain("ctx=2");
        response.Citations.Should().HaveCount(2);
    }

    [Fact]
    public async Task ExecuteStreamingAsync_StreamsGeneratedFragments()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddAdvancedRag(rag =>
        {
            rag.AddPipeline("default", pipeline =>
            {
                pipeline
                    .UseRetrieval<FakeRetriever>(topK: 10)
                    .UseGenerator<FakeGenerator>();
            });
        });

        var provider = services.BuildServiceProvider();
        var pipeline = provider.GetRequiredService<IRagPipeline>();

        // Act
        var fragments = new List<StreamingRagResponse>();
        await foreach (var fragment in pipeline.ExecuteStreamingAsync("what is rag?"))
        {
            fragments.Add(fragment);
        }

        // Assert
        fragments.Should().NotBeEmpty();
        string.Concat(fragments.Select(f => f.ContentFragment)).Should().Contain("token");
        fragments.Last().IsComplete.Should().BeTrue();
    }

    // ─── Fakes ───────────────────────────────────────────────────────────────

    public sealed class FakeRetriever : IRetriever
    {
        public Task<IEnumerable<RagDocument>> RetrieveAsync(string query, int topK, CancellationToken ct = default)
        {
            var docs = Enumerable.Range(1, 3).Select(i => new RagDocument(
                Id: $"doc-{i}",
                Content: $"Document {i} about {query}",
                Vector: ReadOnlyMemory<float>.Empty,
                Metadata: new Dictionary<string, object> { ["_score"] = 1.0 / i }));
            return Task.FromResult<IEnumerable<RagDocument>>(docs.ToList());
        }
    }

    public sealed class FakeReranker : IDocumentReranker
    {
        public Task<IEnumerable<RagDocument>> RerankAsync(
            string query, IEnumerable<RagDocument> documents, int topK, CancellationToken ct = default)
        {
            return Task.FromResult<IEnumerable<RagDocument>>(documents.Take(topK).ToList());
        }
    }

    public sealed class FakeGenerator : IRagGenerator
    {
        public Task<RagResponse> GenerateAsync(
            string query, IEnumerable<RagDocument> context, CancellationToken ct = default)
        {
            var docs = context.ToList();
            var citations = docs.Select(d => new Citation(
                DocumentId: d.Id,
                SourceContent: d.Content,
                RelevanceScore: 1.0,
                Metadata: new Dictionary<string, object>())).ToList();

            return Task.FromResult(new RagResponse
            {
                Answer = $"Answer for '{query}' using ctx={docs.Count}",
                Citations = citations
            });
        }

        public async IAsyncEnumerable<StreamingRagResponse> GenerateStreamingAsync(
            string query,
            IEnumerable<RagDocument> context,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (var word in new[] { "first ", "token ", "stream" })
            {
                yield return new StreamingRagResponse { ContentFragment = word, IsComplete = false };
            }

            await Task.CompletedTask;

            yield return new StreamingRagResponse { ContentFragment = string.Empty, IsComplete = true };
        }
    }
}
