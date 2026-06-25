using Microsoft.Extensions.DependencyInjection;

namespace PdfAIngest.Web.Services.Ocr;

/// <summary>
/// Registers an <see cref="IOcrClient"/> pipeline in DI and returns the <see cref="OcrClientBuilder"/> so
/// middleware can be chained at registration time — exactly how <c>AddChatClient</c> /
/// <c>AddEmbeddingGenerator</c> return their builders. Provider-neutral: the engine is whatever factory you
/// pass; the registered service is always the composed <see cref="IOcrClient"/> contract.
/// </summary>
public static class OcrClientBuilderServiceCollectionExtensions
{
    /// <summary>Register a concrete engine and return the builder for further <c>.UseXxx()</c> chaining.</summary>
    public static OcrClientBuilder AddOcrClient(
        this IServiceCollection services,
        IOcrClient innerClient,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(innerClient);
        return AddOcrClient(services, _ => innerClient, lifetime);
    }

    /// <summary>Register an engine resolved from the service provider and return the builder.</summary>
    public static OcrClientBuilder AddOcrClient(
        this IServiceCollection services,
        Func<IServiceProvider, IOcrClient> innerClientFactory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(innerClientFactory);

        var builder = new OcrClientBuilder(innerClientFactory);
        services.Add(new ServiceDescriptor(typeof(IOcrClient), builder.Build, lifetime));
        return builder;
    }

    /// <summary>Register a keyed engine (the DI "factory" point for selecting one provider among many).</summary>
    public static OcrClientBuilder AddKeyedOcrClient(
        this IServiceCollection services,
        object? serviceKey,
        IOcrClient innerClient,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(innerClient);
        return AddKeyedOcrClient(services, serviceKey, _ => innerClient, lifetime);
    }

    /// <summary>Register a keyed engine resolved from the service provider and return the builder.</summary>
    public static OcrClientBuilder AddKeyedOcrClient(
        this IServiceCollection services,
        object? serviceKey,
        Func<IServiceProvider, IOcrClient> innerClientFactory,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(innerClientFactory);

        var builder = new OcrClientBuilder(innerClientFactory);
        services.Add(new ServiceDescriptor(typeof(IOcrClient), serviceKey, (sp, _) => builder.Build(sp), lifetime));
        return builder;
    }
}
