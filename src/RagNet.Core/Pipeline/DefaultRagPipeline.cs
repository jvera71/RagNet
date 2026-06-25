using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;
using RagNet.Abstractions;
using RagNet.Core.Diagnostics;

namespace RagNet.Core.Pipeline;

/// <summary>
/// Default implementation of the RAG Pipeline executing a chain of middlewares.
/// </summary>
public class DefaultRagPipeline : IRagPipeline
{
    private readonly RagPipelineComponents _components;
    private readonly IServiceProvider _services;
    private readonly ILogger<DefaultRagPipeline>? _logger;
    private readonly string _pipelineName;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultRagPipeline"/> class.
    /// </summary>
    /// <param name="components">The compiled pipeline components.</param>
    /// <param name="services">The service provider used to create an execution scope per request.</param>
    /// <param name="logger">Optional logger for structured logging.</param>
    /// <param name="pipelineName">The name of the pipeline.</param>
    public DefaultRagPipeline(
        RagPipelineComponents components,
        IServiceProvider services,
        ILogger<DefaultRagPipeline>? logger = null,
        string pipelineName = "default")
    {
        _components = components;
        _services = services;
        _logger = logger;
        _pipelineName = pipelineName;
    }

    /// <summary>
    /// Executes the pipeline sequentially.
    /// </summary>
    /// <param name="query">User query.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The generated response.</returns>
    public async Task<RagResponse> ExecuteAsync(string query, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        using var activity = RagNetActivitySources.Pipeline.StartActivity(
            "RagNet.Pipeline.Execute",
            ActivityKind.Server);

        activity?.SetTag("ragnet.query.original", query);
        activity?.SetTag("ragnet.query.length", query.Length);

        _logger?.LogInformation(
            "RagNet pipeline '{PipelineName}' started for query: {Query}",
            _pipelineName, query);

        using var scope = _services.CreateScope();

        try
        {
            var context = new RagPipelineContext
            {
                OriginalQuery = query,
                CancellationToken = ct,
                Services = scope.ServiceProvider
            };

            var response = await _components.Execute(context);

            activity?.SetStatus(ActivityStatusCode.Ok);

            _logger?.LogInformation(
                "RagNet pipeline '{PipelineName}' completed in {ElapsedMs}ms. " +
                "Documents: {DocCount}, Citations: {CitationCount}",
                _pipelineName, sw.ElapsedMilliseconds, context.RetrievedDocuments.Count(), response.Citations.Count);

            return response;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            activity?.AddException(ex);

            _logger?.LogError(ex,
                "RagNet pipeline '{PipelineName}' failed: {ErrorMessage}",
                _pipelineName, ex.Message);

            throw;
        }
        finally
        {
            sw.Stop();
            RagNetMetrics.QueriesProcessed.Add(1, new KeyValuePair<string, object?>("pipeline", _pipelineName));
            RagNetMetrics.QueryLatency.Record(sw.Elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("pipeline", _pipelineName));
        }
    }

    /// <summary>
    /// Executes the pipeline and returns a streaming response.
    /// Runs transformation, retrieval and reranking, then streams generation token by token.
    /// </summary>
    /// <param name="query">User query.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An asynchronous stream of response fragments.</returns>
    public async IAsyncEnumerable<StreamingRagResponse> ExecuteStreamingAsync(
        string query,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var scope = _services.CreateScope();

        var context = new RagPipelineContext
        {
            OriginalQuery = query,
            CancellationToken = ct,
            Services = scope.ServiceProvider
        };

        // Mark this as a preparation-only run so short-circuiting middlewares
        // (e.g. semantic cache) do not interfere with streaming.
        context.Properties["__prepareOnly"] = true;

        // Run transformation → retrieval → reranking, leaving candidates in the context.
        await _components.Prepare(context);

        if (_components.GeneratorResolver is null)
        {
            yield return new StreamingRagResponse
            {
                ContentFragment = string.Empty,
                IsComplete = true
            };
            yield break;
        }

        var generator = _components.GeneratorResolver(context.Services);
        var documents = context.RetrievedDocuments;

        var stream = generator
            .GenerateStreamingAsync(query, documents, ct);

        var processors = context.Services.GetServices<IStreamingPostProcessor>();
        foreach (var processor in processors)
        {
            stream = processor.ProcessAsync(stream, context.Properties);
        }

        await foreach (var fragment in stream.WithCancellation(ct))
        {
            yield return fragment;
        }
    }
}
