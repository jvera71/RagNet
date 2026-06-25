using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using RagNet.Abstractions;
using RagNet.Core.Diagnostics;

namespace RagNet.Core.Retrieval.Rerankers;

/// <summary>
/// Reorders documents by scoring each (query, document) pair with a model.
/// <para>
/// Note: a true cross-encoder uses a dedicated reranking endpoint (e.g. BGE or Cohere Rerank)
/// that scores all pairs in a single batch request. This implementation adapts an
/// <see cref="IChatClient"/> to score pairs and runs them concurrently (bounded by a semaphore)
/// to keep latency acceptable until a native reranking client is wired in.
/// </para>
/// </summary>
public class CrossEncoderReranker : IDocumentReranker
{
    private readonly IChatClient _crossEncoderClient;
    private readonly ILogger<CrossEncoderReranker>? _logger;
    private readonly int _maxConcurrency;

    /// <summary>
    /// Initializes a new instance of the <see cref="CrossEncoderReranker"/> class.
    /// </summary>
    /// <param name="crossEncoderClient">The client configured to score (query, document) pairs.</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="maxConcurrency">Maximum number of concurrent scoring calls.</param>
    public CrossEncoderReranker(
        IChatClient crossEncoderClient,
        ILogger<CrossEncoderReranker>? logger = null,
        int maxConcurrency = 5)
    {
        _crossEncoderClient = crossEncoderClient;
        _logger = logger;
        _maxConcurrency = Math.Max(1, maxConcurrency);
    }

    /// <summary>
    /// Reorders the documents by relevance and returns the top-K best results.
    /// </summary>
    /// <param name="query">Original user query.</param>
    /// <param name="documents">Candidate documents to reorder.</param>
    /// <param name="topK">Maximum number of documents to return after reordering.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Top-K documents reordered by descending relevance.</returns>
    public async Task<IEnumerable<RagDocument>> RerankAsync(
        string query,
        IEnumerable<RagDocument> documents,
        int topK,
        CancellationToken ct = default)
    {
        var docList = documents.ToList();
        if (docList.Count == 0) return docList;

        using var semaphore = new SemaphoreSlim(_maxConcurrency);

        var scoringTasks = docList.Select(async doc =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                var score = await ScorePairAsync(query, doc, ct);
                return (Doc: doc, Score: score);
            }
            finally
            {
                semaphore.Release();
            }
        });

        var scoredDocuments = await Task.WhenAll(scoringTasks);

        return scoredDocuments
            .OrderByDescending(x => x.Score)
            .Take(topK)
            .Select(x =>
            {
                var newMetadata = new Dictionary<string, object>(x.Doc.Metadata)
                {
                    ["_cross_encoder_score"] = x.Score,
                    ["_score"] = x.Score
                };
                return x.Doc with { Metadata = newMetadata };
            })
            .ToList();
    }

    private async Task<double> ScorePairAsync(string query, RagDocument doc, CancellationToken ct)
    {
        var prompt = $"Query: {query}\nDocument: {doc.Content}\nScore this match from 0.0 to 1.0. Reply ONLY with the number.";

        try
        {
            var response = await _crossEncoderClient.GetResponseAsync(prompt, cancellationToken: ct);
            RagNetMetrics.LlmCallsTotal.Add(1, new KeyValuePair<string, object?>("operation", "cross_encoder_rerank"));

            var responseText = response.Text ?? string.Empty;
            var match = System.Text.RegularExpressions.Regex.Match(responseText, @"\b\d+(\.\d+)?\b|\b\.\d+\b");
            if (match.Success && double.TryParse(match.Value, System.Globalization.CultureInfo.InvariantCulture, out double score))
            {
                return score;
            }

            return double.TryParse(responseText.Trim(), System.Globalization.CultureInfo.InvariantCulture, out double fallbackScore) ? fallbackScore : 0.0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Cross-encoder scoring failed for document '{Id}'; defaulting to 0.", doc.Id);
            return 0.0;
        }
    }
}
