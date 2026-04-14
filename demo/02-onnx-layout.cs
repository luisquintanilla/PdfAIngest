#:package UglyToad.PdfPig@0.1.15
#:package UglyToad.PdfPig.DocumentLayoutAnalysis.Onnx@0.2.0
#:package Microsoft.ML.OnnxRuntime@1.22.0
#:package Microsoft.Extensions.AI@10.5.0-preview.1.26181.4
#:package Microsoft.Extensions.AI.OpenAI@10.5.0-preview.1.26181.4
#:package Microsoft.SemanticKernel.Connectors.InMemory@1.74.0-preview
#:package Microsoft.Extensions.VectorData.Abstractions@10.1.0
#:package Microsoft.ML.Tokenizers.Data.O200kBase@1.0.1
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.20.0

using System.ComponentModel.DataAnnotations;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using Microsoft.ML.Tokenizers;
using Microsoft.SemanticKernel.Connectors.InMemory;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.Onnx;
using UglyToad.PdfPig.DocumentLayoutAnalysis.Onnx.Models;

// ═══════════════════════════════════════════════════════════════
//  02-onnx-layout: ONNX Layout Detection + Block-Based Chunking
//  Uses ML-powered layout analysis to identify document regions,
//  producing structured TextBlocks instead of flat text.
// ═══════════════════════════════════════════════════════════════

var pdfPath = ResolvePdf(args);
var modelPath = ResolveModel(args);

// Same curated 9-page subset as 01-naive for apples-to-apples comparison
int[] selectedPages = [1, 7, 18, 24, 31, 101, 146, 202, 323];

Console.WriteLine("╔══════════════════════════════════════════════════════════╗");
Console.WriteLine("║  02-onnx: ONNX Layout Detection + Block-Based Chunks   ║");
Console.WriteLine("╚══════════════════════════════════════════════════════════╝");
Console.WriteLine($"  PDF:   {Path.GetFileName(pdfPath)} ({selectedPages.Length} curated pages)");
Console.WriteLine($"  Model: {Path.GetFileName(modelPath)}");
Console.WriteLine();

// ─── Section A: Extraction Preview ─────────────────────────────
Console.WriteLine("━━━ Extraction Preview (ONNX Layout Detection) ━━━");
Console.WriteLine();

using var model = new RtDetrLayoutModel(modelPath);
using var segmenter = new OnnxPageSegmenter(model, new OnnxSegmenterOptions { ConfidenceThreshold = 0.3f });

using var pdf = PdfDocument.Open(pdfPath);
var allBlocks = new List<(int Page, List<string> BlockTexts)>();

int[] previewPages = [1, 7, 24, 323];

foreach (int i in selectedPages)
{
    var page = pdf.GetPage(i);
    var words = page.GetWords().ToList();
    var blocks = segmenter.GetBlocks(words);

    var blockTexts = blocks
        .Select(b => b.Text.Trim())
        .Where(t => t.Length > 0)
        .ToList();

    allBlocks.Add((i, blockTexts));

    if (previewPages.Contains(i))
    {
        Console.WriteLine($"  Page {i} ({blockTexts.Count} blocks detected):");
        Console.WriteLine($"  ┌─────────────────────────────────────────────────");
        for (int b = 0; b < Math.Min(5, blockTexts.Count); b++)
        {
            var preview = blockTexts[b].Replace("\n", " ");
            if (preview.Length > 90) preview = preview[..90] + "...";
            Console.WriteLine($"  │ Block {b + 1}: \"{preview}\"");
        }
        if (blockTexts.Count > 5)
            Console.WriteLine($"  │ ... +{blockTexts.Count - 5} more blocks");
        Console.WriteLine($"  └─────────────────────────────────────────────────");
        Console.WriteLine();
    }
}

int totalBlocks = allBlocks.Sum(b => b.BlockTexts.Count);
int totalChars = allBlocks.Sum(b => b.BlockTexts.Sum(t => t.Length));
Console.WriteLine($"  Total: {selectedPages.Length} pages (of {pdf.NumberOfPages}), {totalBlocks} blocks, {totalChars:N0} chars");
Console.WriteLine();

// ─── Chunking: Block-based (each TextBlock = chunk) ────────────
Console.WriteLine("━━━ Chunking (Block-Based, TextBlock boundaries) ━━━");
Console.WriteLine();

var tokenizer = TiktokenTokenizer.CreateForModel("gpt-4o");
var chunks = new List<string>();
const int maxChunkChars = 1000;

