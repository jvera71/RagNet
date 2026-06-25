using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using RagNet.Abstractions;
using RagNet.Core.Diagnostics;
using RagNet.SemanticKernel.Options;

namespace RagNet.SemanticKernel;

/// <summary>
/// Generator that uses Microsoft Semantic Kernel to render prompts
/// and invoke the LLM, producing both complete and streaming responses.
/// </summary>
public class SemanticKernelRagGenerator : IRagGenerator
{
    private readonly Kernel _kernel;
    private readonly SemanticKernelGeneratorOptions _options;
    private readonly ContextWindowManager _contextWindowManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="SemanticKernelRagGenerator"/> class.
    /// </summary>
    /// <param name="kernel">The Semantic Kernel instance.</param>
    /// <param name="options">The generator options.</param>
    public SemanticKernelRagGenerator(
        Kernel kernel,
        IOptions<SemanticKernelGeneratorOptions> options)
    {
        _kernel = kernel;
        _options = options.Value;
        _contextWindowManager = new ContextWindowManager(_options);
    }

    private bool SelfRagEnabled => _options.EnableSelfRagValidation || _options.SelfRag.Enabled;

    /// <summary>
    /// Generates a complete RAG response for the given query and context.
    /// </summary>
    /// <param name="query">The user's query.</param>
    /// <param name="context">The retrieved context documents.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A fully generated RAG response.</returns>
    public async Task<RagResponse> GenerateAsync(
        string query,
        IEnumerable<RagDocument> context,
        CancellationToken ct = default)
    {
        // 1. Validate that the context fits in the LLM window
        var fittedContext = (await FitContextWindow(context, ct)).ToList();

        // 2. Render the prompt with the SK template engine
        var prompt = await RenderPrompt(query, fittedContext);

        // 3. Invoke the LLM via Kernel
        var result = await InvokeLlmAsync(prompt, ct);

        // 4. Extract citations from the used context
        var answer = result.GetValue<string>() ?? string.Empty;
        var citations = ExtractCitations(fittedContext, answer);

        // 5. Build RagResponse
        var response = new RagResponse
        {
            Answer = answer,
            Citations = citations,
            ExecutionMetadata = CollectMetadata(result)
        };

        // 6. Validate Self-RAG
        if (SelfRagEnabled)
        {
            response = await ValidateSelfRag(response, query, fittedContext, ct);
        }

        return response;
    }

    /// <summary>
    /// Generates a streaming RAG response for the given query and context.
    /// </summary>
    /// <param name="query">The user's query.</param>
    /// <param name="context">The retrieved context documents.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An asynchronous stream of response fragments.</returns>
    public async IAsyncEnumerable<StreamingRagResponse> GenerateStreamingAsync(
        string query,
        IEnumerable<RagDocument> context,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var fittedContext = (await FitContextWindow(context, ct)).ToList();
        var prompt = await RenderPrompt(query, fittedContext);

        RagNetMetrics.LlmCallsTotal.Add(1, new KeyValuePair<string, object?>("operation", "generation_streaming"));

        // Streaming via SK
        var streamingResult = _kernel.InvokePromptStreamingAsync(prompt, cancellationToken: ct);
        var accumulatedText = new StringBuilder();

        await foreach (var chunk in streamingResult.WithCancellation(ct))
        {
            var chunkText = chunk.ToString() ?? string.Empty;
            accumulatedText.Append(chunkText);
            yield return new StreamingRagResponse
            {
                ContentFragment = chunkText,
                IsComplete = false
            };
        }

        var finalAnswer = accumulatedText.ToString();
        var citations = ExtractCitations(fittedContext, finalAnswer);

        if (SelfRagEnabled)
        {
            var mockResponse = new RagResponse
            {
                Answer = finalAnswer,
                Citations = citations,
                ExecutionMetadata = new Dictionary<string, object>()
            };

            var validatedResponse = await ValidateSelfRag(mockResponse, query, fittedContext, ct);

            if (validatedResponse.Answer != finalAnswer)
            {
                string diff;
                if (validatedResponse.Answer.StartsWith(finalAnswer))
                {
                    diff = validatedResponse.Answer.Substring(finalAnswer.Length);
                }
                else
                {
                    diff = $"\n\n[Warning: Initial answer failed Self-RAG validation. Regenerated answer]:\n{validatedResponse.Answer}";
                }

                if (!string.IsNullOrEmpty(diff))
                {
                    yield return new StreamingRagResponse
                    {
                        ContentFragment = diff,
                        IsComplete = false
                    };
                }
            }

            citations = validatedResponse.Citations;
        }

        // Final fragment with citations based on actual references in generated answer
        yield return new StreamingRagResponse
        {
            ContentFragment = string.Empty,
            IsComplete = true,
            Citations = citations
        };
    }

