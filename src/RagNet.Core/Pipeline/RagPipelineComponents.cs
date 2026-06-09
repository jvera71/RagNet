using RagNet.Abstractions;

namespace RagNet.Core.Pipeline;

/// <summary>
/// Compiled representation of a RAG pipeline.
/// Splits the pipeline into the full execution path (transform → retrieve → rerank → generate)
/// and a "prepare" path (everything up to, but excluding, generation) which is reused for streaming.
/// </summary>
public sealed class RagPipelineComponents
{
    /// <summary>
    /// Full pipeline: runs every step including generation and returns the complete response.
    /// </summary>
    public required RagPipelineDelegate Execute { get; init; }

    /// <summary>
    /// Preparation pipeline: runs transformation, retrieval and reranking,
    /// leaving the candidate documents in <see cref="RagPipelineContext.RetrievedDocuments"/>.
    /// Generation is intentionally excluded so the caller can stream it.
    /// </summary>
    public required RagPipelineDelegate Prepare { get; init; }

    /// <summary>
    /// Resolver for the configured generator, or <c>null</c> if no generator was configured.
    /// Used by the streaming path to obtain the generator from the execution scope.
    /// </summary>
    public Func<IServiceProvider, IRagGenerator>? GeneratorResolver { get; init; }
}