foreach (var (page, blockTexts) in allBlocks)
{
    foreach (var block in blockTexts)
    {
        if (block.Length <= maxChunkChars)
        {
            if (block.Length > 20) chunks.Add(block);
        }
        else
        {
            // Split oversized blocks at sentence boundaries
            var remaining = block;
            while (remaining.Length > 0)
            {
                if (remaining.Length <= maxChunkChars)
                {
                    if (remaining.Length > 20) chunks.Add(remaining);
                    break;
                }

                int splitAt = remaining.LastIndexOf(". ", maxChunkChars);
                if (splitAt < maxChunkChars / 2) splitAt = maxChunkChars;
                else splitAt += 2; // include ". "

                var chunk = remaining[..splitAt].Trim();
                if (chunk.Length > 20) chunks.Add(chunk);
                remaining = remaining[splitAt..].Trim();
            }
        }
    }
}

Console.WriteLine($"  Chunks produced: {chunks.Count}");
Console.WriteLine($"  Avg chars/chunk: {(chunks.Count > 0 ? chunks.Average(c => c.Length) : 0):F0}");
Console.WriteLine($"  Avg tokens/chunk: {(chunks.Count > 0 ? chunks.Average(c => tokenizer.CountTokens(c)) : 0):F0}");
Console.WriteLine();

for (int i = 0; i < Math.Min(3, chunks.Count); i++)
{
    var preview = chunks[i].Length > 120 ? chunks[i][..120] + "..." : chunks[i];
    var tokens = tokenizer.CountTokens(chunks[i]);
    Console.WriteLine($"  Chunk {i + 1}: {tokens} tokens");
    Console.WriteLine($"    \"{preview.Replace("\n", " ")}\"");
    Console.WriteLine();
}

// ─── Embedding + Vector Store ──────────────────────────────────
Console.WriteLine("━━━ Embedding + Retrieval ━━━");
Console.WriteLine();

var endpoint = Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT");
if (string.IsNullOrEmpty(endpoint))
{
    Console.WriteLine("  ✗ AZURE_OPENAI_ENDPOINT not set. Skipping retrieval.");
    Console.WriteLine("    Set: AZURE_OPENAI_ENDPOINT=https://<resource>.openai.azure.com/");
    return 0;
}

var azureClient = new AzureOpenAIClient(new Uri(endpoint), new DefaultAzureCredential());
var embeddingGenerator = azureClient.GetEmbeddingClient("embedding").AsIEmbeddingGenerator();

var vectorStore = new InMemoryVectorStore();
var collection = vectorStore.GetCollection<Guid, IngestedChunk>("onnx-chunks");
await collection.EnsureCollectionExistsAsync();

Console.WriteLine($"  Embedding {chunks.Count} chunks...");

for (int i = 0; i < chunks.Count; i++)
{
    var embedding = await embeddingGenerator.GenerateAsync([chunks[i]]);
    var record = new IngestedChunk
    {
        Key = Guid.NewGuid(),
        DocumentId = Path.GetFileName(pdfPath),
        Text = chunks[i],
        Embedding = embedding[0].Vector
    };
    await collection.UpsertAsync(record);
}

Console.WriteLine($"  ✓ {chunks.Count} chunks embedded and stored");
Console.WriteLine();

// ─── Section C: Retrieval ──────────────────────────────────────
Console.WriteLine("━━━ Search Results ━━━");
Console.WriteLine();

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

    var queryEmbedding = await embeddingGenerator.GenerateAsync([query]);
    var results = collection.SearchAsync(queryEmbedding[0].Vector, top: 3);

    int rank = 1;
    await foreach (var result in results)
    {
        var textPreview = result.Record.Text.Replace("\n", " ");
        if (textPreview.Length > 100) textPreview = textPreview[..100] + "...";
        Console.WriteLine($"    #{rank} [{result.Score:F4}] \"{textPreview}\"");
        rank++;
    }
    Console.WriteLine();
}

return 0;

// ═══════════════════════════════════════════════════════════════
// Types and helpers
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

sealed class IngestedChunk
{
    [VectorStoreKey]
    public required Guid Key { get; set; }

    [VectorStoreData]
    public required string DocumentId { get; set; }

    [VectorStoreData]
    public required string Text { get; set; }

    [VectorStoreVector(1536, DistanceFunction = DistanceFunction.CosineSimilarity)]
    public ReadOnlyMemory<float>? Embedding { get; set; }
}