    private async Task<FunctionResult> InvokeLlmAsync(string prompt, CancellationToken ct)
    {
        RagNetMetrics.LlmCallsTotal.Add(1, new KeyValuePair<string, object?>("operation", "generation"));
        return await _kernel.InvokePromptAsync(prompt, cancellationToken: ct);
    }

    private Task<IEnumerable<RagDocument>> FitContextWindow(IEnumerable<RagDocument> context, CancellationToken ct)
    {
        if (_contextWindowManager.FitsInWindow(context))
        {
            return Task.FromResult(context);
        }

        // Truncate to fit
        return Task.FromResult(_contextWindowManager.TruncateToFit(context));
    }

    private async Task<string> RenderPrompt(string query, IEnumerable<RagDocument> context)
    {
        var contextBuilder = new StringBuilder();
        int index = 1;
        foreach (var doc in context)
        {
            contextBuilder.AppendLine($"[{index}] Source: {doc.Metadata.GetValueOrDefault("source", "Unknown")}");
            contextBuilder.AppendLine($"    Section: {doc.Metadata.GetValueOrDefault("section", "")}");
            contextBuilder.AppendLine($"    Content: {doc.Content}");
            contextBuilder.AppendLine();
            index++;
        }

        var fullTemplate = $"{_options.SystemPromptTemplate}\n\n{_options.UserPromptTemplate}";

        var templateConfig = new PromptTemplateConfig(fullTemplate);
        var template = new KernelPromptTemplateFactory().Create(templateConfig);

        return await template.RenderAsync(_kernel, new KernelArguments
        {
            ["context"] = contextBuilder.ToString(),
            ["query"] = query
        }, cancellationToken: default);
    }

    private IReadOnlyList<Citation> ExtractCitations(IEnumerable<RagDocument> context, string answer = "")
    {
        var allCitations = PrepareCitations(context);

        if (string.IsNullOrWhiteSpace(answer))
        {
            return allCitations;
        }

        var citedIndices = Regex.Matches(answer, @"\[(\d+)\]")
            .Select(m => int.Parse(m.Groups[1].Value) - 1)
            .Where(i => i >= 0 && i < allCitations.Count)
            .Distinct()
            .ToHashSet();

        return allCitations
            .Where((_, index) => citedIndices.Contains(index))
            .ToList();
    }

    private IReadOnlyList<Citation> PrepareCitations(IEnumerable<RagDocument> context)
    {
        return context.Select((doc, index) => new Citation(
            DocumentId: doc.Id,
            SourceContent: doc.Content.Length > 200 ? doc.Content[..200] + "..." : doc.Content,
            RelevanceScore: (double)(doc.Metadata.GetValueOrDefault("_score", 0.0) ?? 0.0),
            Metadata: new Dictionary<string, object>(doc.Metadata)
            {
                ["source"] = doc.Metadata.GetValueOrDefault("source", "Unknown")?.ToString() ?? "Unknown",
                ["referenceNumber"] = index + 1
            }
        )).ToList();
    }

