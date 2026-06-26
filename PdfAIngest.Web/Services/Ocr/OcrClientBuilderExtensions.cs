using Microsoft.Extensions.AI;

namespace PdfAIngest.Web.Services.Ocr;

/// <summary>
/// App-owned <c>.UseRetry()</c> middleware stage over the package's <see cref="OcrClientBuilder"/>.
/// Logging / OpenTelemetry / ConfigureOptions ship with Microsoft.Extensions.AI; retry does not (it is an
/// HTTP-pipeline concern upstream), so this reference app composes its own retry stage the same way:
/// one <see cref="OcrClientBuilder.Use(Func{IOcrClient, IOcrClient})"/> call, provider-agnostic.
/// </summary>
public static class OcrClientBuilderExtensions
{
    /// <summary>Retry transient failures (e.g. the Foundry Mistral OCR cold-start 503) with backoff.</summary>
    public static OcrClientBuilder UseRetry(
        this OcrClientBuilder builder, int maxAttempts = 5, TimeSpan? baseDelay = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.Use(inner => new RetryingOcrClient(inner, maxAttempts, baseDelay));
    }
}
