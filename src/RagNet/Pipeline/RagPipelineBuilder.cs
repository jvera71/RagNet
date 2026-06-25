using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;
using RagNet.Abstractions;
using RagNet.Core.Caching;
using RagNet.Core.Models;
using RagNet.Core.Options;
using RagNet.Core.Pipeline;
using RagNet.Core.Pipeline.Middlewares;
using RagNet.Core.Retrieval.Retrievers;

namespace RagNet;

/// <summary>
/// Provides a Fluent API to configure complex RAG pipelines.
/// Each step is composed as a middleware that resolves its dependencies from the
/// per-request scope exposed via <see cref="RagPipelineContext.Services"/>.
/// </summary>
public class RagPipelineBuilder<TRecord> where TRecord : class
{
    internal const string VectorRetrieverKey = "ragnet-vector";
    internal const string KeywordRetrieverKey = "ragnet-keyword";

    private readonly IServiceCollection _services;
    private readonly List<Func<RagPipelineDelegate, RagPipelineDelegate>> _middlewares = new();
    private Func<IServiceProvider, IRagGenerator>? _generatorResolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="RagPipelineBuilder{TRecord}"/> class.
    /// </summary>
    /// <param name="services">The service collection.</param>
    internal RagPipelineBuilder(IServiceCollection services)
    {
        _services = services;
    }

    /// <summary>
    /// Adds a query transformation step to the pipeline.
    /// </summary>
    /// <typeparam name="TTransformer">The type of the query transformer.</typeparam>
    /// <returns>The builder instance.</returns>
    public RagPipelineBuilder<TRecord> UseQueryTransformation<TTransformer>()
        where TTransformer : class, IQueryTransformer
    {
        _services.TryAddTransient<TTransformer>();
        _middlewares.Add(next => ctx =>
        {
            var transformer = ctx.Services.GetRequiredService<TTransformer>();
            var sanitizer = ctx.Services.GetRequiredService<IInputSanitizer>();
            return new QueryTransformationMiddleware(next, transformer, sanitizer).InvokeAsync(ctx);
        });
        return this;
    }

    /// <summary>
    /// Adds a generic retrieval step to the pipeline using the specified retriever type.
    /// </summary>
    /// <typeparam name="TRetriever">The retriever type.</typeparam>
    /// <param name="topK">The maximum number of documents to retrieve per query.</param>
    /// <returns>The builder instance.</returns>
    public RagPipelineBuilder<TRecord> UseRetrieval<TRetriever>(int topK = 20)
        where TRetriever : class, IRetriever
    {
        _services.TryAddTransient<TRetriever>();
        _middlewares.Add(next => ctx =>
        {
            var retriever = ctx.Services.GetRequiredService<TRetriever>();
            return new RetrievalMiddleware(next, retriever, topK).InvokeAsync(ctx);
        });
        return this;
    }

    /// <summary>
    /// Adds pure vector retrieval to the pipeline.
    /// </summary>
    /// <param name="topK">The maximum number of documents to retrieve.</param>
    /// <returns>The builder instance.</returns>
    public RagPipelineBuilder<TRecord> UseVectorRetrieval(int topK = 20)
    {
        _services.TryAddTransient<VectorRetriever<TRecord>>();
        _middlewares.Add(next => ctx =>
        {
            var retriever = ctx.Services.GetRequiredService<VectorRetriever<TRecord>>();
            return new RetrievalMiddleware(next, retriever, topK).InvokeAsync(ctx);
        });
        return this;
    }

    /// <summary>
    /// Adds hybrid retrieval (vector + keyword, fused with RRF) to the pipeline.
    /// Registers the vector and keyword sub-retrievers as keyed services.
    /// </summary>
    /// <param name="alpha">RRF balance between vector (1.0) and keyword (0.0).</param>
    /// <param name="expandedTopK">The top-K to retrieve per sub-retriever before fusion.</param>
    /// <returns>The builder instance.</returns>
    public RagPipelineBuilder<TRecord> UseHybridRetrieval(double alpha = 0.5, int expandedTopK = 20)
    {
        _services.AddKeyedTransient<IRetriever, VectorRetriever<TRecord>>(VectorRetrieverKey);
        _services.AddKeyedTransient<IRetriever, KeywordRetriever<TRecord>>(KeywordRetrieverKey);
        _services.Configure<HybridRetrieverOptions>(o =>
        {
            o.Alpha = alpha;
            o.ExpandedTopK = expandedTopK;
        });
        _services.TryAddTransient<HybridRetriever>(sp => new HybridRetriever(
            sp.GetRequiredKeyedService<IRetriever>(VectorRetrieverKey),
            sp.GetRequiredKeyedService<IRetriever>(KeywordRetrieverKey),
            sp.GetRequiredService<IOptions<HybridRetrieverOptions>>()));

        _middlewares.Add(next => ctx =>
        {
            var retriever = ctx.Services.GetRequiredService<HybridRetriever>();
            return new RetrievalMiddleware(next, retriever, expandedTopK).InvokeAsync(ctx);
        });
        return this;
    }

