# PDF Ingestion Comparison Demo

Three standalone apps that demonstrate progressive PDF ingestion quality for RAG pipelines. Same PDF, same queries, different extraction approaches. Run them side-by-side and watch the retrieval scores improve.

## What's here

| App | Approach | Key difference |
|-----|----------|----------------|
| **01-naive.cs** | `page.Text` + fixed-size character chunks | Baseline. Flat text, no structure. |
| **02-onnx-layout.cs** | `OnnxPageSegmenter` (RT-DETR) + block-based chunks | ML layout detection identifies text blocks. Chunks follow document structure. |
| **03-full-pipeline.cs** | Full MEDI `IngestionPipeline` + PdfPig + ONNX + vision LLM enrichment | The whole stack: ONNX layout, vision OCR, table extraction, contextual chunk summaries, semantic chunking. |

## Prerequisites

- .NET 10 SDK (file-based app support)
- Azure OpenAI endpoint with `chat` and `embedding` model deployments
- ONNX model for apps 02 and 03: [Docling Layout Heron RT-DETR v2](https://huggingface.co/ds4sd/docling-layout-heron-rtdetr-v2) (`model.onnx`)

## Setup

1. Set your Azure OpenAI endpoint:

```
set AZURE_OPENAI_ENDPOINT=https://<your-resource>.openai.azure.com/
```

2. Place the ONNX model at `data/models/docling-layout-heron/model.onnx` (or pass `--model <path>`).

3. Run from the repo root (so the PDF is auto-resolved):

```
cd PdfAIngest
```

## Run

```bash
# Baseline: flat text extraction
dotnet run demo/01-naive.cs

# ONNX layout detection
dotnet run demo/02-onnx-layout.cs

# Full MEDI pipeline with vision LLM enrichment
dotnet run demo/03-full-pipeline.cs
```

Apps 01 and 02 run extraction + chunking without Azure OpenAI (retrieval section needs it). App 03 requires Azure OpenAI for the enrichers and runs ~90-120s.

## What to look for

### 01-naive: The problem

Look at the **Extraction Preview** output. Notice:
- Page 2 (Table of Contents): page numbers smash together (`245555566666677778888889999...`)
- No structure. Headers, footers, body text all merged into one stream.
- Fixed-size chunks split mid-sentence and include TOC dot-leaders as content.

This is what happens when you pass raw `page.Text` through a RAG pipeline.

### 02-onnx-layout: Structure from ML

Now look at the same pages with ONNX layout detection:
- Blocks are properly separated. The title is its own block, TOC entries are grouped, body text is clean.
- Chunk boundaries follow TextBlock boundaries instead of arbitrary character offsets.
- Retrieval scores improve because chunks contain semantically coherent content.

The ONNX model (RT-DETR) detects 17 element types: text, table, section_header, picture, formula, code, list_item, caption, footnote, and more.

### 03-full-pipeline: The composable stack

This one shows the full MEDI `IngestionPipeline` composition:

```
PdfPigReader (ONNX segmenter, Hybrid mode)
  → VisionOcrEnricher (vision LLM extracts text from page images)
  → VisionTableEnricher (vision LLM converts tables to markdown)
  → SemanticSimilarityChunker (embedding-based chunk boundaries)
  → ContextualChunkEnricher (LLM generates per-chunk summaries)
  → VectorStoreWriter (InMemory store)
```

Every component is independently swappable:
- Swap the segmenter (`OnnxPageSegmenter` or PdfPig built-ins)
- Swap the LLM provider (Azure OpenAI, Ollama, any `IChatClient`)
- Swap the vector store (InMemory, Qdrant, SQL Server, Cosmos)
- Add or remove enrichers as needed

## Packages used

| Package | Source | What it provides |
|---------|--------|------------------|
| `UglyToad.PdfPig` | local-packages | PDF parsing, text extraction, word bounding boxes |
| `UglyToad.PdfPig.DocumentLayoutAnalysis.Onnx` | local-packages | ONNX-powered `IPageSegmenter` with RT-DETR layout model |
| `UglyToad.PdfPig.DataIngestion` | local-packages | MEDI bridge: `PdfPigReader`, vision enrichers, contextual chunk enricher |
| `Microsoft.Extensions.DataIngestion` | nuget.org | `IngestionPipeline`, `SemanticSimilarityChunker`, `VectorStoreWriter` |
| `Microsoft.Extensions.AI` | nuget.org | `IChatClient`, `IEmbeddingGenerator` abstractions |
| `Microsoft.SemanticKernel.Connectors.InMemory` | nuget.org | In-memory vector store for the demo |
