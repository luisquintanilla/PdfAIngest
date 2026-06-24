namespace PdfAIngest.Web.Services.Ocr;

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
        Stream document, string mediaType, OcrOptions? options = null, CancellationToken cancellationToken = default)
        => Inner.GetTextAsync(document, mediaType, options, cancellationToken);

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
        Stream document, string mediaType, OcrOptions? options = null, CancellationToken cancellationToken = default)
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
                return await Inner.GetTextAsync(replay, mediaType, options, cancellationToken).ConfigureAwait(false);
            }
            catch (OcrException ex) when (ex.Transient && attempt < maxAttempts)
            {
                await Task.Delay(_baseDelay * attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
