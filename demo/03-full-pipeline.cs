#:package UglyToad.PdfPig@0.1.15
#:package UglyToad.PdfPig.DocumentLayoutAnalysis.Onnx@0.1.0
#:package UglyToad.PdfPig.DataIngestion@0.1.0
#:package Microsoft.ML.OnnxRuntime@1.22.0
#:package Microsoft.Extensions.DataIngestion@10.5.0-preview.1.26181.4
#:package Microsoft.Extensions.AI@10.5.0-preview.1.26181.4
#:package Microsoft.Extensions.AI.OpenAI@10.5.0-preview.1.26181.4
#:package Microsoft.SemanticKernel.Connectors.InMemory@1.74.0-preview
#:package Microsoft.Extensions.VectorData.Abstractions@10.1.0
#:package Microsoft.ML.Tokenizers.Data.O200kBase@1.0.1
#:package Microsoft.Extensions.Logging.Console@10.0.0-preview.5.25277.114
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.20.0

using System.ClientModel;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.DataIngestion.Chunkers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.VectorData;
using Microsoft.ML.Tokenizers;
using Microsoft.SemanticKernel.Connectors.InMemory;
using UglyToad.PdfPig.DataIngestion;
using UglyToad.PdfPig.DataIngestion.Processors;
using UglyToad.PdfPig.DocumentLayoutAnalysis.Onnx;
using UglyToad.PdfPig.DocumentLayoutAnalysis.Onnx.Models;

// ═══════════════════════════════════════════════════════════════
//  03-pipeline: MEDI IngestionPipeline + PdfPig + ONNX
//  Composable data ingestion pipeline:
//    PdfPigReader (ONNX layout detection)
//    → SemanticSimilarityChunker
//    → VectorStoreWriter (InMemory)
//
//  Same ONNX extraction as 02-onnx but through the MEDI
//  IngestionPipeline. Every component is swappable via interfaces.
//
//  To add vision LLM enrichment for image-heavy or scanned pages,
//  uncomment the enricher sections below and switch to Hybrid mode.
// ═══════════════════════════════════════════════════════════════

var pdfPath = ResolvePdf(args);
var modelPath = ResolveModel(args);

// Same curated 9-page subset as 01-naive and 02-onnx
int[] selectedPages = [1, 7, 18, 24, 31, 101, 146, 202, 323];

Console.WriteLine("╔══════════════════════════════════════════════════════════╗");
Console.WriteLine("║  03-pipeline: MEDI IngestionPipeline + PdfPig + ONNX    ║");
Console.WriteLine("╚══════════════════════════════════════════════════════════╝");
Console.WriteLine($"  PDF:   {Path.GetFileName(pdfPath)} ({selectedPages.Length} curated pages)");
Console.WriteLine($"  Model: {Path.GetFileName(modelPath)}");
Console.WriteLine();

var endpoint = Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT");
if (string.IsNullOrEmpty(endpoint))
{
    Console.WriteLine("  ✗ AZURE_OPENAI_ENDPOINT not set. This demo requires Azure OpenAI.");
    Console.WriteLine("    Set: AZURE_OPENAI_ENDPOINT=https://<resource>.openai.azure.com/");
    return 1;
}

// ─── Component setup ───────────────────────────────────────────
Console.WriteLine("━━━ Pipeline Components ━━━");
Console.WriteLine();

var azureClient = new AzureOpenAIClient(new Uri(endpoint), new DefaultAzureCredential());
IEmbeddingGenerator<string, Embedding<float>> rawEmbeddingGenerator =
    azureClient.GetEmbeddingClient("embedding").AsIEmbeddingGenerator();

// Wrap with retry logic for rate limiting (S0 tier has low TPM)
IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator =
    new RetryEmbeddingGenerator(rawEmbeddingGenerator);

using ILoggerFactory loggerFactory = LoggerFactory.Create(b => b.AddSimpleConsole());

