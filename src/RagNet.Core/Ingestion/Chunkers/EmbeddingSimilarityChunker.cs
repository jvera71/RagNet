using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using RagNet.Abstractions;
using RagNet.Core.Options;

namespace RagNet.Core.Ingestion.Chunkers;

/// <summary>
/// Groups consecutive sentences or paragraphs based on the cosine similarity
/// of their embeddings. Creates a new chunk when the similarity between the
/// current chunk (rolling-window average) and the next paragraph drops below a threshold.
/// </summary>
public class EmbeddingSimilarityChunker : ISemanticChunker
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly EmbeddingSimilarityChunkerOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmbeddingSimilarityChunker"/> class.
    /// </summary>
    /// <param name="embeddingGenerator">Generator used to create embeddings for similarity comparison.</param>
    /// <param name="options">The chunker options.</param>
    public EmbeddingSimilarityChunker(
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        IOptions<EmbeddingSimilarityChunkerOptions> options)
    {
        _embeddingGenerator = embeddingGenerator;
        _options = options.Value;
    }

    /// <summary>
    /// Splits a parsed document into semantic fragments using embedding similarity.
    /// </summary>
    /// <param name="rootNode">Root node of the parsed document.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Collection of RAG documents (chunks) without assigned vectors.</returns>
    public async Task<IEnumerable<RagDocument>> ChunkAsync(DocumentNode rootNode, CancellationToken ct = default)
    {
        var paragraphs = FlattenToParagraphs(rootNode);
        if (paragraphs.Count == 0) return Enumerable.Empty<RagDocument>();

        // Generate embeddings for all paragraphs in batches
        var textsToEmbed = paragraphs.Select(p => p.text).ToList();
        var vectors = new List<float[]>();
        int batchSize = Math.Max(1, _options.MaxBatchSize);
        var batches = textsToEmbed.Chunk(batchSize);

        foreach (var batch in batches)
        {
            ct.ThrowIfCancellationRequested();
            var batchEmbeddings = await _embeddingGenerator.GenerateAsync(batch, cancellationToken: ct);
            vectors.AddRange(batchEmbeddings.Select(e => e.Vector.ToArray()));
        }

        var chunks = new List<RagDocument>();
        var currentIndices = new List<int>();
        int currentLength = 0;
        int windowSize = Math.Max(1, _options.WindowSize);

        for (int i = 0; i < paragraphs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var text = paragraphs[i].text;

            if (currentIndices.Count == 0)
            {
                currentIndices.Add(i);
                currentLength += text.Length;
                continue;
            }

            // Compare the next paragraph against the rolling-window average of the current chunk.
            var windowVectors = currentIndices
                .Skip(Math.Max(0, currentIndices.Count - windowSize))
                .Select(idx => vectors[idx])
                .ToList();
            var windowMean = ComputeMeanVector(windowVectors);

            float similarity = CalculateCosineSimilarity(windowMean, vectors[i]);

            bool isBreakPoint = similarity < _options.SimilarityThreshold;
            bool isTooLarge = currentLength + text.Length > _options.MaxChunkSize;

            if ((isBreakPoint && currentLength >= _options.MinChunkSize) || isTooLarge)
            {
                chunks.Add(CreateRagDocument(
                    currentIndices.Select(idx => paragraphs[idx].text).ToList(),
                    paragraphs[currentIndices[^1]].contextTitle));
                currentIndices.Clear();
                currentLength = 0;
            }

            currentIndices.Add(i);
            currentLength += text.Length;
        }

        // Add remaining
        if (currentIndices.Count > 0)
        {
            chunks.Add(CreateRagDocument(
                currentIndices.Select(idx => paragraphs[idx].text).ToList(),
                paragraphs[currentIndices[^1]].contextTitle));
        }

        return chunks;
    }

    private RagDocument CreateRagDocument(List<string> texts, string contextTitle)
    {
        return new RagDocument(
            Id: Guid.NewGuid().ToString(),
            Content: string.Join("\n", texts),
            Vector: ReadOnlyMemory<float>.Empty,
            Metadata: new Dictionary<string, object>
            {
                { "chunkType", "embeddingSimilarity" },
                { "contextTitle", contextTitle }
            }
        );
    }

    private static float[] ComputeMeanVector(List<float[]> vectors)
    {
        if (vectors.Count == 0) return Array.Empty<float>();

        int dim = vectors[0].Length;
        var mean = new float[dim];
        foreach (var vector in vectors)
        {
            for (int i = 0; i < dim && i < vector.Length; i++)
            {
                mean[i] += vector[i];
            }
        }

        for (int i = 0; i < dim; i++)
        {
            mean[i] /= vectors.Count;
        }

        return mean;
    }

    private static float CalculateCosineSimilarity(ReadOnlySpan<float> vector1, ReadOnlySpan<float> vector2)
    {
        if (vector1.Length != vector2.Length || vector1.Length == 0) return 0f;

        float dotProduct = 0f;
        float norm1 = 0f;
        float norm2 = 0f;

        for (int i = 0; i < vector1.Length; i++)
        {
            dotProduct += vector1[i] * vector2[i];
            norm1 += vector1[i] * vector1[i];
            norm2 += vector2[i] * vector2[i];
        }

        if (norm1 == 0f || norm2 == 0f) return 0f;

        return (float)(dotProduct / (Math.Sqrt(norm1) * Math.Sqrt(norm2)));
    }

    private List<(string text, string contextTitle)> FlattenToParagraphs(DocumentNode node, string currentTitle = "")
    {
        var result = new List<(string, string)>();

        if (node.NodeType == DocumentNodeType.Heading || node.NodeType == DocumentNodeType.Section)
        {
            currentTitle = node.Content;
        }
        else if (node.NodeType == DocumentNodeType.Paragraph || node.NodeType == DocumentNodeType.ListItem || node.NodeType == DocumentNodeType.Table || node.NodeType == DocumentNodeType.Quote || node.NodeType == DocumentNodeType.CodeBlock)
        {
            if (!string.IsNullOrWhiteSpace(node.Content))
            {
                result.Add((node.Content, currentTitle));
            }
        }

        foreach (var child in node.Children)
        {
            result.AddRange(FlattenToParagraphs(child, currentTitle));
        }

        return result;
    }
}
