using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.VectorData;
using RagNet.Abstractions;
using RagNet.Core.Models;
using RagNet.Core.Pipeline;
using Microsoft.Extensions.AI;
using RagNet.Core.Security;

namespace RagNet;

/// <summary>
/// Root configuration builder for the RagNet ecosystem.
/// Provides methods to configure ingestion and named RAG pipelines.
/// </summary>
public class RagBuilder<TRecord> where TRecord : class
{
    protected readonly IServiceCollection _services;
    protected readonly Dictionary<string, RagPipelineBuilder<TRecord>> _pipelines = new();
    protected IngestionPipelineBuilder<TRecord>? _ingestion;
    protected string _collectionName = "ragnet-documents";
    protected int? _vectorDimensions;
    protected string? _distanceFunction;

    /// <summary>
    /// Initializes a new instance of the <see cref="RagBuilder{TRecord}"/> class.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    internal RagBuilder(IServiceCollection services)
    {
        _services = services;
    }

    /// <summary>
    /// Configures the document ingestion pipeline.
    /// </summary>
    /// <param name="configure">The action to configure the ingestion pipeline.</param>
    /// <returns>The current builder instance.</returns>
    public RagBuilder<TRecord> AddIngestion(Action<IngestionPipelineBuilder<TRecord>> configure)
    {
        _ingestion = new IngestionPipelineBuilder<TRecord>(_services, name => _collectionName = name);
        configure(_ingestion);
        return this;
    }

    /// <summary>
    /// Sets the vector store collection name used by both ingestion and retrieval, and optionally
    /// the embedding vector dimension. When <paramref name="vectorDimensions"/> is provided, the
    /// collection is created from a runtime schema definition instead of the default 1536 dimensions
    /// baked into <see cref="DefaultRagVectorRecord"/>.
    /// </summary>
    /// <param name="collectionName">The collection name.</param>
    /// <param name="vectorDimensions">Optional embedding vector dimension (e.g. 768, 1024, 3072).</param>
    /// <param name="distanceFunction">Optional distance function (defaults to cosine similarity).</param>
    /// <returns>The current builder instance.</returns>
    public RagBuilder<TRecord> UseCollection(string collectionName, int? vectorDimensions = null, string? distanceFunction = null)
    {
        if (!string.IsNullOrWhiteSpace(collectionName))
        {
            _collectionName = collectionName;
        }
        if (vectorDimensions.HasValue)
        {
            _vectorDimensions = vectorDimensions;
        }
        if (distanceFunction is not null)
        {
            _distanceFunction = distanceFunction;
        }
        return this;
    }

    /// <summary>
    /// Registers a named RAG pipeline.
    /// </summary>
    /// <param name="name">The name of the pipeline (e.g. "default", "fast").</param>
    /// <param name="configure">The action to configure the named pipeline.</param>
    /// <returns>The current builder instance.</returns>
    public RagBuilder<TRecord> AddPipeline(string name, Action<RagPipelineBuilder<TRecord>> configure)
    {
        var pipelineBuilder = new RagPipelineBuilder<TRecord>(_services);
        configure(pipelineBuilder);
        _pipelines[name] = pipelineBuilder;
        return this;
    }