// Reader: PdfPig with ONNX layout detection (same extraction as 02-onnx)
using var onnxModel = new RtDetrLayoutModel(modelPath);
using var segmenter = new OnnxPageSegmenter(onnxModel);
var reader = new PdfPigReader(segmenter, PdfReadingMode.TextOnly);
Console.WriteLine("  ✓ Reader:     PdfPigReader (ONNX layout)");

// Chunker: Section-based chunking (respects page/section structure from reader)
var chunkerOptions = new IngestionChunkerOptions(TiktokenTokenizer.CreateForModel("gpt-4o"))
{
    MaxTokensPerChunk = 512,
    OverlapTokens = 0
};
IngestionChunker<string> chunker = new SectionChunker(chunkerOptions);
Console.WriteLine("  ✓ Chunker:    SectionChunker (512 max tokens)");

// Vector store: InMemory with auto-embedding
var vectorStore = new InMemoryVectorStore(new() { EmbeddingGenerator = embeddingGenerator });
using var writer = new VectorStoreWriter<string>(
    vectorStore,
    dimensionCount: 1536,
    new VectorStoreWriterOptions
    {
        CollectionName = "pipeline-chunks",
        DistanceFunction = DistanceFunction.CosineSimilarity
    });
Console.WriteLine("  ✓ Writer:     VectorStoreWriter → InMemory");
Console.WriteLine();

// ─── Pipeline composition ──────────────────────────────────────
Console.WriteLine("━━━ Pipeline Composition ━━━");
Console.WriteLine();
Console.WriteLine("  PdfPigReader (ONNX segmenter)");
Console.WriteLine("    → SectionChunker (token-based, section-aware)");
Console.WriteLine("    → VectorStoreWriter (InMemory)");
Console.WriteLine();

using var pipeline = new IngestionPipeline<string>(
    reader: reader,
    chunker: chunker,
    writer: writer,
    loggerFactory: loggerFactory);

// ─── Optional: Add vision enrichment for image-heavy / scanned pages ──
// Uncomment below and switch reader to PdfReadingMode.Hybrid.
// You can also swap the chunker to SemanticSimilarityChunker for
// embedding-based chunk boundaries (requires IEmbeddingGenerator).
//
// IChatClient chatClient = azureClient.GetChatClient("chat").AsIChatClient();
// var reader = new PdfPigReader(segmenter, PdfReadingMode.Hybrid);
// var chunker = new SemanticSimilarityChunker(embeddingGenerator, chunkerOptions);
// using var pipeline = new IngestionPipeline<string>(reader, chunker, writer, loggerFactory)
// {
//     DocumentProcessors =
//     {
//         new VisionOcrEnricher(chatClient),    // Vision LLM extracts text from page images
//         new VisionTableEnricher(chatClient)   // Vision LLM converts tables to markdown
//     },
//     ChunkProcessors =
//     {
//         new ContextualChunkEnricher(chatClient) // LLM generates per-chunk summaries
//     }
// };

// ─── Pipeline execution ────────────────────────────────────────
Console.WriteLine("━━━ Ingestion ━━━");
Console.WriteLine();

