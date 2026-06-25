using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.DataIngestion.Chunkers;
using Microsoft.Extensions.VectorData;
using Microsoft.ML.Tokenizers;
using PdfAIngest.Web.Services.Ocr;

namespace PdfAIngest.Web.Services.Ingestion;

public class DataIngestor(
    ILogger<DataIngestor> logger,
    ILoggerFactory loggerFactory,
    IConfiguration configuration,
    VectorStore vectorStore,
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator)
{
    public async Task IngestDataAsync(DirectoryInfo directory, string searchPattern)
    {
        var collection = vectorStore.GetIngestionRecordCollection<IngestedChunk>(
            IngestedChunk.CollectionName,
            IngestedChunk.VectorDimensions,
            IngestedChunk.VectorDistanceFunction);

        using var writer = new VectorStoreWriter<IngestedChunk>(collection, new()
        {
            IncrementalIngestion = false,
        });

        // The document-AI lane, keyless. The engine (FoundryMistralOcrClient) is a swappable building
        // block behind IOcrClient, composed with retry + logging middleware through the IChatClient-style
        // builder, then injected into the provider-agnostic OcrDocumentReader. Swap the client and nothing else moves.
        //
        // The endpoint comes from configuration (user secrets in Development) — never hardcoded or
        // committed. Set it with:
        //   dotnet user-secrets set "FoundryOcr:Endpoint" "https://<your-foundry-account>.services.ai.azure.com"
        string foundryEndpoint = configuration["FoundryOcr:Endpoint"]
            ?? throw new InvalidOperationException(
                "Missing config 'FoundryOcr:Endpoint'. Set it via user secrets: " +
                "dotnet user-secrets set \"FoundryOcr:Endpoint\" \"https://<your-foundry-account>.services.ai.azure.com\"");
        string ocrModel = configuration["FoundryOcr:Model"] ?? "mistral-ocr-4-0";
        IOcrClient ocrClient = new FoundryMistralOcrClient(new Uri(foundryEndpoint), new DefaultAzureCredential(), ocrModel)
            .AsBuilder()
            .UseRetry()
            .UseLogging(loggerFactory)
            .Build();
        var pdfReader = new OcrDocumentReader(ocrClient);

        using var pipeline = new IngestionPipeline(
            reader: new DocumentReader(directory, pdfReader),
            chunker: new SemanticSimilarityChunker(new TextContentEmbeddingGenerator(embeddingGenerator), new(TiktokenTokenizer.CreateForModel("gpt-4o"))),
            writer: writer,
            loggerFactory: loggerFactory);

        await foreach (var result in pipeline.ProcessAsync(directory, searchPattern))
        {
            logger.LogInformation("Completed processing '{id}'. Succeeded: '{succeeded}'.", result.DocumentId, result.Succeeded);
        }
    }

    private sealed class TextContentEmbeddingGenerator(
        IEmbeddingGenerator<string, Embedding<float>> inner) : IEmbeddingGenerator<TextContent, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<TextContent> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
            => inner.GenerateAsync(values.Select(value => value.Text ?? string.Empty), options, cancellationToken);

        public object? GetService(Type serviceType, object? serviceKey = null)
            => serviceType.IsInstanceOfType(this) ? this : inner.GetService(serviceType, serviceKey);

        public void Dispose()
        {
        }
    }
}
