# PDF Ingestion Comparison Demo

Three standalone apps that demonstrate progressive PDF ingestion approaches for RAG pipelines. Same PDF, same queries, different extraction strategies. Run them side-by-side and compare what each approach adds.

## The demo PDF

We use the HP Color LaserJet 4550/4500 service manual (382 pages, 57MB). Instead of processing the whole thing, each app uses a curated 9-page subset. Pages are grouped by which approach they showcase best:

**ONNX improvement over naive** (structured text pages):

| Page | Content | Why it's here |
|------|---------|---------------|
| 1 | Cover (52 chars, 2 images) | Garbled text extraction in naive becomes a clean title with layout detection |
| 7 | Table of Contents (5,670 chars) | Massive dot-leader noise (`. . . . .`) gets isolated into blocks with ONNX |
| 18 | Spec table (memory, DIMM, CPU) | Multi-section specs become properly separated headers and body |
| 24 | Electrical specifications (Table 1-3) | Table rows get clean block-level structure |
| 31 | Supported media sizes (Table 1-8) | Table rows grouped into coherent chunks |

**Pipeline adds capabilities beyond text extraction** (image-heavy pages):

| Page | Content | Why it's here |
|------|---------|---------------|
| 101 | DIMM installation (509 chars, 50 embedded images) | Text alone misses the 50 step-by-step installation images |
| 146 | Top cover removal (969 chars, 1 exploded-view diagram) | Assembly diagram carries procedure details that text captions can't convey |
| 202 | Cartridge carousel removal (1,583 chars, 1 labeled diagram) | Procedure text + exploded-view diagram with labeled callouts |
| 323 | 500-sheet feeder wiring diagram (83 chars, 1 full-page diagram) | Almost entirely visual. Text extraction returns only a figure caption. |

## What's here

| App | Approach | Key difference |
|-----|----------|----------------|
| **01-naive.cs** | `page.Text` + fixed-size character chunks | Baseline. Flat text, no structure. |
| **02-onnx-layout.cs** | `OnnxPageSegmenter` (RT-DETR) + block-based chunks | ML layout detection identifies text blocks. Chunks follow document structure. |
| **03-full-pipeline.cs** | MEDI `IngestionPipeline` + PdfPig + ONNX | Same ONNX extraction through the composable MEDI pipeline. Element type metadata flows from ONNX detection through to chunks. MetadataAwareSectionChunker preserves element metadata. ContextualChunkEnricher generates type-aware per-chunk summaries. The web app's deeper OCR lane is `OcrDocumentReader(IOcrClient)` over Foundry Mistral OCR. |

## Prerequisites

