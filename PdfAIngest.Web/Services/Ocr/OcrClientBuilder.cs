namespace PdfAIngest.Web.Services.Ocr;

/// <summary>
/// Composes an <see cref="IOcrClient"/> pipeline by stacking middleware over an inner engine — the exact
/// <c>ChatClientBuilder</c> shape, and the shape EVERY Microsoft.Extensions.AI capability ships
/// (IChatClient, IEmbeddingGenerator, ISpeechToTextClient, ITextToSpeechClient, IImageGenerator,
/// IHostedFileClient, IRealtimeClient). The single composition primitive is
/// <see cref="Use(Func{IOcrClient, IServiceProvider, IOcrClient})"/>; every <c>.UseXxx()</c> helper calls it.
///
/// This is provider-neutral by construction: the same <c>.UseRetry().UseLogging()</c> pipeline wraps ANY
/// engine (Foundry Mistral OCR, Mistral-direct, Azure Document Intelligence, Content Understanding, a
/// vision-LLM adapter) identically. You compose a client; you never set a flag. The first <c>.Use</c> call
/// becomes the OUTERMOST decorator (sees the request first), matching the M.E.AI convention.
/// </summary>
public sealed class OcrClientBuilder
{
    private readonly Func<IServiceProvider, IOcrClient> _innerFactory;
    private readonly List<Func<IOcrClient, IServiceProvider, IOcrClient>> _factories = [];

    /// <summary>Start a pipeline over a concrete inner engine.</summary>
    public OcrClientBuilder(IOcrClient innerClient)
    {
        ArgumentNullException.ThrowIfNull(innerClient);
        _innerFactory = _ => innerClient;
    }

    /// <summary>Start a pipeline over an engine resolved lazily from the service provider (the DI path).</summary>
    public OcrClientBuilder(Func<IServiceProvider, IOcrClient> innerClientFactory)
    {
        ArgumentNullException.ThrowIfNull(innerClientFactory);
        _innerFactory = innerClientFactory;
    }

    /// <summary>
    /// Add a middleware stage. This is THE primitive — <see cref="OcrClientBuilderExtensions.UseRetry"/>,
    /// <see cref="OcrClientBuilderExtensions.UseLogging"/>, and any future <c>.UseXxx()</c> are thin wrappers.
    /// </summary>
    public OcrClientBuilder Use(Func<IOcrClient, IServiceProvider, IOcrClient> clientFactory)
    {
        ArgumentNullException.ThrowIfNull(clientFactory);
        _factories.Add(clientFactory);
        return this;
    }

    /// <summary>Convenience overload when the stage doesn't need the service provider.</summary>
    public OcrClientBuilder Use(Func<IOcrClient, IOcrClient> clientFactory)
    {
        ArgumentNullException.ThrowIfNull(clientFactory);
        return Use((inner, _) => clientFactory(inner));
    }

    /// <summary>Materialize the pipeline. Stages apply in reverse add-order so the first <c>.Use</c> is outermost.</summary>
    public IOcrClient Build(IServiceProvider? services = null)
    {
        services ??= EmptyServiceProvider.Instance;
        IOcrClient client = _innerFactory(services)
            ?? throw new InvalidOperationException("The inner IOcrClient factory returned null.");
        for (int i = _factories.Count - 1; i >= 0; i--)
        {
            client = _factories[i](client, services)
                ?? throw new InvalidOperationException(
                    $"The {nameof(OcrClientBuilder)} middleware at index {i} returned null.");
        }
        return client;
    }
}

/// <summary>Extension entry point onto the builder — the <c>IChatClient.AsBuilder()</c> analog.</summary>
public static class OcrClientBuilderFactoryExtensions
{
    /// <summary>Wrap an existing engine in a builder so cross-cutting middleware can be composed over it.</summary>
    public static OcrClientBuilder AsBuilder(this IOcrClient innerClient)
    {
        ArgumentNullException.ThrowIfNull(innerClient);
        return new OcrClientBuilder(innerClient);
    }
}

/// <summary>An empty service provider used when <see cref="OcrClientBuilder.Build"/> is called without DI.</summary>
internal sealed class EmptyServiceProvider : IServiceProvider
{
    public static readonly EmptyServiceProvider Instance = new();
    public object? GetService(Type serviceType) => null;
}
