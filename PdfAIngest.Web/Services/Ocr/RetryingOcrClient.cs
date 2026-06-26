namespace PdfAIngest.Web.Services.Ocr;

using Microsoft.Extensions.AI;

/// <summary>
/// Retries transient failures (the Foundry Mistral OCR "Model is not available" 503, code 3700) with
/// exponential backoff. Kept app-owned because the upstream <see cref="IOcrClient"/> deliberately does
/// not ship retry middleware (resilience there is an HTTP-pipeline concern); this reference app keeps it
/// for the Foundry Mistral OCR cold-start. It derives from the package's <see cref="DelegatingOcrClient"/>,
/// so the same composable pipeline (<c>.AsBuilder().UseRetry().UseLogging()</c>) wraps any engine.
/// </summary>
public sealed class RetryingOcrClient(
    IOcrClient inner,
    int maxAttempts = 5,
    TimeSpan? baseDelay = null) : DelegatingOcrClient(inner)
{
    private readonly TimeSpan _baseDelay = baseDelay ?? TimeSpan.FromSeconds(3);

    public override async Task<OcrResult> GetTextAsync(
        Stream document, string mediaType, OcrOptions? options = null,
        IProgress<OcrProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        // The stream must be replayable across attempts; buffer it once.
        byte[] buffer;
        using (var ms = new MemoryStream())
        {
            await document.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
            buffer = ms.ToArray();
        }

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var replay = new MemoryStream(buffer, writable: false);
                return await InnerClient.GetTextAsync(replay, mediaType, options, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (OcrException ex) when (ex.Transient && attempt < maxAttempts)
            {
                await Task.Delay(_baseDelay * attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
