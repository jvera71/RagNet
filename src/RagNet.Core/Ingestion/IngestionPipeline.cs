using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.VectorData;
using RagNet.Abstractions;
using RagNet.Core.Diagnostics;
using RagNet.Core.Models;

namespace RagNet.Core.Ingestion;

/// <summary>
/// Default implementation of the ingestion pipeline that orchestrates
/// parsing, chunking, enrichment, embedding, and storage.
/// </summary>
public class IngestionPipeline : IIngestionPipeline
{
    private const int MaxUpsertAttempts = 3;

    private readonly IEnumerable<IDocumentParser> _parsers;
    private readonly ISemanticChunker _chunker;
    private readonly IMetadataEnricher? _enricher;
    private readonly IEmbeddingGenerator<string, Embedding<float>>? _embeddingGenerator;
    private readonly VectorStoreCollection<string, DefaultRagVectorRecord> _vectorCollection;
    private readonly EmbeddingBatcher _embeddingBatcher;
    private readonly ILogger<IngestionPipeline>? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="IngestionPipeline"/> class.
    /// </summary>
    public IngestionPipeline(
        IEnumerable<IDocumentParser> parsers,
        ISemanticChunker chunker,
        VectorStoreCollection<string, DefaultRagVectorRecord> vectorCollection,
        IMetadataEnricher? enricher = null,
        IEmbeddingGenerator<string, Embedding<float>>? embeddingGenerator = null,
        EmbeddingBatcher? embeddingBatcher = null,
        ILogger<IngestionPipeline>? logger = null)
    {
        _parsers = parsers;
        _chunker = chunker;
        _vectorCollection = vectorCollection;
        _enricher = enricher;
        _embeddingGenerator = embeddingGenerator;
        _embeddingBatcher = embeddingBatcher ?? new EmbeddingBatcher();
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<IngestionResult> IngestAsync(Stream documentStream, string fileName, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var extension = Path.GetExtension(fileName).ToLowerInvariant();

        using var activity = RagNetActivitySources.Ingestion.StartActivity("RagNet.Ingestion.Ingest");
        activity?.SetTag("ragnet.ingestion.file", fileName);

        // 1. Resolve parser
        var parser = _parsers.FirstOrDefault(p => p.SupportedExtensions.Contains(extension));
        if (parser == null)
        {
            _logger?.LogWarning("No parser found for extension '{Extension}' (file '{File}').", extension, fileName);
            return new IngestionResult
            {
                ChunkCount = 0,
                Duration = stopwatch.Elapsed,
                Errors = new[] { $"No parser found for extension '{extension}'" }
            };
        }

        try
        {
            // 2. Parse
            var documentNode = await parser.ParseAsync(documentStream, fileName, ct);

            // 3. Chunk
            var chunks = await _chunker.ChunkAsync(documentNode, ct);
            var chunkList = chunks.ToList();

            // 4. Enrich
            if (_enricher != null)
            {
                var enriched = await _enricher.EnrichAsync(chunkList, ct);
                chunkList = enriched.ToList();
            }

            // 5. Embed
            if (_embeddingGenerator != null)
            {
                var embedded = await _embeddingBatcher.EmbedInBatchesAsync(chunkList, _embeddingGenerator, ct);
                chunkList = embedded.ToList();
            }

            // 6. Map to Vector Records
            var mappedRecords = chunkList.Select(MapToVectorRecord).ToList();

            // 7. Store
            await _vectorCollection.EnsureCollectionExistsAsync(cancellationToken: ct);

            foreach (var record in mappedRecords)
            {
                ct.ThrowIfCancellationRequested();
                await UpsertWithRetryAsync(record, ct);
            }

            stopwatch.Stop();

            RagNetMetrics.DocumentsIngested.Add(1);
            RagNetMetrics.ChunksCreated.Add(chunkList.Count);
            RagNetMetrics.IngestionLatency.Record(stopwatch.Elapsed.TotalMilliseconds);

            _logger?.LogInformation(
                "Ingested '{File}' into {Chunks} chunks in {ElapsedMs}ms.",
                fileName, chunkList.Count, stopwatch.ElapsedMilliseconds);

            return new IngestionResult
            {
                ChunkCount = chunkList.Count,
                Duration = stopwatch.Elapsed
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            activity?.SetTag("error", true);
            _logger?.LogError(ex, "Ingestion failed for '{File}'.", fileName);
            return new IngestionResult
            {
                ChunkCount = 0,
                Duration = stopwatch.Elapsed,
                Errors = new[] { $"Ingestion failed: {ex.Message}" }
            };
        }
    }

    private async Task UpsertWithRetryAsync(DefaultRagVectorRecord record, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await _vectorCollection.UpsertAsync(record, cancellationToken: ct);
                return;
            }
            catch (Exception ex) when (attempt < MaxUpsertAttempts && ex is not OperationCanceledException)
            {
                var delay = TimeSpan.FromMilliseconds(200 * attempt);
                _logger?.LogWarning(ex,
                    "Upsert attempt {Attempt}/{Max} failed for record '{Id}'. Retrying in {Delay}ms.",
                    attempt, MaxUpsertAttempts, record.Id, delay.TotalMilliseconds);
                await Task.Delay(delay, ct);
            }
        }
    }

    private DefaultRagVectorRecord MapToVectorRecord(RagDocument doc)
    {
        doc.Metadata.TryGetValue("source", out var source);
        doc.Metadata.TryGetValue("section", out var section);
        doc.Metadata.TryGetValue("summary", out var summary);

        string keywords = string.Empty;
        if (doc.Metadata.TryGetValue("keywords", out var kwObj) && kwObj is string[] kwArray)
        {
            keywords = string.Join(", ", kwArray);
        }

        string entitiesJson = string.Empty;
        if (doc.Metadata.TryGetValue("entities", out var entObj))
        {
            entitiesJson = System.Text.Json.JsonSerializer.Serialize(entObj);
        }

        string metadataJson = System.Text.Json.JsonSerializer.Serialize(doc.Metadata);

        return new DefaultRagVectorRecord
        {
            Id = doc.Id,
            Content = doc.Content,
            Source = source?.ToString() ?? string.Empty,
            Section = section?.ToString() ?? string.Empty,
            Keywords = keywords,
            Summary = summary?.ToString() ?? string.Empty,
            EntitiesJson = entitiesJson,
            MetadataJson = metadataJson,
            Vector = doc.Vector
        };
    }
}
