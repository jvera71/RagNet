using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using RagNet.Abstractions;
using RagNet.Core.Pipeline;
using Xunit;

namespace RagNet.Core.Tests.Pipeline;

public class DefaultRagPipelineTests
{
    private static IServiceProvider EmptyProvider() => new ServiceCollection().BuildServiceProvider();

    private static DefaultRagPipeline CreatePipeline(RagPipelineDelegate execute)
    {
        var components = new RagPipelineComponents
        {
            Execute = execute,
            Prepare = execute
        };
        return new DefaultRagPipeline(components, EmptyProvider());
    }

    [Fact]
    public async Task ExecuteAsync_ExecutesMiddlewares_AndReturnsResponse()
    {
        // Arrange
        var expectedResponse = new RagResponse { Answer = "Test Answer" };
        bool middlewareExecuted = false;

        RagPipelineDelegate pipelineDelegate = context =>
        {
            middlewareExecuted = true;
            context.OriginalQuery.Should().Be("Test Query");
            return Task.FromResult(expectedResponse);
        };

        var pipeline = CreatePipeline(pipelineDelegate);

        // Act
        var result = await pipeline.ExecuteAsync("Test Query");

        // Assert
        result.Should().Be(expectedResponse);
        middlewareExecuted.Should().BeTrue();
    }

    [Fact]
    public async Task Pipeline_EmitsExpectedActivitySpans()
    {
        // Arrange
        var activities = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("RagNet"),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => activities.Add(activity)
        };
        ActivitySource.AddActivityListener(listener);

        RagPipelineDelegate pipelineDelegate = context =>
        {
            return Task.FromResult(new RagResponse { Answer = "Activity Test" });
        };

        var pipeline = CreatePipeline(pipelineDelegate);

        // Act
        await pipeline.ExecuteAsync("test query");

        // Assert
        activities.Should().Contain(a => a.OperationName == "RagNet.Pipeline.Execute");
        var pipelineSpan = activities.First(a => a.OperationName == "RagNet.Pipeline.Execute");
        pipelineSpan.GetTagItem("ragnet.query.original").Should().Be("test query");
    }

    [Fact]
    public async Task ExecuteStreamingAsync_AppliesStreamingPostProcessors()
    {
        // Arrange
        var services = new ServiceCollection();
        
        // Register a test post-processor that converts token text to uppercase
        services.AddTransient<IStreamingPostProcessor, UpperCasePostProcessor>();
        var provider = services.BuildServiceProvider();

        var mockGenerator = new Mock<IRagGenerator>();
        mockGenerator
            .Setup(g => g.GenerateStreamingAsync("query", It.IsAny<IEnumerable<RagDocument>>(), It.IsAny<CancellationToken>()))
            .Returns(new[]
            {
                new StreamingRagResponse { ContentFragment = "first ", IsComplete = false },
                new StreamingRagResponse { ContentFragment = "token", IsComplete = false }
            }.ToAsyncEnumerable());

        var components = new RagPipelineComponents
        {
            Execute = ctx => Task.FromResult(new RagResponse { Answer = "" }),
            Prepare = ctx => Task.FromResult(new RagResponse { Answer = "" }),
            GeneratorResolver = sp => mockGenerator.Object
        };

        var pipeline = new DefaultRagPipeline(components, provider);

        // Act
        var fragments = new List<StreamingRagResponse>();
        await foreach (var fragment in pipeline.ExecuteStreamingAsync("query"))
        {
            fragments.Add(fragment);
        }

        // Assert
        fragments.Should().HaveCount(2);
        fragments[0].ContentFragment.Should().Be("FIRST ");
        fragments[1].ContentFragment.Should().Be("TOKEN");
    }

    private class UpperCasePostProcessor : IStreamingPostProcessor
    {
        public async IAsyncEnumerable<StreamingRagResponse> ProcessAsync(
            IAsyncEnumerable<StreamingRagResponse> stream, IDictionary<string, object> properties)
        {
            await foreach (var fragment in stream)
            {
                yield return fragment with { ContentFragment = fragment.ContentFragment.ToUpperInvariant() };
            }
        }
    }
}

internal static class DefaultRagPipelineTestsExtensions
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