    /// <summary>
    /// Adds reranking to the pipeline.
    /// </summary>
    /// <typeparam name="TReranker">The type of the document reranker.</typeparam>
    /// <param name="topK">The final top-K documents to return.</param>
    /// <returns>The builder instance.</returns>
    public RagPipelineBuilder<TRecord> UseReranking<TReranker>(int topK = 5)
        where TReranker : class, IDocumentReranker
    {
        _services.TryAddTransient<TReranker>();
        _middlewares.Add(next => ctx =>
        {
            var reranker = ctx.Services.GetRequiredService<TReranker>();
            return new RerankingMiddleware(next, reranker, topK).InvokeAsync(ctx);
        });
        return this;
    }

    /// <summary>
    /// Enables a semantic cache around the whole pipeline. On a cache hit the cached
    /// response is returned without running retrieval or generation; on a miss the
    /// produced response is stored for future semantically-similar queries.
    /// Requires a registered <see cref="VectorStore"/> and <see cref="IEmbeddingGenerator{TInput, TEmbedding}"/>.
    /// </summary>
    public RagPipelineBuilder<TRecord> UseSemanticCache(
        double similarityThreshold = 0.95,
        TimeSpan? maxAge = null,
        string collectionName = "ragnet-semantic-cache",
        int? vectorDimensions = null,
        string? distanceFunction = null)
    {
        _services.TryAddTransient<VectorStoreCollection<string, CacheRecord>>(sp =>
        {
            var store = sp.GetRequiredService<VectorStore>();
            
            int dims = 1536;
            if (vectorDimensions.HasValue)
            {
                dims = vectorDimensions.Value;
            }
            else
            {
                var embeddings = sp.GetService<IEmbeddingGenerator<string, Embedding<float>>>();
                if (embeddings != null)
                {
                    try
                    {
                        var dummy = embeddings.GenerateAsync("dummy").GetAwaiter().GetResult();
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

            var definition = RagNetVectorSchema.CreateCacheDefinition(dims, distanceFunction);
            return store.GetCollection<string, CacheRecord>(collectionName, definition);
        });

        _services.TryAddTransient<SemanticCache>(sp => new SemanticCache(
            sp.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>(),
            sp.GetRequiredService<VectorStoreCollection<string, CacheRecord>>(),
            similarityThreshold,
            maxAge));

        // Insert at index 0 so the cache becomes the outermost middleware.
        _middlewares.Insert(0, next => async ctx =>
        {
            // Skip caching on streaming preparation runs to avoid storing placeholders.
            if (ctx.Properties.ContainsKey("__prepareOnly"))
            {
                return await next(ctx);
            }

            var cache = ctx.Services.GetService<SemanticCache>();
            if (cache is null)
            {
                return await next(ctx);
            }

            var cached = await cache.GetAsync(ctx.OriginalQuery, ctx.CancellationToken);
            if (cached is not null)
            {
                return cached;
            }

            var response = await next(ctx);
            await cache.SetAsync(ctx.OriginalQuery, response, ctx.CancellationToken);
            return response;
        });
        return this;
    }

    /// <summary>
    /// Configures the pipeline to generate responses using the registered <see cref="IRagGenerator"/>.
    /// </summary>
    /// <returns>The builder instance.</returns>
    public RagPipelineBuilder<TRecord> UseGenerator()
    {
        _generatorResolver = sp => sp.GetRequiredService<IRagGenerator>();
        return this;
    }

    /// <summary>
    /// Configures the pipeline to generate responses using the specified generator type.
    /// </summary>
    /// <typeparam name="TGenerator">The generator type.</typeparam>
    /// <returns>The builder instance.</returns>
    public RagPipelineBuilder<TRecord> UseGenerator<TGenerator>()
        where TGenerator : class, IRagGenerator
    {
        _services.TryAddTransient<TGenerator>();
        _generatorResolver = sp => sp.GetRequiredService<TGenerator>();
        return this;
    }

    /// <summary>
    /// Uses the Semantic Kernel generator (resolved as <see cref="IRagGenerator"/>).
    /// The concrete generator must be registered via <c>AddSemanticKernelRagGenerator</c>.
    /// </summary>
    /// <param name="configure">Reserved for future use.</param>
    /// <returns>The builder instance.</returns>
    public RagPipelineBuilder<TRecord> UseSemanticKernelGenerator(Action<object>? configure = null)
    {
        return UseGenerator();
    }

    /// <summary>
    /// Adds a custom middleware function to the pipeline.
    /// </summary>
    /// <param name="middleware">The middleware logic.</param>
    /// <returns>The builder instance.</returns>
    public RagPipelineBuilder<TRecord> Use(
        Func<RagPipelineContext, Func<RagPipelineContext, Task<RagResponse>>, Task<RagResponse>> middleware)
    {
        _middlewares.Add(next => ctx => middleware(ctx, c => next(c)));
        return this;
    }

    /// <summary>
    /// Builds the compiled pipeline components.
    /// </summary>
    /// <returns>The compiled pipeline.</returns>
    internal RagPipelineComponents Build()
    {
        // Preparation path: middlewares only, terminating with an empty response.
        RagPipelineDelegate prepare = _ => Task.FromResult(EmptyResponse());
        foreach (var middleware in _middlewares.AsEnumerable().Reverse())
        {
            prepare = middleware(prepare);
        }

        // Execution path: middlewares followed by a generation terminal (if configured).
        RagPipelineDelegate executeTerminal;
        if (_generatorResolver is not null)
        {
            var resolver = _generatorResolver;
            executeTerminal = ctx =>
            {
                var generator = resolver(ctx.Services);
                return new GenerationMiddleware(_ => Task.FromResult(EmptyResponse()), generator).InvokeAsync(ctx);
            };
        }
        else
        {
            executeTerminal = ctx => Task.FromResult(ctx.Response ?? EmptyResponse());
        }

        RagPipelineDelegate execute = executeTerminal;
        foreach (var middleware in _middlewares.AsEnumerable().Reverse())
        {
            execute = middleware(execute);
        }

        return new RagPipelineComponents
        {
            Execute = execute,
            Prepare = prepare,
            GeneratorResolver = _generatorResolver
        };
    }

    private static RagResponse EmptyResponse() => new() { Answer = string.Empty };
}

/// <summary>
/// Non-generic pipeline builder for backwards compatibility, using <see cref="DefaultRagVectorRecord"/>.
/// </summary>
public class RagPipelineBuilder : RagPipelineBuilder<DefaultRagVectorRecord>
{
    internal RagPipelineBuilder(IServiceCollection services) : base(services)
    {
    }

    public new RagPipelineBuilder UseQueryTransformation<TTransformer>()
        where TTransformer : class, IQueryTransformer
    {
        base.UseQueryTransformation<TTransformer>();
        return this;
    }

    public new RagPipelineBuilder UseRetrieval<TRetriever>(int topK = 20)
        where TRetriever : class, IRetriever
    {
        base.UseRetrieval<TRetriever>(topK);
        return this;
    }

    public new RagPipelineBuilder UseVectorRetrieval(int topK = 20)
    {
        base.UseVectorRetrieval(topK);
        return this;
    }

    public new RagPipelineBuilder UseHybridRetrieval(double alpha = 0.5, int expandedTopK = 20)
    {
        base.UseHybridRetrieval(alpha, expandedTopK);
        return this;
    }

    public new RagPipelineBuilder UseReranking<TReranker>(int topK = 5)
        where TReranker : class, IDocumentReranker
    {
        base.UseReranking<TReranker>(topK);
        return this;
    }

    public new RagPipelineBuilder UseSemanticCache(
        double similarityThreshold = 0.95,
        TimeSpan? maxAge = null,
        string collectionName = "ragnet-semantic-cache",
        int? vectorDimensions = null,
        string? distanceFunction = null)
    {
        base.UseSemanticCache(similarityThreshold, maxAge, collectionName, vectorDimensions, distanceFunction);
        return this;
    }

    public new RagPipelineBuilder UseGenerator()
    {
        base.UseGenerator();
        return this;
    }

    public new RagPipelineBuilder UseGenerator<TGenerator>()
        where TGenerator : class, IRagGenerator
    {
        base.UseGenerator<TGenerator>();
        return this;
    }

    public new RagPipelineBuilder UseSemanticKernelGenerator(Action<object>? configure = null)
    {
        base.UseSemanticKernelGenerator(configure);
        return this;
    }

    public new RagPipelineBuilder Use(
        Func<RagPipelineContext, Func<RagPipelineContext, Task<RagResponse>>, Task<RagResponse>> middleware)
    {
        base.Use(middleware);
        return this;
    }
}