    /// <summary>
    /// Validates the configuration and registers the necessary services into the container.
    /// </summary>
    internal void Build()
    {
        // Ensure the IOptions infrastructure is available so components depending on
        // IOptions&lt;T&gt; resolve to defaults even when not explicitly configured.
        _services.AddOptions();

        // 1. Resolve mapper. If not registered, register DefaultRagDocumentMapper if TRecord is DefaultRagVectorRecord.
        if (typeof(TRecord) == typeof(DefaultRagVectorRecord))
        {
            _services.TryAddTransient<IRagDocumentMapper<DefaultRagVectorRecord>, DefaultRagDocumentMapper>();
        }

        _services.TryAddTransient<IInputSanitizer, DefaultInputSanitizer>();

        // Register the default vector store collection resolved from the registered VectorStore.
        // Uses TryAdd so callers can override with their own strongly-typed record/collection.
        var collectionName = _collectionName;
        var distanceFunction = _distanceFunction;
        _services.TryAddTransient<VectorStoreCollection<string, TRecord>>(sp =>
        {
            var store = sp.GetRequiredService<VectorStore>();
            int dims = 1536;
            if (_vectorDimensions.HasValue)
            {
                dims = _vectorDimensions.Value;
            }
            else
            {
                var embeddings = sp.GetService<IEmbeddingGenerator<string, Embedding<float>>>();
                if (embeddings != null)
                {
                    try
                    {
                        var dummy = embeddings.GenerateAsync("").GetAwaiter().GetResult();
                        if (dummy.Vector.Length > 0)
                        {
                            dims = dummy.Vector.Length;
                        }
                    }
                    catch
                    {
                        // Fallback on exception (e.g. model offline during startup)
                    }
                }
            }

            var definition = RagNetVectorSchema.CreateDocumentDefinition(dims, distanceFunction);
            return store.GetCollection<string, TRecord>(collectionName, definition);
        });

        // Register IRagPipelineFactory with all the configured pipelines
        _services.AddSingleton<IRagPipelineFactory>(sp =>
        {
            var builtPipelines = new Dictionary<string, Func<IServiceProvider, IRagPipeline>>();
            foreach (var kvp in _pipelines)
            {
                var builder = kvp.Value;
                var components = builder.Build();
                var pipelineName = kvp.Key;
                builtPipelines[pipelineName] = provider =>
                    new DefaultRagPipeline(
                        components,
                        provider,
                        provider.GetService<Microsoft.Extensions.Logging.ILogger<DefaultRagPipeline>>(),
                        pipelineName);
            }

            return new RagPipelineFactory(sp, builtPipelines);
        });

        // If there is only one pipeline registered, register it as a direct IRagPipeline service
        if (_pipelines.Count == 1)
        {
            var onlyName = _pipelines.Keys.First();
            _services.AddTransient<IRagPipeline>(sp =>
                sp.GetRequiredService<IRagPipelineFactory>().Create(onlyName));
        }

        // Build and register the ingestion pipeline if it was configured
        _ingestion?.Build();

        // Run final validations
        ValidateConfiguration();
    }

    protected void ValidateConfiguration()
    {
        if (_pipelines.Count == 0 && _ingestion == null)
        {
            throw new InvalidOperationException(
                "RagNet: You must configure at least one RAG pipeline or the ingestion pipeline.");
        }
    }
}

/// <summary>
/// Root configuration builder for the RagNet ecosystem (DefaultRagVectorRecord version).
/// Provides methods to configure ingestion and named RAG pipelines.
/// </summary>
public class RagBuilder : RagBuilder<DefaultRagVectorRecord>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RagBuilder"/> class.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    internal RagBuilder(IServiceCollection services) : base(services)
    {
    }

    /// <summary>
    /// Configures the document ingestion pipeline.
    /// </summary>
    public RagBuilder AddIngestion(Action<IngestionPipelineBuilder> configure)
    {
        var ingestionBuilder = new IngestionPipelineBuilder(_services, name => _collectionName = name);
        configure(ingestionBuilder);
        _ingestion = ingestionBuilder;
        return this;
    }

    /// <summary>
    /// Sets the vector store collection name used by both ingestion and retrieval.
    /// </summary>
    public new RagBuilder UseCollection(string collectionName, int? vectorDimensions = null, string? distanceFunction = null)
    {
        base.UseCollection(collectionName, vectorDimensions, distanceFunction);
        return this;
    }

    /// <summary>
    /// Registers a named RAG pipeline.
    /// </summary>
    public RagBuilder AddPipeline(string name, Action<RagPipelineBuilder> configure)
    {
        var pipelineBuilder = new RagPipelineBuilder(_services);
        configure(pipelineBuilder);
        _pipelines[name] = pipelineBuilder;
        return this;
    }
}