- .NET 10 SDK (file-based app support)
- Azure OpenAI endpoint with `chat` and `embedding` model deployments
- ONNX model for apps 02 and 03: [Docling Layout Heron RT-DETR v2](https://huggingface.co/ds4sd/docling-layout-heron-rtdetr-v2) (`model.onnx`)
- HP LaserJet service manual PDF (place at `data/test-pdfs/` or pass as argument)

## Setup

1. Set your Azure OpenAI endpoint:

```
set AZURE_OPENAI_ENDPOINT=https://<your-resource>.openai.azure.com/
```

2. Place the ONNX model at `data/models/docling-layout-heron/model.onnx` (or pass `--model <path>`).

3. Run from the demo directory:

```
cd PdfAIngest/demo
```

## Run

```bash
# Baseline: flat text extraction
dotnet run 01-naive.cs

# ONNX layout detection
dotnet run 02-onnx-layout.cs

# Full MEDI pipeline with contextual enrichment
dotnet run 03-full-pipeline.cs
```

Apps 01 and 02 run extraction + chunking without Azure OpenAI (retrieval section needs it). App 03 needs Azure OpenAI for embedding and chat (ContextualChunkEnricher uses chat for per-chunk summaries). Runs ~65s.

## Results comparison

All three apps process the same 9 curated pages from the HP LaserJet 4550 service manual and run the same 5 retrieval queries. Here's what changes across approaches.

### Extraction and chunking

| Metric | 01-naive | 02-onnx | 03-pipeline |
|--------|----------|---------|-------------|
| Chunks produced | 30 | 25 | Section-aware (varies by doc structure) |
| Avg chars/chunk | 430 | 529 | Similar to ONNX (section-level grouping) |
| Avg tokens/chunk | 152 | 189 | ~200+ |
| Chunking strategy | Fixed 500-char windows | TextBlock boundaries | MetadataAwareSectionChunker (respects page/section structure, propagates element_type) |
| Page 1 cover text | `hpcolor LaserJet4550/4500 seriesservicemanualachieve` | `hp color LaserJet 4550/4500 series service manual` | Same as ONNX (same PdfPigReader + ONNX segmenter) |
| Page 7 TOC (5,670 chars) | Dumped into ~11 chunks of dot-leader noise | Separated into content blocks | Same separation (section-aware boundaries) |
| Table pages (24, 31) | Flat text, structure lost | Block-level preservation | Same block-level extraction |
| Image pages (101, 146, 202, 323) | Text extraction only | Text extraction only | Text extraction + contextual summaries (vision enrichers available as add-ons) |

**What this shows:** ONNX layout detection produces fewer, more coherent chunks in both 02-onnx and 03-pipeline. The pipeline uses the same PdfPigReader with ONNX segmenter, but routes it through the MEDI `IngestionPipeline` composable architecture. Element type metadata (table, picture, section_header, etc.) flows from ONNX detection through to chunk metadata via a delegate pattern and MetadataAwareSectionChunker. The ContextualChunkEnricher generates type-aware summaries: table chunks get table-specific prompts, image chunks get caption prompts. Vision LLM enrichers can be optionally added for image-heavy or scanned documents.

### Retrieval scores (cosine similarity, top-1 result)

| Query | 01-naive | 02-onnx | 03-pipeline |
|-------|----------|---------|-------------|
| "What paper sizes does the printer support?" | 0.618 | 0.623 | **0.642** |
| "What are the electrical specifications?" | 0.513 | **0.549** | 0.513 |
| "What are the printer memory options?" | **0.661** | 0.621 | 0.609 |
| "How do I remove the toner cartridge carousel?" | 0.683 | **0.740** | 0.714 |
| "How is the 500-sheet paper feeder wired?" | 0.665 | **0.762** | 0.728 |

### Reading the scores honestly

**All three approaches are competitive.** The pipeline matches or comes close to ONNX on every query, and wins on paper sizes (0.642 vs 0.623). This is expected: the pipeline uses the same PdfPigReader + ONNX segmenter, so the raw extraction is identical. Score differences come from chunking strategy (SectionChunker vs block-based).

**ONNX layout detection is the biggest single improvement.** The carousel removal query jumps from 0.68 (naive) to 0.74 (ONNX) / 0.71 (pipeline) because block-level chunking keeps the full procedure together. Both 02-onnx and 03-pipeline share this benefit.

**Content quality matters more than score deltas.** The pipeline's carousel #1 result is `"To remove the cartridge carousel assembly 1 Remove the intermediate transfer belt and imaging drum..."` (the actual procedure). The pipeline's paper sizes #1 is `"media weights and sizes the media types and sizes supported by the printer..."` (the actual table content).

**The wiring diagram tells the text-extraction story.** All three approaches return the figure caption (`"Figure 7-41 500-sheet feeder wiring diagram"`) because the actual content is a full-page image. This is where optional vision enrichers would add value: switch the reader to Hybrid mode, add VisionOcrEnricher, and the pipeline can describe the diagram content via a vision LLM.

### What each approach actually adds

| Capability | 01-naive | 02-onnx | 03-pipeline |
|------------|----------|---------|-------------|
| Text extraction | page.Text (flat) | Layout-aware blocks | Layout-aware blocks |
| Reading order | None (PDF draw order) | ML-inferred structure | ML-inferred structure |
| Chunk boundaries | Fixed character window | TextBlock boundaries | Section-aware (MetadataAwareSectionChunker) |
| Element type metadata | None | None | Active: element_type flows from ONNX to chunks |
| Image content | Invisible | Invisible | Optional: route PDFs through `OcrDocumentReader(IOcrClient)` in the web app |
| Table content | Flat text, structure lost | Block-level preservation | Block-level + type-aware summaries + optional markdown extraction |
| Chunk enrichment | None | None | Active: type-aware contextual summaries (metadata) |
| Processing time | ~10s | ~15s | ~65s |
| Azure OpenAI needed | Embedding only | Embedding only | Embedding + Chat (for enricher) |
| Composable | No (hardcoded) | Partial (swappable segmenter) | Fully (every component swappable via interfaces) |

## What to look for

### 01-naive: The problem

Look at the **Extraction Preview** output. Notice:
- Page 1: cover text is garbled (`"hpcolor LaserJet4550/4500 seriesservicemanualachieve"`)
- Page 7: TOC dumps 5,670 chars of dot-leader noise into your chunks
- Page 323: the wiring diagram returns only a figure caption (83 chars), the actual diagram content is lost
- Fixed-size chunks split mid-sentence with no regard for document structure

This is what happens when you pass raw `page.Text` through a RAG pipeline.

### 02-onnx-layout: Structure from ML

Now look at the same pages with ONNX layout detection:
- Page 1: title extracted cleanly (`"hp color LaserJet 4550/4500 series service manual"`)
- Blocks are properly separated. Headers, body text, figure captions each in their own block.
- 25 chunks vs 30 naive. Larger, semantically coherent chunks (avg 529 chars vs 430).
- The carousel removal query jumps from 0.68 to 0.74 because the full procedure stays in one chunk.

The ONNX model (RT-DETR) detects 17 element types: text, table, section_header, picture, formula, code, list_item, caption, footnote, and more.

### 03-pipeline: The composable stack

This one shows the MEDI `IngestionPipeline` composition:

```
PdfPigReader (ONNX segmenter + element type resolver)
  -> MetadataAwareSectionChunker (propagates element_type metadata)
  -> ContextualChunkEnricher (type-aware LLM summaries -> metadata)
  -> VectorStoreWriter (InMemory store)
```

Same ONNX extraction as 02-onnx, but routed through the composable MEDI pipeline with element type metadata flowing end-to-end. The **Record Preview** section shows: each chunk carries its `element_type` (table, picture, text, etc.) from the ONNX model, and the enricher generates type-aware summaries. Table chunks get table-specific prompts that describe metrics and column data. In this InMemory demo, only the content vector is searched (scores match ONNX). With hybrid search (Azure AI Search, Elasticsearch), those summaries participate in keyword matching alongside vector similarity.

Every component is independently swappable:
- Swap the reader (`PdfPigReader` or any `IIngestionReader`)
- Swap the chunker (`MetadataAwareSectionChunker`, `SectionChunker`, `SemanticSimilarityChunker`, `HeaderChunker`)
- Swap the segmenter (`OnnxPageSegmenter` or PdfPig built-ins)
- Swap the LLM provider (Azure OpenAI, Ollama, any `IChatClient`)
- Swap the vector store (InMemory, Qdrant, SQL Server, Cosmos)
- Add or remove enrichers as needed (document-AI OCR, table extraction, contextual summaries)

The code includes commented-out vision enricher configuration showing how to add VisionOcrEnricher and VisionTableEnricher for image-heavy or scanned documents by switching to Hybrid mode.

## Packages used

| Package | Source | What it provides |
|---------|--------|------------------|
| `UglyToad.PdfPig` | local-packages | PDF parsing, text extraction, word bounding boxes |
| `UglyToad.PdfPig.DocumentLayoutAnalysis.Onnx` | local-packages | ONNX-powered `IPageSegmenter` with RT-DETR layout model, `AnnotatedTextBlock` with element type labels |
| `UglyToad.PdfPig.DataIngestion` | local-packages | MEDI bridge: `PdfPigReader` with element type resolver, `MetadataAwareSectionChunker`, vision enrichers, type-aware contextual chunk enricher |
| `Microsoft.Extensions.DataIngestion` | local-feed (`10.8.0-dev`) | `IngestionPipeline`, `SectionChunker`, `SemanticSimilarityChunker`, `VectorStoreWriter` |
| `Microsoft.Extensions.AI` | local-feed / nuget.org | `IChatClient`, `IEmbeddingGenerator`, and the OCR-aligned abstractions |
| `Microsoft.SemanticKernel.Connectors.InMemory` | nuget.org | In-memory vector store for the demo |
