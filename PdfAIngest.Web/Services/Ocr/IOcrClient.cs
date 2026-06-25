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
///
/// IMPORTANT — this contract is INDEPENDENT of IChatClient. Most OCR / document-AI engines are NOT
/// chat models: they emit structured output (tables, bounding boxes, confidence, polygons, reading
/// order) that does not fit ChatResponse. Of the implementations in this work, only ONE
/// (VisionLlmOcrClient) wraps an IChatClient — the lowest-fidelity, transcription-only path. The
/// engine clients (FoundryMistralOcrClient keyless-Entra REST, MistralOcrClient keyed REST,
/// AzureDocumentIntelligenceClient SDK) take NO IChatClient. Modeling OCR as "just call IChatClient
/// with an image" would make Azure DI / Mistral OCR / a local model unrepresentable without losing
/// their structure — which is exactly why this separate seam exists.
///
/// LOCAL / OFFLINE is a first-class (not-yet-implemented) lane of this family: an OnnxOcrClient running
/// fully offline via ONNX Runtime — no network, no credential, no chat — would implement this same
/// interface and feed the same OcrDocumentReader, differing only by constructor argument. It is the
/// quadrant that most differentiates IOcrClient from a hosted vision LLM (data never leaves the box,
/// zero per-page cost, deterministic). Viability is already proven in-repo by PR #3's
/// PdfPig.OnnxLayoutAnalysis (RtDetr layout detection via ONNX Runtime); a working recognition model
/// is the remaining build (tracked follow-on D6). Documented here as a named roadmap seam, no stub code.
/// </summary>
public interface IOcrClient
{
    /// <summary>Run OCR / document parsing over a document stream and return structured markdown + pages.</summary>
    /// <param name="document">The document (or image) bytes.</param>
    /// <param name="mediaType">The document media type, e.g. <c>application/pdf</c> or <c>image/png</c>.</param>
    /// <param name="options">Optional request knobs (model id, provider settings).</param>
    /// <param name="progress">
    /// Optional progress reporter. Long-running engines (Azure Document Intelligence / Content Understanding
    /// poll an LRO) can report page-by-page progress; sync engines report once. Keeping the call unary while
    /// exposing <see cref="IProgress{T}"/> gives observability without pretending a batch op is a stream.
    /// </param>
    Task<OcrResult> GetTextAsync(
        Stream document,
        string mediaType,
        OcrOptions? options = null,
        IProgress<OcrProgress>? progress = null,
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

/// <summary>
/// An extracted table. Cells are the primary, structured representation (the Azure DI shape:
/// row/column indices + spans + kind); <see cref="MarkdownRepresentation"/> is the fallback when an engine
/// only emits markdown/HTML (e.g. Mistral OCR). Consumers prefer cells when present, markdown otherwise —
/// the "normalize the common, preserve the raw" rule, applied to tables.
/// </summary>
public sealed class OcrTable
{
    public OcrTable(
        int rowCount,
        int columnCount,
        IReadOnlyList<OcrTableCell>? cells = null,
        string? markdownRepresentation = null)
    {
        RowCount = rowCount;
        ColumnCount = columnCount;
        Cells = cells;
        MarkdownRepresentation = markdownRepresentation;
    }

    public int RowCount { get; }
    public int ColumnCount { get; }

    /// <summary>Structured cells (preferred). Null when the engine only returned markdown.</summary>
    public IReadOnlyList<OcrTableCell>? Cells { get; }

    /// <summary>Markdown/HTML table text (fallback). Null when only cells were returned.</summary>
    public string? MarkdownRepresentation { get; }

    /// <summary>Where the table sits on the page, when the engine provides geometry.</summary>
    public OcrBoundingRegion? BoundingRegion { get; init; }

    /// <summary>Render to markdown: the engine's markdown if present, else a GitHub table built from cells.</summary>
    public string ToMarkdown()
    {
        if (!string.IsNullOrWhiteSpace(MarkdownRepresentation))
        {
            return MarkdownRepresentation!;
        }
        if (Cells is not { Count: > 0 })
        {
            return string.Empty;
        }

        var grid = new string[RowCount, ColumnCount];
        foreach (OcrTableCell cell in Cells)
        {
            if (cell.RowIndex < RowCount && cell.ColumnIndex < ColumnCount)
            {
                grid[cell.RowIndex, cell.ColumnIndex] = cell.Content.Replace("|", "\\|").Replace("\n", " ");
            }
        }

        var sb = new System.Text.StringBuilder();
        for (int r = 0; r < RowCount; r++)
        {
            sb.Append("| ");
            for (int c = 0; c < ColumnCount; c++)
            {
                sb.Append(grid[r, c] ?? "").Append(" | ");
            }
            sb.AppendLine();
            if (r == 0)
            {
                sb.Append("| ");
                for (int c = 0; c < ColumnCount; c++)
                {
                    sb.Append("--- | ");
                }
                sb.AppendLine();
            }
        }
        return sb.ToString().TrimEnd();
    }
}

/// <summary>One table cell — the Azure DI <c>DocumentTableCell</c> shape (indices + spans + kind).</summary>
public sealed class OcrTableCell
{
    public OcrTableCell(int rowIndex, int columnIndex, string content)
    {
        RowIndex = rowIndex;
        ColumnIndex = columnIndex;
        Content = content;
    }

    /// <summary>Cell role, e.g. "columnHeader" / "content" (Azure DI kind). Null when unknown.</summary>
    public string? Kind { get; init; }

    public int RowIndex { get; }
    public int ColumnIndex { get; }
    public int RowSpan { get; init; } = 1;
    public int ColumnSpan { get; init; } = 1;
    public string Content { get; }
}

/// <summary>A positioned layout block (paragraph, heading, figure, …).</summary>
public sealed class OcrBlock
{
    public OcrBlock(string text) => Text = text;
    public string Text { get; }
    public string? Kind { get; init; }
    public OcrBoundingRegion? BoundingRegion { get; init; }
    public double? Confidence { get; init; }
}

/// <summary>
/// A positioned region on a page — the SHARED, provider-neutral geometry primitive. It is a polygon
/// (flattened <c>[x1,y1, x2,y2, …]</c>, clockwise) so it can faithfully carry Azure DI's
/// <c>BoundingRegion.Polygon</c> (a possibly rotation-skewed quadrilateral, <c>float[8]</c>) WITHOUT loss.
/// Engines that only emit an axis-aligned rectangle (Mistral OCR's 2-corner box) convert via
/// <see cref="FromRectangle"/>. The SAME type is reused for OCR-element geometry AND for field grounding on
/// <c>DocumentField</c> (the sibling field-extraction interface) — one region primitive, every provider, both
/// interfaces. This is why bbox is
/// a polygon, not an axis-aligned rect: an axis-aligned rect would silently flatten skewed DI regions.
/// </summary>
public sealed class OcrBoundingRegion
{
    public OcrBoundingRegion(int pageNumber, IReadOnlyList<float> polygon)
    {
        PageNumber = pageNumber;
        Polygon = polygon;
    }

    /// <summary>1-based page the region is on (a region can reference a different page than its parent).</summary>
    public int PageNumber { get; }

    /// <summary>Flattened polygon vertices <c>[x1,y1, x2,y2, …]</c>, clockwise. DI quads are 8 floats.</summary>
    public IReadOnlyList<float> Polygon { get; }

    /// <summary>Build a clockwise quad from an axis-aligned rectangle (the Mistral OCR conversion).</summary>
    public static OcrBoundingRegion FromRectangle(int pageNumber, double left, double top, double right, double bottom)
        => new(pageNumber,
        [
            (float)left, (float)top,
            (float)right, (float)top,
            (float)right, (float)bottom,
            (float)left, (float)bottom,
        ]);

    /// <summary>Axis-aligned bounds of the polygon, for the PdfPigReader <c>BoundingBox.*</c> metadata keys.</summary>
    public (float Left, float Top, float Right, float Bottom) GetBounds()
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i + 1 < Polygon.Count; i += 2)
        {
            minX = Math.Min(minX, Polygon[i]);
            maxX = Math.Max(maxX, Polygon[i]);
            minY = Math.Min(minY, Polygon[i + 1]);
            maxY = Math.Max(maxY, Polygon[i + 1]);
        }
        return (minX, minY, maxX, maxY);
    }
}

/// <summary>
/// Progress for a long-running OCR call. Engines that poll an LRO (Azure DI / Content Understanding) report
/// pages as they complete; sync engines (Mistral OCR) report a single terminal update.
/// </summary>
public sealed class OcrProgress
{
    public int? PagesProcessed { get; init; }
    public int? TotalPages { get; init; }
    public string? Status { get; init; }
}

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
