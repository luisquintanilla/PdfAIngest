using Microsoft.Extensions.DataIngestion;
using PdfAIngest.Web.Services.Ocr;

namespace PdfAIngest.Web.Services.Ingestion;

/// <summary>
/// The media-type router. The PDF lane now goes through the provider-agnostic
/// <see cref="OcrDocumentReader"/> over an injected <see cref="IOcrClient"/> (Foundry Mistral OCR,
/// keyless) — the document-AI "depth" lane — instead of PdfPigReader's retired VisionOnly mode.
///
/// VisionOnly is gone on purpose: "use a VLM end-to-end" is not a backend reading mode, it is a
/// different reader. The engine is now a swappable building block behind the IOcrClient contract,
/// not a flag on the PDF backend (see ANALYSIS.md in the mistral-ocr-medi spike). Born-digital and
/// hybrid PDFs still belong on PdfPigReader {TextOnly, Hybrid}; this app routes the high-fidelity
/// document-AI lane.
/// </summary>
internal sealed class DocumentReader(DirectoryInfo rootDirectory, IngestionDocumentReader pdfReader) : IngestionDocumentReader
{
    private readonly MarkdownReader _markdownReader = new();

    public override Task<IngestionDocument> ReadAsync(FileInfo source, string identifier, string? mediaType = null, CancellationToken cancellationToken = default)
    {
        if (Path.IsPathFullyQualified(identifier))
        {
            // Normalize the identifier to its relative path
            identifier = Path.GetRelativePath(rootDirectory.FullName, identifier);
        }

        mediaType = GetCustomMediaType(source) ?? mediaType;
        return base.ReadAsync(source, identifier, mediaType, cancellationToken);
    }

    public override Task<IngestionDocument> ReadAsync(Stream source, string identifier, string mediaType, CancellationToken cancellationToken = default)
        => mediaType switch
        {
            "application/pdf" => pdfReader.ReadAsync(source, identifier, mediaType, cancellationToken),
            "text/markdown" => _markdownReader.ReadAsync(source, identifier, mediaType, cancellationToken),
            _ => throw new InvalidOperationException($"Unsupported media type '{mediaType}'"),
        };

    private static string? GetCustomMediaType(FileInfo source)
        => source.Extension switch
        {
            ".md" => "text/markdown",
            _ => null
        };
}
