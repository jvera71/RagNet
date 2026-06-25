using System.Collections.Generic;

namespace RagNet.Abstractions;

/// <summary>
/// Defines a contract for processing and transforming a streaming RAG response fragment by fragment.
/// Useful for security filtering, auditing, translation, or logging in real-time.
/// </summary>
public interface IStreamingPostProcessor
{
    /// <summary>
    /// Processes and transforms the stream of response fragments.
    /// </summary>
    /// <param name="stream">The original asynchronous stream of fragments.</param>
    /// <param name="properties">A dictionary of properties representing the pipeline execution context.</param>
    /// <returns>An asynchronous stream of processed response fragments.</returns>
    IAsyncEnumerable<StreamingRagResponse> ProcessAsync(
        IAsyncEnumerable<StreamingRagResponse> stream,
        IDictionary<string, object> properties);
}
