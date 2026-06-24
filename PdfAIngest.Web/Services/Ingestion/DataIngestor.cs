using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.DataIngestion.Chunkers;
using Microsoft.Extensions.VectorData;
using Microsoft.ML.Tokenizers;
using PdfAIngest.Web.Services.Ocr;
using UglyToad.PdfPig.DataIngestion.Processors;

namespace PdfAIngest.Web.Services.Ingestion;

public class DataIngestor(
    ILogger<DataIngestor> logger,
    ILoggerFactory loggerFactory,
    IConfiguration configuration,
    VectorStore vectorStore,
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    IChatClient chatClient)
{
    public async Task IngestDataAsync(DirectoryInfo directory, string searchPattern)
    {
        using var writer = new VectorStoreWriter<string>(vectorStore, dimensionCount: IngestedChunk.VectorDimensions, new()
        {
            CollectionName = IngestedChunk.CollectionName,
            DistanceFunction = IngestedChunk.VectorDistanceFunction,
            IncrementalIngestion = false,
        });

        // The document-AI lane, keyless. The engine (FoundryMistralOcrClient) is a swappable building
        // block behind IOcrClient — wrapped in RetryingOcrClient for the transient Foundry 503 — and
        // composed into the provider-agnostic OcrDocumentReader. No VisionOnly flag, no per-engine
        // reader. Swap in AzureDocumentIntelligenceClient / a VisionLlmOcrClient and nothing else moves.
        //
        // The endpoint comes from configuration (user secrets in Development) — never hardcoded or
        // committed. Set it with:
        //   dotnet user-secrets set "FoundryOcr:Endpoint" "https://<your-foundry-account>.services.ai.azure.com"
        string foundryEndpoint = configuration["FoundryOcr:Endpoint"]
            ?? throw new InvalidOperationException(
                "Missing config 'FoundryOcr:Endpoint'. Set it via user secrets: " +
                "dotnet user-secrets set \"FoundryOcr:Endpoint\" \"https://<your-foundry-account>.services.ai.azure.com\"");
        string ocrModel = configuration["FoundryOcr:Model"] ?? "mistral-ocr-4-0";
        IOcrClient ocrClient = new RetryingOcrClient(
            new FoundryMistralOcrClient(new Uri(foundryEndpoint), new DefaultAzureCredential(), ocrModel));
        var pdfReader = new OcrDocumentReader(ocrClient);

        using var pipeline = new IngestionPipeline<string>(
            reader: new DocumentReader(directory, pdfReader),
            chunker: new SemanticSimilarityChunker(embeddingGenerator, new(TiktokenTokenizer.CreateForModel("gpt-4o"))),
            writer: writer,
            loggerFactory: loggerFactory)
        {
            // VisionOcrEnricher / VisionTableEnricher are retired: Mistral OCR returns structured
            // markdown + native tables directly, so chat-VLM transcription is no longer needed.
            // (A vision LLM's remaining honest role — figure/chart *understanding* — would live as a
            // separate IChatClient enricher, distinct from OCR transcription.)
            ChunkProcessors =
            {
                new ContextualChunkEnricher(chatClient)
            }
        };

        await foreach (var result in pipeline.ProcessAsync(directory, searchPattern))
        {
            logger.LogInformation("Completed processing '{id}'. Succeeded: '{succeeded}'.", result.DocumentId, result.Succeeded);
        }
    }
}
