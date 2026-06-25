using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Moq;
using RagNet.Abstractions;
using RagNet.SemanticKernel;
using RagNet.SemanticKernel.Options;
using Xunit;

namespace RagNet.SemanticKernel.Tests;

public class SemanticKernelRagGeneratorTests
{
    [Fact]
    public async Task GenerateAsync_InvokesKernel_AndExtractsCitations()
    {
        // Arrange
        var mockChatCompletion = new Mock<IChatCompletionService>();
        
        // Mock the response from the LLM, simulating a citation to source [1]
        var responseText = "The answer is based on the provided text [1].";
        mockChatCompletion.Setup(c => c.GetChatMessageContentsAsync(
                It.IsAny<ChatHistory>(), 
                It.IsAny<PromptExecutionSettings>(), 
                It.IsAny<Kernel>(), 
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ChatMessageContent> { new ChatMessageContent(AuthorRole.Assistant, responseText) });

        // Create a real Kernel but with our mocked service
        IKernelBuilder builder = Kernel.CreateBuilder();
        builder.Services.AddSingleton<IChatCompletionService>(mockChatCompletion.Object);
        var kernel = builder.Build();

        var options = Microsoft.Extensions.Options.Options.Create(new SemanticKernelGeneratorOptions
        {
            SystemPromptTemplate = "System: You are an assistant.",
            UserPromptTemplate = "Context: {{$context}} Query: {{$query}}",
            MaxContextTokens = 4000,
            TokenizerModel = "gpt-3.5-turbo",
            EnableSelfRagValidation = false // Keep simple for this test
        });

        var generator = new SemanticKernelRagGenerator(kernel, options);

        var contextDocs = new[]
        {
            new RagDocument("doc-1", "This is the source context.", ReadOnlyMemory<float>.Empty, 
                new Dictionary<string, object> { ["source"] = "manual.pdf" }),
            new RagDocument("doc-2", "Irrelevant context.", ReadOnlyMemory<float>.Empty, 
                new Dictionary<string, object> { ["source"] = "other.pdf" })
        };

        // Act
        var response = await generator.GenerateAsync("What is the answer?", contextDocs);

        // Assert
        response.Answer.Should().Be(responseText);
        
        // It should have exactly 1 citation since the answer only mentions [1]
        response.Citations.Should().HaveCount(1);
        response.Citations[0].DocumentId.Should().Be("doc-1");
        
        // Ensure the chat completion service was called
        mockChatCompletion.Verify(c => c.GetChatMessageContentsAsync(
            It.IsAny<ChatHistory>(), It.IsAny<PromptExecutionSettings>(), It.IsAny<Kernel>(), It.IsAny<CancellationToken>()), 
            Times.Once);
    }

    [Fact]
    public async Task GenerateStreamingAsync_InvokesKernel_AndFiltersCitations()
    {
        // Arrange
        var mockChatCompletion = new Mock<IChatCompletionService>();

        async IAsyncEnumerable<StreamingChatMessageContent> GetChunks()
        {
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, "Here is ");
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, "the response [2].");
            await Task.Yield();
        }

        mockChatCompletion.Setup(c => c.GetStreamingChatMessageContentsAsync(
                It.IsAny<ChatHistory>(), 
                It.IsAny<PromptExecutionSettings>(), 
                It.IsAny<Kernel>(), 
                It.IsAny<CancellationToken>()))
            .Returns(GetChunks());

        // Create a real Kernel but with our mocked service
        IKernelBuilder builder = Kernel.CreateBuilder();
        builder.Services.AddSingleton<IChatCompletionService>(mockChatCompletion.Object);
        var kernel = builder.Build();

        var options = Microsoft.Extensions.Options.Options.Create(new SemanticKernelGeneratorOptions
        {
            SystemPromptTemplate = "System: You are an assistant.",
            UserPromptTemplate = "Context: {{$context}} Query: {{$query}}",
            MaxContextTokens = 4000,
            TokenizerModel = "gpt-3.5-turbo",
            EnableSelfRagValidation = false
        });

        var generator = new SemanticKernelRagGenerator(kernel, options);

