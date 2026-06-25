using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.VectorData;

namespace PdfAIngest.Web.Services;

public class IngestedChunk : IngestionChunkVectorRecord
{
    public const int VectorDimensions = 1536; // 1536 is the default vector size for the text-embedding-3-small embedding model
    public const string VectorDistanceFunction = DistanceFunction.CosineSimilarity;
    public const string CollectionName = "data-pdfaingest-chunks";

    [JsonPropertyName("content")]
    public string? Text
    {
        get => (Content as TextContent)?.Text ?? Content?.ToString();
        set => Content = new TextContent(value ?? string.Empty);
    }

    [VectorStoreVector(VectorDimensions, DistanceFunction = VectorDistanceFunction, StorageName = "embedding")]
    [JsonPropertyName("embedding")]
    public override AIContent Embedding => Content ?? new TextContent(string.Empty);
}
