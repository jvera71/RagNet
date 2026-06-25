using Microsoft.Extensions.DependencyInjection;
using RagNet.Abstractions;
using RagNet.Core.Ingestion;
using RagNet.Core.Ingestion.Enrichment;
using RagNet.Core.Models;
using RagNet.Core.Options;

namespace RagNet;

/// <summary>
/// Builder for configuring the ingestion pipeline fluently.
/// </summary>
public class IngestionPipelineBuilder<TRecord> where TRecord : class
{
    protected readonly IServiceCollection _services;
    protected readonly Action<string>? _onCollectionNameChanged;
    protected int _embeddingBatchSize = 50;

    /// <summary>
    /// Initializes a new instance of the <see cref="IngestionPipelineBuilder{TRecord}"/> class.
    /// </summary>
    /// <param name="services">The service collection.</param>
    public IngestionPipelineBuilder(IServiceCollection services)
        : this(services, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IngestionPipelineBuilder{TRecord}"/> class.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="onCollectionNameChanged">Callback invoked when the collection name is set, so the
    /// parent <see cref="RagBuilder"/> can register the matching vector collection.</param>
    internal IngestionPipelineBuilder(IServiceCollection services, Action<string>? onCollectionNameChanged)
    {
        _services = services;
        _onCollectionNameChanged = onCollectionNameChanged;
    }

    /// <summary>
    /// Registers a document parser.
    /// </summary>
    /// <typeparam name="TParser">The type of the parser.</typeparam>
    /// <returns>The builder instance.</returns>
    public IngestionPipelineBuilder<TRecord> AddParser<TParser>()
        where TParser : class, IDocumentParser
    {
        _services.AddTransient<IDocumentParser, TParser>();
        return this;
    }

    /// <summary>
    /// Configures the semantic chunker.
    /// </summary>
    /// <typeparam name="TChunker">The type of the chunker.</typeparam>
    /// <param name="configure">Optional configuration action.</param>
    /// <returns>The builder instance.</returns>
    public IngestionPipelineBuilder<TRecord> UseSemanticChunker<TChunker>(Action<object>? configure = null)
        where TChunker : class, ISemanticChunker
    {
        _services.AddTransient<ISemanticChunker, TChunker>();
        return this;
    }

    /// <summary>
    /// Enables LLM-based metadata enrichment.
    /// </summary>
    /// <param name="extractEntities">Whether to extract named entities.</param>
    /// <param name="extractKeywords">Whether to extract keywords.</param>
    /// <param name="generateSummary">Whether to generate a summary.</param>
    /// <returns>The builder instance.</returns>
    public IngestionPipelineBuilder<TRecord> UseLLMMetadataEnrichment(
        bool extractEntities = true,
        bool extractKeywords = true,
        bool generateSummary = true)
    {
        _services.AddTransient<IMetadataEnricher, LLMMetadataEnricher>();
        _services.Configure<LLMMetadataEnricherOptions>(options =>
        {
            options.ExtractEntities = extractEntities;
            options.ExtractKeywords = extractKeywords;
            options.GenerateSummary = generateSummary;
        });
        return this;
    }

    /// <summary>
    /// Configures the embedding batch size.
    /// </summary>
    /// <param name="batchSize">The batch size.</param>
    /// <returns>The builder instance.</returns>
    public IngestionPipelineBuilder<TRecord> WithEmbeddingBatchSize(int batchSize)
    {
        _embeddingBatchSize = batchSize;
        return this;
    }

    /// <summary>
    /// Configures the target vector collection name. The matching vector collection is
    /// registered by the parent <see cref="RagBuilder"/> so that ingestion and retrieval
    /// share the same collection.
    /// </summary>
    /// <param name="collectionName">The collection name.</param>
    /// <returns>The builder instance.</returns>
    public IngestionPipelineBuilder<TRecord> UseCollection(string collectionName)
    {
        if (!string.IsNullOrWhiteSpace(collectionName))
        {
            _onCollectionNameChanged?.Invoke(collectionName);
        }
        return this;
    }

    /// <summary>
    /// Validates and finalizes ingestion configuration.
    /// </summary>
    internal virtual void Build()
    {
        _services.AddTransient<EmbeddingBatcher>(sp => new EmbeddingBatcher(_embeddingBatchSize));
        _services.AddTransient<IIngestionPipeline, IngestionPipeline<TRecord>>();
    }
}

/// <summary>
/// Non-generic builder for configuring the ingestion pipeline fluently, using <see cref="DefaultRagVectorRecord"/>.
/// </summary>
public class IngestionPipelineBuilder : IngestionPipelineBuilder<DefaultRagVectorRecord>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="IngestionPipelineBuilder"/> class.
    /// </summary>
    /// <param name="services">The service collection.</param>
    public IngestionPipelineBuilder(IServiceCollection services)
        : base(services, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IngestionPipelineBuilder"/> class.
    /// </summary>
    internal IngestionPipelineBuilder(IServiceCollection services, Action<string>? onCollectionNameChanged)
        : base(services, onCollectionNameChanged)
    {
    }

    /// <summary>
    /// Registers a document parser.
    /// </summary>
    public new IngestionPipelineBuilder AddParser<TParser>()
        where TParser : class, IDocumentParser
    {
        base.AddParser<TParser>();
        return this;
    }

    /// <summary>
    /// Configures the semantic chunker.
    /// </summary>
    public new IngestionPipelineBuilder UseSemanticChunker<TChunker>(Action<object>? configure = null)
        where TChunker : class, ISemanticChunker
    {
        base.UseSemanticChunker<TChunker>(configure);
        return this;
    }

    /// <summary>
    /// Enables LLM-based metadata enrichment.
    /// </summary>
    public new IngestionPipelineBuilder UseLLMMetadataEnrichment(
        bool extractEntities = true,
        bool extractKeywords = true,
        bool generateSummary = true)
    {
        base.UseLLMMetadataEnrichment(extractEntities, extractKeywords, generateSummary);
        return this;
    }

    /// <summary>
    /// Configures the embedding batch size.
    /// </summary>
    public new IngestionPipelineBuilder WithEmbeddingBatchSize(int batchSize)
    {
        base.WithEmbeddingBatchSize(batchSize);
        return this;
    }

    /// <summary>
    /// Configures the target vector collection name.
    /// </summary>
    public new IngestionPipelineBuilder UseCollection(string collectionName)
    {
        base.UseCollection(collectionName);
        return this;
    }
}