        var contextDocs = new[]
        {
            new RagDocument("doc-1", "This is the source context.", ReadOnlyMemory<float>.Empty, 
                new Dictionary<string, object> { ["source"] = "manual.pdf" }),
            new RagDocument("doc-2", "Cited context.", ReadOnlyMemory<float>.Empty, 
                new Dictionary<string, object> { ["source"] = "cited.pdf" })
        };

        // Act
        var stream = generator.GenerateStreamingAsync("What is the answer?", contextDocs);
        var responses = new List<StreamingRagResponse>();
        await foreach (var response in stream)
        {
            responses.Add(response);
        }

        // Assert
        responses.Should().NotBeEmpty();
        var finalFragment = responses.Last(r => r.IsComplete);
        finalFragment.Citations.Should().HaveCount(1);
        finalFragment.Citations![0].DocumentId.Should().Be("doc-2");

        // Ensure the chat completion service was called
        mockChatCompletion.Verify(c => c.GetStreamingChatMessageContentsAsync(
            It.IsAny<ChatHistory>(), It.IsAny<PromptExecutionSettings>(), It.IsAny<Kernel>(), It.IsAny<CancellationToken>()), 
            Times.Once);
    }

    [Fact]
    public async Task GenerateStreamingAsync_WithSelfRagValidation_AppendsDisclaimerOnFailure()
    {
        // Arrange
        var mockChatCompletion = new Mock<IChatCompletionService>();

        async IAsyncEnumerable<StreamingChatMessageContent> GetChunks()
        {
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, "Statement 1.");
            await Task.Yield();
        }

        // 1. Setup streaming generation
        mockChatCompletion.Setup(c => c.GetStreamingChatMessageContentsAsync(
                It.IsAny<ChatHistory>(), 
                It.IsAny<PromptExecutionSettings>(), 
                It.IsAny<Kernel>(), 
                It.IsAny<CancellationToken>()))
            .Returns(GetChunks());

        // 2. Setup socratic Self-RAG validation call (returning JSON NOT_SUPPORTED)
        var validationJson = "[{\"claim\": \"Statement 1\", \"status\": \"NOT_SUPPORTED\", \"evidence\": \"\"}]";
        mockChatCompletion.Setup(c => c.GetChatMessageContentsAsync(
                It.IsAny<ChatHistory>(), 
                It.IsAny<PromptExecutionSettings>(), 
                It.IsAny<Kernel>(), 
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ChatMessageContent> { new ChatMessageContent(AuthorRole.Assistant, validationJson) });

        IKernelBuilder builder = Kernel.CreateBuilder();
        builder.Services.AddSingleton<IChatCompletionService>(mockChatCompletion.Object);
        var kernel = builder.Build();

        var options = Microsoft.Extensions.Options.Options.Create(new SemanticKernelGeneratorOptions
        {
            SystemPromptTemplate = "System: You are an assistant.",
            UserPromptTemplate = "Context: {{$context}} Query: {{$query}}",
            MaxContextTokens = 4000,
            TokenizerModel = "gpt-3.5-turbo",
            EnableSelfRagValidation = true,
            SelfRag = new SemanticKernel.Options.SelfRagOptions
            {
                Enabled = true,
                Strategy = SemanticKernel.Options.HallucinationStrategy.Filter,
                MinSupportedRatio = 1.0
            }
        });

        var generator = new SemanticKernelRagGenerator(kernel, options);

        var contextDocs = new[]
        {
            new RagDocument("doc-1", "Irrelevant context.", ReadOnlyMemory<float>.Empty, new Dictionary<string, object>())
        };

        // Act
        var stream = generator.GenerateStreamingAsync("Query", contextDocs);
        var responses = new List<StreamingRagResponse>();
        await foreach (var response in stream)
        {
            responses.Add(response);
        }

        // Assert
        responses.Should().NotBeEmpty();
        
        var combinedText = string.Concat(responses.Select(r => r.ContentFragment));
        combinedText.Should().Contain("Statement 1.");
        combinedText.Should().Contain("[Note: some statements could not be fully verified");
        
        var finalFragment = responses.Last(r => r.IsComplete);
        finalFragment.Citations.Should().BeEmpty();
    }
}