// Extract curated pages into a temp PDF using PdfPig's PdfMerger
var tempDir = Path.Combine(Path.GetTempPath(), "demo-pipeline-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(tempDir);
var tempPdf = Path.Combine(tempDir, Path.GetFileName(pdfPath));

var pageSelection = selectedPages.ToList();
var subsetBytes = UglyToad.PdfPig.Writer.PdfMerger.Merge(pdfPath, pdfPath, pageSelection, []);
File.WriteAllBytes(tempPdf, subsetBytes);
Console.WriteLine($"  Extracted {selectedPages.Length} curated pages ({subsetBytes.Length / 1024}KB)");

Console.WriteLine($"  Processing {Path.GetFileName(pdfPath)}...");
var sw = System.Diagnostics.Stopwatch.StartNew();

await foreach (var result in pipeline.ProcessAsync(new DirectoryInfo(tempDir), "*.pdf"))
{
    sw.Stop();
    if (result.Succeeded)
    {
        Console.WriteLine($"  ✓ Ingestion complete ({sw.Elapsed.TotalSeconds:F1}s)");
    }
    else
    {
        Console.WriteLine($"  ✗ Ingestion failed: {result.Exception?.Message}");
        return 1;
    }
}

// Clean up temp directory
try { Directory.Delete(tempDir, true); } catch { }

Console.WriteLine();

// ─── Section C: Retrieval ──────────────────────────────────────
Console.WriteLine("━━━ Search Results ━━━");
Console.WriteLine();

var collection = writer.VectorStoreCollection;

string[] queries =
[
    "What paper sizes does the printer support?",
    "What are the electrical specifications?",
    "What are the printer memory options?",
    "How do I remove the toner cartridge carousel?",
    "How is the 500-sheet paper feeder wired?"
];

foreach (var query in queries)
{
    Console.WriteLine($"  Query: \"{query}\"");

    int rank = 1;
    await foreach (var result in collection.SearchAsync(query, top: 3))
    {
        var text = result.Record.TryGetValue("content", out var content)
            ? content?.ToString() ?? ""
            : "";
        var textPreview = text.Replace("\n", " ");
        if (textPreview.Length > 100) textPreview = textPreview[..100] + "...";
        Console.WriteLine($"    #{rank} [{result.Score:F4}] \"{textPreview}\"");
        rank++;
    }
    Console.WriteLine();
}

return 0;

// ═══════════════════════════════════════════════════════════════
// Helpers
// ═══════════════════════════════════════════════════════════════

static string ResolvePdf(string[] args)
{
    for (int i = 0; i < args.Length - 1; i++)
        if (args[i] == "--pdf" && File.Exists(args[i + 1]))
            return Path.GetFullPath(args[i + 1]);

    if (args.Length > 0 && File.Exists(args[0]))
        return Path.GetFullPath(args[0]);

    string[] candidates =
    [
        Path.Combine("data", "test-pdfs", "hplaserjet4550-4500colorservicemanual.pdf"),
        Path.Combine("..", "data", "test-pdfs", "hplaserjet4550-4500colorservicemanual.pdf"),
    ];

    foreach (var c in candidates)
        if (File.Exists(c)) return Path.GetFullPath(c);

    Console.Error.WriteLine("PDF not found. Place at demo/data/test-pdfs/ or pass --pdf <path>.");
    Environment.Exit(1);
    return null!;
}

static string ResolveModel(string[] args)
{
    for (int i = 0; i < args.Length - 1; i++)
        if (args[i] == "--model" && File.Exists(args[i + 1]))
            return Path.GetFullPath(args[i + 1]);

    string[] candidates =
    [
        Path.Combine("data", "models", "docling-layout-heron", "model.onnx"),
        Path.Combine("..", "data", "models", "docling-layout-heron", "model.onnx"),
    ];

    foreach (var c in candidates)
        if (File.Exists(c)) return Path.GetFullPath(c);

    Console.Error.WriteLine("ONNX model not found. Place at demo/data/models/docling-layout-heron/model.onnx or pass --model <path>.");
    Environment.Exit(1);
    return null!;
}

// Retry wrapper for embedding generator to handle Azure OpenAI rate limits (429s)
class RetryEmbeddingGenerator(
    IEmbeddingGenerator<string, Embedding<float>> inner,
    int maxRetries = 8) : IEmbeddingGenerator<string, Embedding<float>>
{
    public TService? GetService<TService>(object? key = null) where TService : class =>
        inner.GetService<TService>(key);
    public object? GetService(Type serviceType, object? key = null) =>
        inner.GetService(serviceType, key);
    public void Dispose() { }

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await inner.GenerateAsync(values, options, cancellationToken);
            }
            catch (ClientResultException ex) when (ex.Status == 429 && attempt < maxRetries)
            {
                var delaySec = (int)Math.Min(120, Math.Pow(2, attempt) * 10);
                Console.Write($"\r  \u23f3 Rate limited, waiting {delaySec}s (attempt {attempt + 1}/{maxRetries})...");
                await Task.Delay(TimeSpan.FromSeconds(delaySec), cancellationToken);
            }
        }
    }
}
