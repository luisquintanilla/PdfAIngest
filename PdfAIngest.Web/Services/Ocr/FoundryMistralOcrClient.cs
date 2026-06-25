using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Microsoft.Extensions.AI;

namespace PdfAIngest.Web.Services.Ocr;

/// <summary>
/// IOcrClient over the Mistral OCR wire protocol (document -&gt; pages[]) hosted on Azure AI Foundry,
/// authenticated KEYLESS with Entra ID (TokenCredential).
///
/// This is the "AzureOpenAIClient" of the family: same engine/protocol as <see cref="MistralOcrClient"/>
/// (Mistral-direct), but split into its own class because the HOST leaks — Entra token + scope instead
/// of a static key, the vendor-namespaced route /providers/mistral/azure/ocr, and base64-data-URL-only
/// input. The model/deployment id is a parameter (OcrOptions.ModelId), never baked into the type.
/// </summary>
public sealed class FoundryMistralOcrClient : IOcrClient, IDisposable
{
    private static readonly string[] s_scope = ["https://cognitiveservices.azure.com/.default"];

    private readonly HttpClient _http;
    private readonly TokenCredential _credential;
    private readonly Uri _ocrUri;
    private readonly string _defaultModel;
    private readonly bool _ownsHttp;

    public FoundryMistralOcrClient(
        Uri endpoint,
        TokenCredential credential,
        string defaultModel = "mistral-ocr-4-0",
        HttpClient? httpClient = null)
    {
        _credential = credential;
        _defaultModel = defaultModel;
        _ocrUri = new Uri($"{endpoint.ToString().TrimEnd('/')}/providers/mistral/azure/ocr");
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
        AccessToken token = await _credential
            .GetTokenAsync(new TokenRequestContext(s_scope), cancellationToken)
            .ConfigureAwait(false);

        using var ms = new MemoryStream();
        await document.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
        string b64 = Convert.ToBase64String(ms.ToArray());

        // Foundry accepts base64 data URLs only. Images use type=image_url, documents document_url.
        bool isImage = mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
        string model = options?.ModelId ?? _defaultModel;
        string urlKey = isImage ? "image_url" : "document_url";
        // Build the body with JsonNode (reflection-free) so the library works under the .NET 10
        // default where reflection-based JSON serialization is disabled.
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
        if (options?.AdditionalProperties is { } extra)
        {
            foreach (var kvp in extra)
            {
                payload[kvp.Key] = kvp.Value is null ? null : JsonValue.Create(kvp.Value);
            }
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, _ocrUri)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new("Bearer", token.Token);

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

        OcrResult result = MistralOcrWire.Parse(json.RootElement, ocrSource: "foundry-mistral-ocr", fallbackModel: model);
        // Sync engine: one terminal progress update so LRO and sync engines look the same to callers.
        progress?.Report(new OcrProgress
        {
            PagesProcessed = result.Pages.Count,
            TotalPages = result.Pages.Count,
            Status = "completed",
        });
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

/// <summary>Raised when an OCR engine returns a non-success response. Carries the transient flag for retry.</summary>
public sealed class OcrException(int statusCode, string body, bool transient)
    : Exception($"OCR engine returned HTTP {statusCode}: {body}")
{
    public int StatusCode { get; } = statusCode;
    public bool Transient { get; } = transient;
}

/// <summary>
/// Shared parser for the Mistral OCR wire shape (document -&gt; pages[]). Both the Foundry-hosted and
/// the Mistral-direct clients speak this exact schema, so the mapping lives once here. This is the
/// "engine/protocol" both host-specific classes implement.
/// </summary>
internal static class MistralOcrWire
{
    public static OcrResult Parse(JsonElement root, string ocrSource, string fallbackModel)
    {
        var pages = new List<OcrPage>();
        if (root.TryGetProperty("pages", out var pagesEl) && pagesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement p in pagesEl.EnumerateArray())
            {
                int index = p.TryGetProperty("index", out var i) ? i.GetInt32() : pages.Count;
                int pageNumber = index + 1;
                string markdown = p.TryGetProperty("markdown", out var md) ? md.GetString() ?? "" : "";

                var tables = new List<OcrTable>();
                if (p.TryGetProperty("tables", out var t) && t.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement te in t.EnumerateArray())
                    {
                        string tmd = te.TryGetProperty("markdown", out var tm) ? tm.GetString() ?? ""
                            : te.ToString();
                        // Mistral emits a markdown/HTML table string (no structured cells) -> markdown fallback.
                        tables.Add(new OcrTable(rowCount: 0, columnCount: 0, cells: null, markdownRepresentation: tmd)
                        {
                            BoundingRegion = ReadRegion(te, pageNumber),
                        });
                    }
                }

                var blocks = new List<OcrBlock>();
                if (p.TryGetProperty("blocks", out var b) && b.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement be in b.EnumerateArray())
                    {
                        string text = be.TryGetProperty("text", out var bt) ? bt.GetString() ?? ""
                            : be.TryGetProperty("markdown", out var bm) ? bm.GetString() ?? "" : "";
                        blocks.Add(new OcrBlock(text)
                        {
                            Kind = be.TryGetProperty("type", out var bk) ? bk.GetString() : null,
                            BoundingRegion = ReadRegion(be, pageNumber),
                            Confidence = ReadConfidence(be),
                        });
                    }
                }

                pages.Add(new OcrPage(index, markdown)
                {
                    Tables = tables,
                    Blocks = blocks,
                    Confidence = ReadConfidence(p),
                });
            }
        }

