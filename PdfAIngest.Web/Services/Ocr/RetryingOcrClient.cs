namespace PdfAIngest.Web.Services.Ocr;

using System.Diagnostics;
using Microsoft.Extensions.Logging;

/// <summary>
/// Base class for IOcrClient middleware — the DelegatingChatClient analog. Cross-cutting concerns
/// (retry, caching, telemetry) are composed by wrapping the interface, not re-coded per provider.
/// This is exactly why the seam has to be the CLIENT, not a flag on the reader: you can decorate a
/// client, you cannot decorate a flag.
/// </summary>
public abstract class DelegatingOcrClient(IOcrClient inner) : IOcrClient
{
    protected IOcrClient Inner { get; } = inner;

    public virtual Task<OcrResult> GetTextAsync(
        Stream document, string mediaType, OcrOptions? options = null,
        IProgress<OcrProgress>? progress = null, CancellationToken cancellationToken = default)
        => Inner.GetTextAsync(document, mediaType, options, progress, cancellationToken);

    public virtual object? GetService(Type serviceType, object? serviceKey = null)
        => serviceType.IsInstanceOfType(this) ? this : Inner.GetService(serviceType, serviceKey);
}

/// <summary>
/// Retries transient failures (the Foundry Mistral OCR "Model is not available" 503, code 3700) with
/// exponential backoff. The model genuinely emits these on cold start / capacity, so the resilience
/// belongs in the pipeline once, provider-agnostic — not copy-pasted into every engine.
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
                return await Inner.GetTextAsync(replay, mediaType, options, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (OcrException ex) when (ex.Transient && attempt < maxAttempts)
            {
                await Task.Delay(_baseDelay * attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}

/// <summary>
/// Logs each OCR call (engine, media type, page count, elapsed) — the LoggingChatClient analog. Composed
/// via <see cref="OcrClientBuilderExtensions.UseLogging"/>, so it is provider-agnostic: the same logging
/// stage wraps any engine. <see cref="UseLogging"/> resolves the <see cref="ILoggerFactory"/> from DI when
/// one isn't supplied, exactly like M.E.AI's UseLogging.
/// </summary>
public sealed class LoggingOcrClient(IOcrClient inner, ILogger logger) : DelegatingOcrClient(inner)
{
    public override async Task<OcrResult> GetTextAsync(
        Stream document, string mediaType, OcrOptions? options = null,
        IProgress<OcrProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("OCR invoked: mediaType={MediaType}, model={Model}", mediaType, options?.ModelId);
        long start = Stopwatch.GetTimestamp();
        try
        {
            OcrResult result = await base
                .GetTextAsync(document, mediaType, options, progress, cancellationToken)
                .ConfigureAwait(false);
            logger.LogInformation(
                "OCR completed: source={Source}, pages={Pages}, elapsed={ElapsedMs}ms",
                result.OcrSource, result.Pages.Count, (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            return result;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "OCR failed after {ElapsedMs}ms",
                (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}