    private async Task<RagResponse> ValidateSelfRag(
        RagResponse response, string query, IEnumerable<RagDocument> context, CancellationToken ct)
    {
        var contextList = context.ToList();
        var validationPrompt = $$"""
            Analyze the following answer and verify that each claim is supported by the provided context.

            CONTEXT:
            {{FormatContext(contextList)}}

            ANSWER TO VALIDATE:
            {{response.Answer}}

            For each claim in the answer, indicate:
            - "SUPPORTED" if it is supported by the context
            - "NOT_SUPPORTED" if it is NOT supported
            - "PARTIAL" if it is partially supported

            Respond ONLY in JSON format like this:
            [{"claim": "...", "status": "SUPPORTED|NOT_SUPPORTED|PARTIAL", "evidence": "fragment from context"}]
            """;

        List<ClaimValidation> validations;
        try
        {
            var validationResult = await InvokeLlmAsync(validationPrompt, ct);
            var json = ExtractJsonArray(validationResult.GetValue<string>() ?? string.Empty);
            validations = string.IsNullOrEmpty(json)
                ? new List<ClaimValidation>()
                : JsonSerializer.Deserialize<List<ClaimValidation>>(json) ?? new List<ClaimValidation>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // If validation itself fails, return the original response unchanged.
            return response;
        }

        double supportedRatio = validations.Count == 0
            ? 1.0
            : validations.Average(v => StatusScore(v.Status));

        var unsupported = validations
            .Where(v => !string.Equals(v.Status, "SUPPORTED", StringComparison.OrdinalIgnoreCase))
            .Select(v => v.Claim ?? string.Empty)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .ToList();

        bool passed = supportedRatio >= _options.SelfRag.MinSupportedRatio;

        var metadata = new Dictionary<string, object>(response.ExecutionMetadata)
        {
            ["selfRag.supportedRatio"] = supportedRatio,
            ["selfRag.passed"] = passed,
            ["selfRag.unsupportedClaims"] = unsupported,
            ["selfRag.strategy"] = _options.SelfRag.Strategy.ToString()
        };

        if (passed)
        {
            return response with { ExecutionMetadata = metadata };
        }

        switch (_options.SelfRag.Strategy)
        {
            case HallucinationStrategy.Filter:
                var disclaimer = "\n\n[Note: some statements could not be fully verified against the provided sources" +
                                 (unsupported.Count > 0 ? $": {string.Join("; ", unsupported)}" : ".") + "]";
                return response with
                {
                    Answer = response.Answer + disclaimer,
                    ExecutionMetadata = metadata
                };

            case HallucinationStrategy.Regenerate:
                try
                {
                    var stricterPrompt = await RenderPrompt(
                        query + "\n\nIMPORTANT: Use ONLY facts explicitly present in the context. " +
                        "Do not infer or add information. If unsure, say you don't have enough data.",
                        contextList);
                    var regenerated = await InvokeLlmAsync(stricterPrompt, ct);
                    var newAnswer = regenerated.GetValue<string>() ?? response.Answer;
                    metadata["selfRag.regenerated"] = true;
                    return response with
                    {
                        Answer = newAnswer,
                        Citations = ExtractCitations(contextList, newAnswer),
                        ExecutionMetadata = metadata
                    };
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    return response with { ExecutionMetadata = metadata };
                }

            case HallucinationStrategy.Warn:
            default:
                return response with { ExecutionMetadata = metadata };
        }
    }

    private static double StatusScore(string? status) => status?.ToUpperInvariant() switch
    {
        "SUPPORTED" => 1.0,
        "PARTIAL" => 0.5,
        _ => 0.0
    };

    private static string ExtractJsonArray(string text)
    {
        var start = text.IndexOf('[');
        var end = text.LastIndexOf(']');
        if (start != -1 && end != -1 && end > start)
        {
            return text.Substring(start, end - start + 1);
        }
        return string.Empty;
    }

    private string FormatContext(IEnumerable<RagDocument> context)
    {
        var contextBuilder = new StringBuilder();
        foreach (var doc in context)
        {
            contextBuilder.AppendLine(doc.Content);
        }
        return contextBuilder.ToString();
    }

    private Dictionary<string, object> CollectMetadata(FunctionResult result)
    {
        var metadata = new Dictionary<string, object>();
        if (result.Metadata != null)
        {
            foreach (var kvp in result.Metadata)
            {
                if (kvp.Value != null)
                {
                    metadata[kvp.Key] = kvp.Value;
                }
            }
        }
        return metadata;
    }

    private class ClaimValidation
    {
        [JsonPropertyName("claim")]
        public string? Claim { get; set; }

        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("evidence")]
        public string? Evidence { get; set; }
    }
}
