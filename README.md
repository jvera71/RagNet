# RagNet

Advanced, modular **Retrieval-Augmented Generation (RAG)** library for .NET, built on top of
[`Microsoft.Extensions.AI`](https://learn.microsoft.com/dotnet/ai/), `Microsoft.Extensions.VectorData`
and `Microsoft.SemanticKernel`.

RagNet gives you composable building blocks for the whole RAG lifecycle:

- **Ingestion**: document parsers (PDF with font analysis, Markdown, Word, Excel, PowerPoint, plain text, CSV/TSV, HTML), structure-aware/semantic chunkers,
  LLM metadata enrichment, batched embeddings and vector storage.
- **Retrieval**: vector search, BM25-style keyword search and hybrid retrieval (RRF fusion).
- **Query transformation**: query rewriting, HyDE, step-back, translation and composition.
- **Reranking**: LLM reranker and cross-encoder-style reranker.
- **Generation**: Semantic Kernel generator with citations, context-window management and
  Self-RAG (anti-hallucination) validation.
- **Cross-cutting**: semantic cache, OpenTelemetry traces/metrics and health checks.

> Status: early/`0.1.0`. See [`ANALISIS-ESTADO-PROYECTO.md`](ANALISIS-ESTADO-PROYECTO.md) for the
> current state, known limitations and roadmap.

## Installation

The library targets **.NET 8.0**. Reference the projects directly (no NuGet packages are published yet):

- `RagNet` — the facade with the fluent builder and DI extensions.
- `RagNet.SemanticKernel` — the Semantic Kernel generator.
- `RagNet.Parsers.*` — optional document parsers.

You also need to register your own **`IChatClient`**, **`IEmbeddingGenerator<string, Embedding<float>>`**
and a **`VectorStore`** (any `Microsoft.Extensions.VectorData` provider, e.g. InMemory, Qdrant,
Azure AI Search, Postgres…). RagNet does not pick a provider for you.

## Quickstart

```csharp
using Microsoft.Extensions.DependencyInjection;
using RagNet;
using RagNet.Core.Ingestion.Chunkers;
using RagNet.Core.Retrieval.Rerankers;
using RagNet.Parsers.Pdf;
using RagNet.SemanticKernel;

var services = new ServiceCollection();

// 1. Register your providers (examples — use your actual integration packages):
//    services.AddChatClient(...);                 // IChatClient
//    services.AddEmbeddingGenerator(...);         // IEmbeddingGenerator<string, Embedding<float>>
//    services.AddSingleton<VectorStore>(...);     // Microsoft.Extensions.VectorData
//    services.AddSingleton<Kernel>(...);          // Semantic Kernel

// 2. Register the Semantic Kernel generator used by the pipeline.
services.AddSemanticKernelRagGenerator(o => o.EnableSelfRagValidation = true);

// 3. Configure ingestion + a query pipeline.
services.AddAdvancedRag(rag =>
{
    // Vector dimension is configurable (defaults to 1536). Pass it when your embedding
    // model uses a different size, e.g. 768 (nomic), 1024 (BGE), 3072 (text-embedding-3-large).
    rag.UseCollection("my-docs", vectorDimensions: 1024);

    rag.AddIngestion(ingestion =>
    {
        ingestion.AddParser<PdfDocumentParser>();
        ingestion.UseSemanticChunker<NLPBoundaryChunker>();
        ingestion.UseLLMMetadataEnrichment(extractEntities: true, extractKeywords: true, generateSummary: true);
        ingestion.UseCollection("my-docs");
    });

    rag.AddPipeline("default", pipeline =>
    {
        pipeline
            .UseHybridRetrieval(alpha: 0.6, expandedTopK: 20) // vector + keyword (RRF)
            .UseReranking<LLMReranker>(topK: 5)
            .UseSemanticCache(similarityThreshold: 0.95, maxAge: TimeSpan.FromHours(1))
            .UseSemanticKernelGenerator();
    });
});

var provider = services.BuildServiceProvider();

// Ingest
var ingestionPipeline = provider.GetRequiredService<IIngestionPipeline>();
await using (var stream = File.OpenRead("manual.pdf"))
{
    await ingestionPipeline.IngestAsync(stream, "manual.pdf");
}

// Query
var pipeline = provider.GetRequiredService<IRagPipeline>();
var response = await pipeline.ExecuteAsync("How do I configure X?");
Console.WriteLine(response.Answer);

// Streaming
await foreach (var fragment in pipeline.ExecuteStreamingAsync("How do I configure X?"))
{
    Console.Write(fragment.ContentFragment);
}
```

## Observability

```csharp
// Tracing
tracerProviderBuilder.AddRagNetInstrumentation();

// Health checks
services.AddHealthChecks().AddRagNetHealthChecks();
```

Metrics are emitted via a `Meter` named `RagNet` (queries, documents, chunks, LLM calls, latencies, scores).

## Samples

See the [`samples/`](samples) folder for runnable console apps: ingestion, retrieval, hybrid retrieval,
query transformation, semantic chunking comparison and an end-to-end RAG demo.

## License

[MIT](LICENSE).