        OcrUsage? usage = null;
        if (root.TryGetProperty("usage_info", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            usage = new OcrUsage
            {
                PagesProcessed = u.TryGetProperty("pages_processed", out var pp) && pp.TryGetInt32(out int ppv) ? ppv : null,
            };
        }

        string? model = root.TryGetProperty("model", out var m) ? m.GetString() : fallbackModel;

        return new OcrResult(pages)
        {
            OcrSource = ocrSource,
            ModelId = model,
            Usage = usage,
            RawRepresentation = root.Clone(), // preserve the raw — nothing lost
        };
    }

    private static OcrBoundingRegion? ReadRegion(JsonElement el, int pageNumber)
    {
        // Mistral blocks expose a 2-corner axis-aligned bbox; field names vary by version, so probe a few
        // shapes, then convert rect -> 4-point clockwise polygon (the shared region primitive).
        if (el.TryGetProperty("bbox", out var bbox) && bbox.ValueKind == JsonValueKind.Object)
        {
            double? l = GetNum(bbox, "x0", "left", "x_min", "top_left_x");
            double? t = GetNum(bbox, "y0", "top", "y_min", "top_left_y");
            double? r = GetNum(bbox, "x1", "right", "x_max", "bottom_right_x");
            double? b = GetNum(bbox, "y1", "bottom", "y_max", "bottom_right_y");
            if (l is { } && t is { } && r is { } && b is { })
            {
                return OcrBoundingRegion.FromRectangle(pageNumber, l.Value, t.Value, r.Value, b.Value);
            }
        }
        return null;
    }

    private static double? ReadConfidence(JsonElement el)
    {
        if (el.TryGetProperty("confidence_scores", out var cs))
        {
            if (cs.ValueKind == JsonValueKind.Number) return cs.GetDouble();
            if (cs.ValueKind == JsonValueKind.Object && cs.TryGetProperty("mean", out var mean) && mean.TryGetDouble(out double mv)) return mv;
        }
        if (el.TryGetProperty("confidence", out var c) && c.ValueKind == JsonValueKind.Number) return c.GetDouble();
        return null;
    }

    private static double? GetNum(JsonElement obj, params string[] names)
    {
        foreach (string n in names)
        {
            if (obj.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        }
        return null;
    }
}
