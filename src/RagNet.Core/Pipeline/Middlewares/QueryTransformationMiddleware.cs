using RagNet.Abstractions;

namespace RagNet.Core.Pipeline.Middlewares;

/// <summary>
/// Middleware for transforming queries before retrieval.
/// </summary>
public class QueryTransformationMiddleware
{
    private readonly RagPipelineDelegate _next;
    private readonly IQueryTransformer _transformer;
    private readonly IInputSanitizer _sanitizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="QueryTransformationMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next middleware in the pipeline.</param>
    /// <param name="transformer">The query transformer to apply.</param>
    /// <param name="sanitizer">The input sanitizer to apply.</param>
    public QueryTransformationMiddleware(
        RagPipelineDelegate next, 
        IQueryTransformer transformer,
        IInputSanitizer sanitizer)
    {
        _next = next;
        _transformer = transformer;
        _sanitizer = sanitizer;
    }

    /// <summary>
    /// Invokes the middleware.
    /// </summary>
    /// <param name="context">The pipeline context.</param>
    /// <returns>The pipeline response.</returns>
    public async Task<RagResponse> InvokeAsync(RagPipelineContext context)
    {
        // 1. Sanitize original query to prevent prompt injection
        context.OriginalQuery = _sanitizer.Sanitize(context.OriginalQuery);

        // 2. Execute transformation
        context.TransformedQueries = await _transformer.TransformAsync(
            context.OriginalQuery, context.CancellationToken);

        // 3. Pass control to the next middleware
        return await _next(context);
    }
}
