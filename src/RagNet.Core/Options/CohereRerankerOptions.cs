namespace RagNet.Core.Options;

/// <summary>
/// Configuration options for the CohereReranker.
/// </summary>
public class CohereRerankerOptions
{
    /// <summary>
    /// The API key for Cohere.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// The model to use for reranking. Defaults to "rerank-v3.0".
    /// </summary>
    public string Model { get; set; } = "rerank-v3.0";

    /// <summary>
    /// The base URL of the Cohere Rerank API. Defaults to "https://api.cohere.com/v2/rerank".
    /// </summary>
    public string BaseUrl { get; set; } = "https://api.cohere.com/v2/rerank";
}
