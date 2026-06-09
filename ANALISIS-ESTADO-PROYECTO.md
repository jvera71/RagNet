# RagNet — Estado del proyecto y trabajo pendiente

> Documento actualizado tras aplicar las correcciones P0–P3.
> Fecha: 2026-06-09. **Sustituye a la versión anterior**, que describía el estado previo a los arreglos y ya no es válida.

---

## Veredicto

**WIP sano** (trabajo en curso, no un prototipo roto). La arquitectura es limpia, la cadena ingesta→consulta **compone y se resuelve por DI**, hay streaming real, la solución **compila a 0 warnings / 0 errores** y **53 tests pasan**. Lo que queda es lo típico de una librería joven: cerrar el lazo con verificación real y rematar detalles.

---

## Qué quedó funcionando (resumen)

- Composición del pipeline + inyección del `IServiceProvider` por *scope* (antes lanzaba en runtime).
- Registro DI real de retrievers/reranker/generador y de la `VectorStoreCollection` (vía `VectorStore.GetCollection`).
- `UseCollection` funcional (nombre de colección compartido por ingesta y retrieval).
- Streaming real (`ExecuteStreamingAsync`).
- `KeywordRetriever` con scoring BM25 (ya no devuelve vacío).
- Self-RAG completo (parseo + estrategias `Warn`/`Filter`/`Regenerate`).
- `SemanticCache` integrada como middleware, con TTL.
- Dimensión de vector **configurable** (`UseCollection(name, vectorDimensions:)`), sin romper el default 1536.
- Parsers nuevos: PowerPoint (.pptx), texto (.txt), CSV/TSV, HTML; y PDF con análisis de tamaño de fuente.
- Logging estructurado en vez de `catch {}` silenciosos; métricas e instrumentación; health checks.
- Proyecto de Benchmarks real (BenchmarkDotNet).

---

## Pendiente honesto (con severidad: 🔴 importante · 🟡 medio · 🟢 menor)

### A. Verificación (lo que más importa)
- 🔴 **Nada se ha ejecutado contra un stack real**: todo es "compila + tests con *fakes*". No ha corrido contra `IChatClient` / `IEmbeddingGenerator` / `VectorStore` reales.
- 🔴 **El camino del vector store no está testeado**: el test E2E usa un `FakeRetriever`, así que `VectorRetriever`, `KeywordRetriever`, el registro de la colección y `GetCollection(name, definition)` no los cubre ningún test. Se cierra con un test contra `InMemoryVectorStore` de MEVD.

### B. "Completado con asterisco"
- 🟡 `KeywordRetriever` no es BM25/FTS real: reordena léxicamente un *pool* traído por búsqueda vectorial (necesita embeddings; no ve coincidencias fuera del vecindario vectorial).
- 🟡 `CrossEncoderReranker` no es un cross-encoder: promptea a un `IChatClient` (solo paralelizado).
- 🟡 Self-RAG `Filter` no elimina afirmaciones no soportadas: añade un *disclaimer*.

### C. Correctitud / sorpresas latentes
- 🔴 **La sanitización de entrada solo se aplica si usas `UseQueryTransformation`**. Debería ser un paso propio siempre-activo.
- 🟡 Footgun de la dimensión por defecto: `DefaultRagVectorRecord`/`CacheRecord` siguen con `[VectorStoreVector(1536)]`; si usas un modelo no-1536 y olvidas `vectorDimensions`, peta en runtime.
- 🟡 `VectorRetriever` deserializa metadata a `JsonElement` (round-trip de tipos a medias; el `KeywordRetriever` también).
- 🟢 `RagPipelineContext.RankedDocuments` es código muerto (conviene borrarlo).
- 🟢 La caché semántica no opera en streaming (se salta a propósito).

### D. Cobertura de tests
- 🟡 Parsers Word/PPTX: solo "stream vacío lanza" + extensión; falta parseo de documento real (golden file).
- 🟡 Sin tests para: fusión RRF de `HybridRetriever`, estrategias Self-RAG, `SemanticCache` (hit/miss/TTL), truncado de `ContextWindowManager`.

### E. Robustez / rendimiento
- 🟢 Ingesta hace `Upsert` registro a registro (con reintentos); falta upsert por lotes para corpus grandes.
- 🟢 Métrica `TokensConsumed` sin emitir (extraer uso de tokens es específico del proveedor).

### F. Infra / housekeeping
- 🟢 TFM sin unificar (net8 libs / net10 tests; compila bien).
- 🟢 Samples no arrancan tal cual (`ConsoleRag` no registra el generador SK; ninguno registra proveedores reales) — son ilustrativos.
- 🟢 NuGet: solo metadatos; empaquetado no habilitado. README con URL de repo *placeholder*.

---

## Orden de ataque recomendado

1. **Test de integración con `InMemoryVectorStore`** (ingesta→retrieval→generación con fakes de LLM): convierte el "debería funcionar" en "funciona". Casi-🔴.
2. **Sacar la sanitización a un paso propio siempre-activo.**
3. BM25 real, cross-encoder real, round-trip de metadata, más tests de parsers: mejora incremental, sin urgencia.

Nada de esto es estructural: son remates.
