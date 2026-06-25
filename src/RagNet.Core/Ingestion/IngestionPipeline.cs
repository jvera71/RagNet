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
public class IngestionPipeline<TRecord> : IIngestionPipeline where TRecord : class
{
    private const int MaxUpsertAttempts = 3;

    private readonly IEnumerable<IDocumentParser> _parsers;
    private readonly ISemanticChunker _chunker;
    private readonly IMetadataEnricher? _enricher;
    private readonly IEmbeddingGenerator<string, Embedding<float>>? _embeddingGenerator;
    private readonly VectorStoreCollection<string, TRecord> _vectorCollection;
    private readonly IRagDocumentMapper<TRecord> _mapper;
    private readonly EmbeddingBatcher _embeddingBatcher;
    private readonly ILogger<IngestionPipeline<TRecord>>? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="IngestionPipeline{TRecord}"/> class.
    /// </summary>
    public IngestionPipeline(
        IEnumerable<IDocumentParser> parsers,
        ISemanticChunker chunker,
        VectorStoreCollection<string, TRecord> vectorCollection,
        IRagDocumentMapper<TRecord> mapper,
        IMetadataEnricher? enricher = null,
        IEmbeddingGenerator<string, Embedding<float>>? embeddingGenerator = null,
        EmbeddingBatcher? embeddingBatcher = null,
        ILogger<IngestionPipeline<TRecord>>? logger = null)
    {
        _parsers = parsers;
        _chunker = chunker;
        _vectorCollection = vectorCollection;
        _mapper = mapper;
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
            var mappedRecords = chunkList.Select(_mapper.ToRecord).ToList();

            // 7. Store
            await _vectorCollection.EnsureCollectionExistsAsync(cancellationToken: ct);

            for (int i = 0; i < mappedRecords.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var record = mappedRecords[i];
                var originalDoc = chunkList[i];
                await UpsertWithRetryAsync(record, originalDoc.Id, ct);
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

    private async Task UpsertWithRetryAsync(TRecord record, string recordId, CancellationToken ct)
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
                    attempt, MaxUpsertAttempts, recordId, delay.TotalMilliseconds);
                await Task.Delay(delay, ct);
            }
        }
    }
}
