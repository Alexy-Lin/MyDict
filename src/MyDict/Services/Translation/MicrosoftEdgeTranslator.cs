using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace MyDict.Services.Translation;

/// <summary>
/// Microsoft translation through the endpoint used by the Edge browser's built-in page translator.
/// This is NOT a public, documented API: there is no SLA and it may change or stop working at any time.
/// Failures are reported to the user; this class never falls back to another (paid) engine.
/// </summary>
public sealed class MicrosoftEdgeTranslator(HttpClient http, TimeSpan? timeout = null) : ITranslator
{
    public const string Endpoint = "https://edge.microsoft.com/translate/translatetext";

    private const string Unofficial = "该接口是 Edge 浏览器网页翻译的内部接口，非官方公开 API，不保证可用。可稍后重试，或在设置中手动改用 DeepSeek。";

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(10);

    public TranslationEngine Engine => TranslationEngine.Microsoft;

    public static Uri BuildUri(string from, string to) => new(
        $"{Endpoint}?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&isEnterpriseClient=false");

    public async Task<TranslationResult> TranslateAsync(string text, string from, string to, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeout);

        using var req = new HttpRequestMessage(HttpMethod.Post, BuildUri(from, to))
        {
            Content = new StringContent(JsonSerializer.Serialize(new[] { text }), Encoding.UTF8, "application/json"),
        };

        string body;
        HttpStatusCode status;
        try
        {
            using var resp = await http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            status = resp.StatusCode;
            body = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TranslationException($"微软免费翻译请求超时（{_timeout.TotalSeconds:0} 秒）。{Unofficial}");
        }
        catch (HttpRequestException ex)
        {
            throw new TranslationException($"无法连接微软免费翻译（网络错误）。{Unofficial}", ex);
        }

        if (status != HttpStatusCode.OK)
            throw new TranslationException($"微软免费翻译返回错误 HTTP {(int)status}。{Unofficial}");

        string? translated = ParseResponse(body);
        if (translated == null)
            throw new TranslationException($"微软免费翻译返回了无法识别的数据，接口可能已变更。{Unofficial}");
        return new TranslationResult(translated, Engine, from, to);
    }

    /// <summary>
    /// Accepts the Translator v3 shape <c>[{"translations":[{"text":"…"}]}]</c>, and a plain string array as a fallback.
    /// </summary>
    internal static string? ParseResponse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var parts = new List<string>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    parts.Add(item.GetString()!);
                }
                else if (item.ValueKind == JsonValueKind.Object
                         && item.TryGetProperty("translations", out var tr)
                         && tr.ValueKind == JsonValueKind.Array && tr.GetArrayLength() > 0
                         && tr[0].TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    parts.Add(t.GetString()!);
                }
                else
                {
                    return null;
                }
            }
            return parts.Count == 0 ? null : string.Join("\n", parts);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
