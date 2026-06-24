using Microsoft.Extensions.AI;

namespace PdfAIngest.Web.Services.Ocr;

/// <summary>
/// The capability contract that is missing from Microsoft.Extensions.AI today.
///
/// MEAI ships IChatClient, IEmbeddingGenerator, ISpeechToTextClient, ITextToSpeechClient,
/// IImageGenerator, IRealtimeClient, IHostedFileClient — but NO OCR / document-extraction
/// abstraction. This is that missing sibling: one contract, many engines (Mistral OCR, Azure
/// Document Intelligence, Content Understanding, a vision LLM), each a separate implementation.
///
/// Naming follows the IChatClient precedent: the implementation tracks the ENGINE/wire-protocol;
/// HOST + CREDENTIAL are a constructor concern (Foundry-keyless vs Mistral-direct-keyed split the
/// class the way OpenAIClient/AzureOpenAIClient do); the MODEL id is a parameter on the call.
/// Consumers (OcrDocumentReader, the vector store) depend only on this interface — that is what
/// "works with both Foundry and non-Foundry".
/// </summary>
public interface IOcrClient
{
    /// <summary>Run OCR / document parsing over a document stream and return structured markdown + pages.</summary>
    Task<OcrResult> GetTextAsync(
        Stream document,
        string mediaType,
        OcrOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Provider escape hatch — the IChatClient.GetService pattern. Lets middleware / callers reach a
    /// concrete provider service (e.g. the underlying SDK client) without breaking the abstraction.
    /// </summary>
    object? GetService(Type serviceType, object? serviceKey = null);
}

/// <summary>
/// Normalized OCR result. "Normalize the common, preserve the raw" — the exact pattern ChatResponse
/// uses. Portable fields every engine maps onto; everything provider-specific rides in
/// <see cref="RawRepresentation"/> and <see cref="AdditionalProperties"/> so nothing is lost.
/// </summary>
public sealed class OcrResult
{
    public OcrResult(IReadOnlyList<OcrPage> pages)
    {
        Pages = pages;
    }

    /// <summary>Per-page structured content (markdown, tables, bbox, confidence).</summary>
    public IReadOnlyList<OcrPage> Pages { get; }

    /// <summary>Full-document markdown (pages joined). Convenience over <see cref="Pages"/>.</summary>
    public string Markdown => string.Join("\n\n", Pages.Select(p => p.Markdown));

    /// <summary>Which engine produced this — flows to chunk metadata as "ocr_source".</summary>
    public string? OcrSource { get; init; }

    /// <summary>Model / deployment id that served the request.</summary>
    public string? ModelId { get; init; }

    public OcrUsage? Usage { get; init; }

    /// <summary>The provider-native object (Mistral pages[], DI AnalyzeResult, …). Nothing is lost.</summary>
    public object? RawRepresentation { get; init; }

    /// <summary>Provider-specific scalars that don't fit the normalized surface.</summary>
    public AdditionalPropertiesDictionary? AdditionalProperties { get; init; }
}

/// <summary>One page of structured output.</summary>
public sealed class OcrPage
{
    public OcrPage(int index, string markdown)
    {
        Index = index;
        Markdown = markdown;
    }

    /// <summary>0-based page index.</summary>
    public int Index { get; }

    /// <summary>Structured markdown for this page (headings, tables, reading order preserved).</summary>
    public string Markdown { get; }

    /// <summary>Extracted tables (already markdown). Empty when the engine returns none.</summary>
    public IReadOnlyList<OcrTable> Tables { get; init; } = [];

    /// <summary>Layout blocks with bounding boxes / confidence, when the engine provides them.</summary>
    public IReadOnlyList<OcrBlock> Blocks { get; init; } = [];

    /// <summary>Page-level confidence in [0,1], when available.</summary>
    public double? Confidence { get; init; }

    public AdditionalPropertiesDictionary? AdditionalProperties { get; init; }
}

public sealed class OcrTable
{
    public OcrTable(string markdown) => Markdown = markdown;
    public string Markdown { get; }
    public OcrBoundingBox? BoundingBox { get; init; }
}

/// <summary>A positioned layout block (paragraph, heading, figure, …).</summary>
public sealed class OcrBlock
{
    public OcrBlock(string text) => Text = text;
    public string Text { get; }
    public string? Kind { get; init; }
    public OcrBoundingBox? BoundingBox { get; init; }
    public double? Confidence { get; init; }
}

/// <summary>Normalized bounding box. Keys map to the PdfPigReader convention (BoundingBox.Left/...).</summary>
public readonly record struct OcrBoundingBox(double Left, double Top, double Right, double Bottom);

public sealed class OcrUsage
{
    public int? PagesProcessed { get; init; }
    public AdditionalPropertiesDictionary? AdditionalProperties { get; init; }
}

/// <summary>
/// Request knobs — the ChatOptions analog. Normalized common options plus an AdditionalProperties
/// bag for provider-specific settings (DI outputContentFormat, Mistral include_image_base64, …),
/// mirroring ChatOptions.AdditionalProperties / RawRepresentationFactory.
/// </summary>
public sealed class OcrOptions
{
    /// <summary>Model / deployment id to use for this call (the "GetChatClient(model)" string).</summary>
    public string? ModelId { get; set; }

    /// <summary>Ask the engine to include rendered images inline, when supported.</summary>
    public bool IncludeImages { get; set; }

    /// <summary>Provider-specific request settings.</summary>
    public AdditionalPropertiesDictionary? AdditionalProperties { get; set; }
}
