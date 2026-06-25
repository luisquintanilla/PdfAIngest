using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PdfAIngest.Web.Services.Ocr;

/// <summary>
/// The <c>.UseXxx()</c> middleware helpers — each a one-liner over the single
/// <see cref="OcrClientBuilder.Use(Func{IOcrClient, IServiceProvider, IOcrClient})"/> primitive, mirroring
/// <c>UseLogging()/UseRetry-style</c> helpers across every Microsoft.Extensions.AI capability. Cross-cutting
/// concerns live here once, provider-agnostic, instead of being re-coded inside each engine.
/// </summary>
public static class OcrClientBuilderExtensions
{
    /// <summary>
    /// Retry transient failures (e.g. the Foundry Mistral OCR cold-start 503) with backoff. This replaces
    /// the old <c>new RetryingOcrClient(inner)</c> hand-wrapping with a composable pipeline stage.
    /// </summary>
    public static OcrClientBuilder UseRetry(
        this OcrClientBuilder builder, int maxAttempts = 5, TimeSpan? baseDelay = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.Use(inner => new RetryingOcrClient(inner, maxAttempts, baseDelay));
    }

    /// <summary>
    /// Log each OCR call. When <paramref name="loggerFactory"/> is null the factory is resolved from the
    /// service provider (the DI path), exactly like M.E.AI's <c>UseLogging()</c>; with no DI it falls back
    /// to <see cref="NullLoggerFactory"/>.
    /// </summary>
    public static OcrClientBuilder UseLogging(
        this OcrClientBuilder builder, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.Use((inner, services) =>
        {
            ILoggerFactory factory = loggerFactory
                ?? services.GetService<ILoggerFactory>()
                ?? NullLoggerFactory.Instance;
            return new LoggingOcrClient(inner, factory.CreateLogger(typeof(LoggingOcrClient).FullName!));
        });
    }
}
