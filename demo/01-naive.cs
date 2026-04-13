#:package UglyToad.PdfPig@0.1.15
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

// ═══════════════════════════════════════════════════════════════
//  01-naive: Flat text extraction + fixed-size chunking + RAG
//  This is the baseline. No layout detection, no enrichment.
// ═══════════════════════════════════════════════════════════════

var pdfPath = ResolvePdf(args);
Console.WriteLine("╔═══════════════════════════════════════════════════════╗");
Console.WriteLine("║  01-naive: Flat Text Extraction + Fixed-Size Chunks  ║");
Console.WriteLine("╚═══════════════════════════════════════════════════════╝");
Console.WriteLine($"  PDF: {Path.GetFileName(pdfPath)}");
Console.WriteLine();

// ─── Section A: Extraction Preview ─────────────────────────────
Console.WriteLine("━━━ Extraction Preview ━━━");
Console.WriteLine();

using var pdf = PdfDocument.Open(pdfPath);
var allText = new List<(int Page, string Text)>();

for (int i = 1; i <= pdf.NumberOfPages; i++)
{
    var page = pdf.GetPage(i);
    var text = page.Text;
    allText.Add((i, text));

    // Show first 3 pages and last page as preview
    if (i <= 3 || i == pdf.NumberOfPages)
    {
        var preview = text.Length > 300 ? text[..300] + "..." : text;
        Console.WriteLine($"  Page {i} ({text.Length} chars):");
        Console.WriteLine($"  ┌─────────────────────────────────────────────────");
        foreach (var line in preview.Split('\n').Take(8))
            Console.WriteLine($"  │ {line.TrimEnd()}");
        Console.WriteLine($"  └─────────────────────────────────────────────────");
        Console.WriteLine();
    }
}

Console.WriteLine($"  Total: {pdf.NumberOfPages} pages, {allText.Sum(t => t.Text.Length):N0} chars");
Console.WriteLine();

// ─── Chunking: Fixed-size character chunks ─────────────────────
Console.WriteLine("━━━ Chunking (Fixed-Size, 500 chars) ━━━");
Console.WriteLine();

var tokenizer = TiktokenTokenizer.CreateForModel("gpt-4o");
const int chunkSize = 500;
var chunks = new List<string>();

foreach (var (page, text) in allText)
{
    if (string.IsNullOrWhiteSpace(text)) continue;

    // Simple fixed-size splitting
    for (int start = 0; start < text.Length; start += chunkSize)
    {
        var chunk = text.Substring(start, Math.Min(chunkSize, text.Length - start)).Trim();
        if (chunk.Length > 20) chunks.Add(chunk);
    }
}

Console.WriteLine($"  Chunks produced: {chunks.Count}");
Console.WriteLine($"  Avg chars/chunk: {(chunks.Count > 0 ? chunks.Average(c => c.Length) : 0):F0}");
Console.WriteLine($"  Avg tokens/chunk: {(chunks.Count > 0 ? chunks.Average(c => tokenizer.CountTokens(c)) : 0):F0}");
Console.WriteLine();

// Show a few sample chunks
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
var collection = vectorStore.GetCollection<Guid, IngestedChunk>("naive-chunks");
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
    "What first aid supplies are in the kit?",
    "How do I purify water in an emergency?",
    "What tools are included in the survival kit?",
    "How do I set up the emergency shelter tent?"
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
    if (args.Length > 0 && File.Exists(args[0]))
        return Path.GetFullPath(args[0]);

    // Default: the Emergency Survival Kit PDF from PdfAIngest
    string[] candidates =
    [
        Path.Combine("PdfAIngest.Web", "wwwroot", "Data", "Example_Emergency_Survival_Kit.pdf"),
        Path.Combine("..", "PdfAIngest.Web", "wwwroot", "Data", "Example_Emergency_Survival_Kit.pdf"),
    ];

    foreach (var c in candidates)
        if (File.Exists(c)) return Path.GetFullPath(c);

    Console.Error.WriteLine("PDF not found. Pass a PDF path as argument or run from the PdfAIngest root.");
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
