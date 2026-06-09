using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using RagNet.Abstractions;
using RagNet.Core.Models;

namespace RagNet.Core.Retrieval.Retrievers;

/// <summary>
/// Lexical (keyword) retriever based on BM25 scoring.
/// <para>
/// Microsoft.Extensions.VectorData does not expose a provider-agnostic full-text/BM25 API,
/// so this retriever fetches a candidate pool via vector search and re-ranks it with a
/// BM25-style lexical score over the document content. This yields a genuine lexical ranking
/// signal that complements pure vector similarity when fused in <see cref="HybridRetriever"/>.
/// </para>
/// </summary>
public class KeywordRetriever : IRetriever
{
    // Standard BM25 parameters.
    private const double K1 = 1.5;
    private const double B = 0.75;

    private static readonly Regex TokenRegex = new(@"[\p{L}\p{Nd}]+", RegexOptions.Compiled);

    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly VectorStoreCollection<string, DefaultRagVectorRecord> _collection;
    private readonly int _candidatePoolMultiplier;

    /// <summary>
    /// Initializes a new instance of the <see cref="KeywordRetriever"/> class.
    /// </summary>
    /// <param name="embeddingGenerator">Generator used to fetch the candidate pool.</param>
    /// <param name="collection">The vector store collection.</param>
    /// <param name="candidatePoolMultiplier">How many candidates per requested result to score lexically.</param>
    public KeywordRetriever(
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        VectorStoreCollection<string, DefaultRagVectorRecord> collection,
        int candidatePoolMultiplier = 5)
    {
        _embeddingGenerator = embeddingGenerator;
        _collection = collection;
        _candidatePoolMultiplier = Math.Max(1, candidatePoolMultiplier);
    }

    /// <summary>
    /// Searches for and returns the most relevant documents for the given query using BM25 scoring.
    /// </summary>
    /// <param name="query">Original user query.</param>
    /// <param name="topK">Maximum number of documents to return.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Documents ordered by descending lexical (BM25) relevance.</returns>
    public async Task<IEnumerable<RagDocument>> RetrieveAsync(string query, int topK, CancellationToken ct = default)
    {
        var queryTerms = Tokenize(query);
        if (queryTerms.Count == 0)
        {
            return Array.Empty<RagDocument>();
        }

        // 1. Fetch a candidate pool via vector search (no provider-agnostic FTS exists in MEVD).
        var poolSize = Math.Max(topK * _candidatePoolMultiplier, 50);
        var queryEmbedding = await _embeddingGenerator.GenerateAsync(query, cancellationToken: ct);

        var candidates = new List<RagDocument>();
        var searchResults = _collection.SearchAsync(
            queryEmbedding.Vector,
            poolSize,
            new VectorSearchOptions<DefaultRagVectorRecord>(),
            ct);

        await foreach (var result in searchResults.WithCancellation(ct))
        {
            candidates.Add(MapToRagDocument(result.Record));
        }

        if (candidates.Count == 0)
        {
            return Array.Empty<RagDocument>();
        }

        // 2. Build BM25 corpus statistics over the candidate pool.
        var tokenizedDocs = candidates.Select(c => Tokenize(c.Content)).ToList();
        double avgDocLength = tokenizedDocs.Average(d => (double)d.Count);
        if (avgDocLength <= 0) avgDocLength = 1;

        var documentFrequency = new Dictionary<string, int>();
        foreach (var docTokens in tokenizedDocs)
        {
            foreach (var term in docTokens.Distinct())
            {
                documentFrequency[term] = documentFrequency.GetValueOrDefault(term) + 1;
            }
        }

        int totalDocs = candidates.Count;

        // 3. Score each candidate with BM25.
        var scored = new List<(RagDocument Doc, double Score)>();
        for (int i = 0; i < candidates.Count; i++)
        {
            var docTokens = tokenizedDocs[i];
            var termCounts = new Dictionary<string, int>();
            foreach (var term in docTokens)
            {
                termCounts[term] = termCounts.GetValueOrDefault(term) + 1;
            }

            double score = 0.0;
            foreach (var term in queryTerms)
            {
                if (!termCounts.TryGetValue(term, out var tf) || tf == 0)
                {
                    continue;
                }

                int df = documentFrequency.GetValueOrDefault(term, 0);
                double idf = Math.Log(1 + (totalDocs - df + 0.5) / (df + 0.5));
                double denom = tf + K1 * (1 - B + B * docTokens.Count / avgDocLength);
                score += idf * (tf * (K1 + 1)) / denom;
            }

            if (score > 0)
            {
                scored.Add((candidates[i], score));
            }
        }

        // 4. Return the top-K by lexical score.
        return scored
            .OrderByDescending(x => x.Score)
            .Take(topK)
            .Select(x =>
            {
                var metadata = new Dictionary<string, object>(x.Doc.Metadata)
                {
                    ["_score"] = x.Score,
                    ["_keyword_score"] = x.Score
                };
                return x.Doc with { Metadata = metadata };
            })
            .ToList();
    }

    private static List<string> Tokenize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new List<string>();
        }

        var tokens = new List<string>();
        foreach (Match match in TokenRegex.Matches(text))
        {
            tokens.Add(match.Value.ToLowerInvariant());
        }
        return tokens;
    }

    private static RagDocument MapToRagDocument(DefaultRagVectorRecord record)
    {
        Dictionary<string, object> metadata = new();
        if (!string.IsNullOrEmpty(record.MetadataJson))
        {
            metadata = JsonSerializer.Deserialize<Dictionary<string, object>>(record.MetadataJson) ?? new();
        }

        metadata["source"] = record.Source;
        metadata["section"] = record.Section;
        metadata["summary"] = record.Summary;

        if (!string.IsNullOrEmpty(record.Keywords))
        {
            metadata["keywords"] = record.Keywords.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        }

        if (!string.IsNullOrEmpty(record.EntitiesJson))
        {
            metadata["entities"] = JsonSerializer.Deserialize<string[]>(record.EntitiesJson) ?? Array.Empty<string>();
        }

        return new RagDocument(
            Id: record.Id,
            Content: record.Content,
            Vector: record.Vector,
            Metadata: metadata);
    }
}
