using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RagNet.Abstractions;
using RagNet.Core.Options;

namespace RagNet.Core.Retrieval.Rerankers;

/// <summary>
/// Reorders documents using the Cohere Rerank API.
/// </summary>
public class CohereReranker : IDocumentReranker
{
    private readonly HttpClient _httpClient;
    private readonly CohereRerankerOptions _options;
    private readonly ILogger<CohereReranker>? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CohereReranker"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client to use for API requests.</param>
    /// <param name="options">Configuration options for Cohere Rerank.</param>
    /// <param name="logger">Optional logger.</param>
    public CohereReranker(
        HttpClient httpClient,
        IOptions<CohereRerankerOptions> options,
        ILogger<CohereReranker>? logger = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger;
    }

    /// <summary>
    /// Reorders the documents by relevance using the Cohere API and returns the top-K best results.
    /// </summary>
    public async Task<IEnumerable<RagDocument>> RerankAsync(
        string query,
        IEnumerable<RagDocument> documents,
        int topK,
        CancellationToken ct = default)
    {
        var docList = documents.ToList();
        if (docList.Count == 0) return docList;

        if (string.IsNullOrEmpty(_options.ApiKey))
        {
            _logger?.LogWarning("Cohere Reranker ApiKey is not configured. Returning original documents.");
            return docList.Take(topK);
        }

        try
        {
            var requestBody = new RerankRequest
            {
                Model = _options.Model,
                Query = query,
                Documents = docList.Select(d => d.Content).ToList(),
                TopN = topK
            };

            var requestJson = JsonSerializer.Serialize(requestBody);
            using var request = new HttpRequestMessage(HttpMethod.Post, _options.BaseUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
            request.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");

            var response = await _httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            var responseJson = await response.Content.ReadAsStringAsync(ct);
            var rerankResponse = JsonSerializer.Deserialize<RerankResponse>(responseJson);

            if (rerankResponse?.Results == null)
            {
                return docList.Take(topK);
            }

            var reordered = new List<RagDocument>();
            foreach (var result in rerankResponse.Results)
            {
                if (result.Index >= 0 && result.Index < docList.Count)
                {
                    var doc = docList[result.Index];
                    var newMetadata = new Dictionary<string, object>(doc.Metadata)
                    {
                        ["_cohere_score"] = result.RelevanceScore,
                        ["_score"] = result.RelevanceScore
                    };
                    reordered.Add(doc with { Metadata = newMetadata });
                }
            }

            // Fallback to original documents that were not returned by Rerank API (if any)
            if (reordered.Count < Math.Min(topK, docList.Count))
            {
                var returnedIndexes = rerankResponse.Results.Select(r => r.Index).ToHashSet();
                for (int i = 0; i < docList.Count && reordered.Count < topK; i++)
                {
                    if (!returnedIndexes.Contains(i))
                    {
                        reordered.Add(docList[i]);
                    }
                }
            }

            return reordered.Take(topK);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Cohere reranking failed. Falling back to original document ordering.");
            return docList.Take(topK);
        }
    }

    private class RerankRequest
    {
        [JsonPropertyName("model")]
        public string Model { get; set; } = string.Empty;

        [JsonPropertyName("query")]
        public string Query { get; set; } = string.Empty;

        [JsonPropertyName("documents")]
        public List<string> Documents { get; set; } = new();

        [JsonPropertyName("top_n")]
        public int TopN { get; set; }
    }

    private class RerankResponse
    {
        [JsonPropertyName("results")]
        public List<RerankResult> Results { get; set; } = new();
    }

    private class RerankResult
    {
        [JsonPropertyName("index")]
        public int Index { get; set; }

        [JsonPropertyName("relevance_score")]
        public double RelevanceScore { get; set; }
    }
}
