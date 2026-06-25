using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace PdfAIngest.Web.Services.Ocr;

/// <summary>
/// IOcrClient over the SAME Mistral OCR engine/protocol as <see cref="FoundryMistralOcrClient"/>, but
/// for the Mistral-DIRECT host: api.mistral.ai, static API key, /v1/ocr, public URLs allowed.
///
/// This is the "OpenAIClient" of the pair (vendor-direct, keyed); FoundryMistralOcrClient is the
/// "AzureOpenAIClient" (host, keyless). They share the wire schema (parsed once in MistralOcrWire) but
/// split into two classes because the HOST leaks: credential model, route, and input constraints
/// differ. The thing that "works with both" is the IOcrClient interface, not one class — exactly how
/// OpenAIClient/AzureOpenAIClient both produce an IChatClient. No host boolean anywhere.
/// </summary>
public sealed class MistralOcrClient : IOcrClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly Uri _ocrUri;
    private readonly string _defaultModel;
    private readonly bool _ownsHttp;

    public MistralOcrClient(
        string apiKey,
        Uri? endpoint = null,
        string defaultModel = "mistral-ocr-latest",
        HttpClient? httpClient = null)
    {
        _apiKey = apiKey;
        _defaultModel = defaultModel;
        var baseUri = endpoint ?? new Uri("https://api.mistral.ai");
        _ocrUri = new Uri($"{baseUri.ToString().TrimEnd('/')}/v1/ocr");
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    }

    public async Task<OcrResult> GetTextAsync(
        Stream document,
        string mediaType,
        OcrOptions? options = null,
        IProgress<OcrProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var ms = new MemoryStream();
        await document.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
        string b64 = Convert.ToBase64String(ms.ToArray());

        bool isImage = mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
        string model = options?.ModelId ?? _defaultModel;
        string urlKey = isImage ? "image_url" : "document_url";
        var payload = new JsonObject
        {
            ["model"] = model,
            ["document"] = new JsonObject
            {
                ["type"] = urlKey,
                [urlKey] = $"data:{mediaType};base64,{b64}",
            },
            ["include_image_base64"] = options?.IncludeImages ?? false,
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, _ocrUri)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        // The host difference, made concrete: a static bearer key, not an Entra token.
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        using HttpResponseMessage resp = await _http
            .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            string body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new OcrException((int)resp.StatusCode, body, transient: resp.StatusCode == HttpStatusCode.ServiceUnavailable);
        }

        using JsonDocument json = await JsonDocument
            .ParseAsync(await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        OcrResult result = MistralOcrWire.Parse(json.RootElement, ocrSource: "mistral-direct-ocr", fallbackModel: model);
        progress?.Report(new OcrProgress { PagesProcessed = result.Pages.Count, TotalPages = result.Pages.Count, Status = "completed" });
        return result;
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceType.IsInstanceOfType(this) ? this : serviceType == typeof(HttpClient) ? _http : null;

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
