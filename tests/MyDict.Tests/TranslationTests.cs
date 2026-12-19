using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using MyDict.Services;
using MyDict.Services.Translation;

namespace MyDict.Tests;

internal sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = new();

    public static FakeHandler Returning(HttpStatusCode status, string body) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request, body));
        return await respond(request, ct);
    }
}

internal sealed class ThrowingTranslator(TranslationEngine engine) : ITranslator
{
    public int Calls { get; private set; }
    public TranslationEngine Engine => engine;

    public Task<TranslationResult> TranslateAsync(string text, string from, string to, CancellationToken ct)
    {
        Calls++;
        throw new InvalidOperationException("must not be called");
    }
}

public class TextRouterTests
{
    [Theory]
    [InlineData("hello", SelectionKind.EnglishTerm)]
    [InlineData(" take off ", SelectionKind.EnglishTerm)]
    [InlineData("This is a test.", SelectionKind.FullText)]
    [InlineData("I like it very much", SelectionKind.FullText)]
    [InlineData("first line\nsecond line", SelectionKind.FullText)]
    [InlineData("放弃", SelectionKind.ChineseTerm)]
    [InlineData("“放弃”。", SelectionKind.ChineseTerm)]
    [InlineData("放弃，坚持", SelectionKind.FullText)]
    [InlineData("我们今天去公园散步吧", SelectionKind.FullText)]
    [InlineData("123 456", SelectionKind.NotText)]
    [InlineData("   ", SelectionKind.NotText)]
    public void Classify_routes_words_to_dictionary_and_sentences_to_translation(string text, SelectionKind expected) =>
        Assert.Equal(expected, TextRouter.Classify(text));

    [Theory]
    [InlineData("Hello world", TranslationDirection.Auto, "en", "zh-Hans")]
    [InlineData("今天天气很好，适合 hiking。", TranslationDirection.Auto, "zh-Hans", "en")]
    [InlineData("今天天气很好", TranslationDirection.EnToZh, "en", "zh-Hans")]
    [InlineData("Hello", TranslationDirection.ZhToEn, "zh-Hans", "en")]
    public void ResolveLanguages_detects_or_follows_direction(string text, TranslationDirection dir, string from, string to) =>
        Assert.Equal((from, to), TextRouter.ResolveLanguages(text, dir));
}

public class MicrosoftEdgeTranslatorTests
{
    [Fact]
    public async Task Posts_json_array_without_auth_and_parses_result()
    {
        var handler = FakeHandler.Returning(HttpStatusCode.OK,
            """[{"detectedLanguage":{"language":"en","score":1.0},"translations":[{"text":"你好，世界。","to":"zh-Hans"}]}]""");
        var t = new MicrosoftEdgeTranslator(new HttpClient(handler));

        var r = await t.TranslateAsync("Hello, world.", "", "zh-Hans", default);

        Assert.Equal("你好，世界。", r.Text);
        var (req, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("https://edge.microsoft.com/translate/translatetext?from=&to=zh-Hans&isEnterpriseClient=false",
            req.RequestUri!.AbsoluteUri);
        Assert.Null(req.Headers.Authorization);
        Assert.Equal(new[] { "Hello, world." }, JsonSerializer.Deserialize<string[]>(body));
    }

    [Fact]
    public async Task Http_error_is_reported_and_never_falls_back_to_DeepSeek()
    {
        var ms = new MicrosoftEdgeTranslator(new HttpClient(FakeHandler.Returning(HttpStatusCode.NotFound, "")));
        var ds = new ThrowingTranslator(TranslationEngine.DeepSeek);
        var service = new TranslationService(ms, ds);

        var ex = await Assert.ThrowsAsync<TranslationException>(() =>
            service.TranslateAsync("Hello there, friend.", TranslationEngine.Microsoft, TranslationDirection.Auto, default));

        Assert.Contains("404", ex.Message);
        Assert.Contains("非官方", ex.Message);
        Assert.Equal(0, ds.Calls);
    }

    [Fact]
    public async Task Timeout_is_reported_as_translation_error()
    {
        var handler = new FakeHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var t = new MicrosoftEdgeTranslator(new HttpClient(handler), TimeSpan.FromMilliseconds(50));

        var ex = await Assert.ThrowsAsync<TranslationException>(() => t.TranslateAsync("Hello", "", "zh-Hans", default));
        Assert.Contains("超时", ex.Message);
    }

    [Theory]
    [InlineData("""{"error":"x"}""")]
    [InlineData("not json")]
    [InlineData("[]")]
    public void Unexpected_response_shape_is_rejected(string body) => Assert.Null(MicrosoftEdgeTranslator.ParseResponse(body));
}

public class DeepSeekTranslatorTests
{
    // Obviously fake placeholder, not a real credential.
    private const string FakeKey = "sk-test-0000000000000000000000000000";

    private static readonly DateTimeOffset PeakTime = new(2026, 12, 21, 2, 0, 0, TimeSpan.Zero); // Monday 10:00 Beijing

    [Fact]
    public async Task Sends_flash_model_with_thinking_disabled_and_estimates_cost_from_usage()
    {
        var handler = FakeHandler.Returning(HttpStatusCode.OK, """
            {"choices":[{"message":{"role":"assistant","content":"你好"},"finish_reason":"stop"}],
             "usage":{"prompt_tokens":100000,"completion_tokens":50000,"prompt_cache_hit_tokens":0,"prompt_cache_miss_tokens":100000}}
            """);
        var t = new DeepSeekTranslator(new HttpClient(handler), () => FakeKey, () => PeakTime);

        var r = await t.TranslateAsync("Hello", "en", "zh-Hans", default);

        var (req, body) = Assert.Single(handler.Requests);
        Assert.Equal("https://api.deepseek.com/chat/completions", req.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        Assert.Equal(FakeKey, req.Headers.Authorization.Parameter);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("deepseek-flash", json.RootElement.GetProperty("model").GetString());
        Assert.Equal("disabled", json.RootElement.GetProperty("thinking").GetProperty("type").GetString());
        Assert.False(json.RootElement.GetProperty("stream").GetBoolean());
        Assert.True(json.RootElement.GetProperty("max_tokens").GetInt32() > 0);

        Assert.Equal("你好", r.Text);
        Assert.Equal(100000, r.Usage!.PromptTokens);
        Assert.Equal(0.2m + 0.4m, r.EstimatedCostCny); // peak: 0.1M × ¥2 + 0.05M × ¥8
        Assert.False(r.Truncated);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "认证失败")]
    [InlineData(HttpStatusCode.PaymentRequired, "余额不足")]
    [InlineData(HttpStatusCode.TooManyRequests, "频繁")]
    public async Task Errors_are_explained_without_leaking_the_key(HttpStatusCode status, string expected)
    {
        var t = new DeepSeekTranslator(new HttpClient(FakeHandler.Returning(status, "{\"error\":{\"message\":\"bad key " + FakeKey + "\"}}")), () => FakeKey);

        var ex = await Assert.ThrowsAsync<TranslationException>(() => t.TranslateAsync("Hello", "en", "zh-Hans", default));
        Assert.Contains(expected, ex.Message);
        Assert.DoesNotContain(FakeKey, ex.ToString());
    }

    [Fact]
    public async Task Key_store_failure_stops_before_any_request()
    {
        var handler = FakeHandler.Returning(HttpStatusCode.OK, "{}");
        var t = new DeepSeekTranslator(new HttpClient(handler), () => throw new SecretStoreException("无法解密"));

        var ex = await Assert.ThrowsAsync<TranslationException>(() => t.TranslateAsync("Hello", "en", "zh-Hans", default));
        Assert.Contains("无法解密", ex.Message);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("2026-12-21T02:00:00Z", true)]   // Mon 10:00 Beijing
    [InlineData("2026-12-21T07:30:00Z", true)]   // Mon 15:30 Beijing
    [InlineData("2026-12-21T05:00:00Z", false)]  // Mon 13:00 Beijing (lunch gap)
    [InlineData("2026-12-21T12:00:00Z", false)]  // Mon 20:00 Beijing
    [InlineData("2026-12-19T02:00:00Z", false)]  // Saturday
    public void Peak_hours_follow_published_UTC_windows(string utc, bool peak) =>
        Assert.Equal(peak, DeepSeekPricing.IsPeak(DateTimeOffset.Parse(utc)));

    [Fact]
    public void Off_peak_is_half_price()
    {
        var usage = new TokenUsage(1_000_000, 1_000_000, 0, 1_000_000);
        Assert.Equal(10m, DeepSeekPricing.Estimate(usage, DateTimeOffset.Parse("2026-12-21T02:00:00Z")));
        Assert.Equal(5m, DeepSeekPricing.Estimate(usage, DateTimeOffset.Parse("2026-12-19T02:00:00Z")));
    }
}

public class TranslationGateTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 10, 0, 0);

    private static AppSettings Consented() => new() { MicrosoftConsent = true, DeepSeekConsent = true };

    [Fact]
    public void Text_over_5000_chars_is_blocked()
    {
        Assert.Equal(GateResult.TooLong, TranslationGate.Evaluate(new string('a', 5001), TranslationEngine.Microsoft, Consented(), true, Now, false));
        Assert.Equal(GateResult.Ok, TranslationGate.Evaluate(new string('a', 5000), TranslationEngine.Microsoft, Consented(), true, Now, false));
    }

    [Fact]
    public void Each_provider_needs_its_own_consent_and_revoking_asks_again()
    {
        var s = new AppSettings { MicrosoftConsent = true };
        Assert.Equal(GateResult.Ok, TranslationGate.Evaluate("Hi there.", TranslationEngine.Microsoft, s, true, Now, false));
        Assert.Equal(GateResult.NeedsConsent, TranslationGate.Evaluate("Hi there.", TranslationEngine.DeepSeek, s, true, Now, false));
        s.SetConsent(TranslationEngine.Microsoft, false);
        Assert.Equal(GateResult.NeedsConsent, TranslationGate.Evaluate("Hi there.", TranslationEngine.Microsoft, s, true, Now, false));
    }

    [Fact]
    public void DeepSeek_without_key_is_blocked()
    {
        Assert.Equal(GateResult.MissingKey, TranslationGate.Evaluate("Hi there.", TranslationEngine.DeepSeek, Consented(), false, Now, false));
    }

    [Fact]
    public void Budget_overrun_requires_confirmation_for_DeepSeek_only()
    {
        var s = Consented();
        s.DeepSeekMonthlyBudgetCny = 10m;
        s.AddDeepSeekCost(9.999m, Now);

        Assert.Equal(GateResult.OverBudget, TranslationGate.Evaluate("Hi there.", TranslationEngine.DeepSeek, s, true, Now, false));
        Assert.Equal(GateResult.Ok, TranslationGate.Evaluate("Hi there.", TranslationEngine.DeepSeek, s, true, Now, budgetConfirmed: true));
        Assert.Equal(GateResult.Ok, TranslationGate.Evaluate("Hi there.", TranslationEngine.Microsoft, s, false, Now, false));
    }

    [Fact]
    public void Monthly_spend_resets_in_a_new_month()
    {
        var s = new AppSettings();
        s.AddDeepSeekCost(1.5m, Now);
        s.AddDeepSeekCost(0.5m, Now);
        Assert.Equal(2m, s.DeepSeekSpentThisMonth(Now));
        Assert.Equal(0m, s.DeepSeekSpentThisMonth(Now.AddMonths(1)));
        s.AddDeepSeekCost(0.25m, Now.AddMonths(1));
        Assert.Equal(0.25m, s.DeepSeekSpentThisMonth(Now.AddMonths(1)));
    }
}

public sealed class SecretStoreTests : IDisposable
{
    private const string FakeKey = "sk-test-0000000000000000000000000000";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "MyDictTests-" + Guid.NewGuid().ToString("N"));
    private string KeyPath => Path.Combine(_dir, "deepseek.key");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Missing_file_means_not_configured()
    {
        var store = new SecretStore(KeyPath);
        Assert.False(store.HasKey);
        Assert.Null(store.Load());
    }

    [Fact]
    public void Key_is_encrypted_on_disk_and_round_trips()
    {
        var store = new SecretStore(KeyPath);
        store.Save("  " + FakeKey + " ");

        byte[] raw = File.ReadAllBytes(KeyPath);
        Assert.DoesNotContain("sk-test", Encoding.UTF8.GetString(raw));
        Assert.DoesNotContain("sk-test", Encoding.Unicode.GetString(raw));
        Assert.Equal(FakeKey, store.Load());

        store.Delete();
        Assert.False(store.HasKey);
    }

    [Fact]
    public void Corrupt_file_throws_clear_error_instead_of_returning_null()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(KeyPath, [1, 2, 3, 4]);
        var store = new SecretStore(KeyPath);

        Assert.True(store.HasKey);
        var ex = Assert.Throws<SecretStoreException>(() => store.Load());
        Assert.Contains("无法解密", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sk-short")]
    [InlineData("sk-has space 0000000000000000000")]
    [InlineData("sk-中文00000000000000000000000000")]
    public void Invalid_keys_are_rejected_and_not_written(string key)
    {
        var store = new SecretStore(KeyPath);
        Assert.Throws<SecretStoreException>(() => store.Save(key));
        Assert.False(store.HasKey);
    }

    [Fact]
    public void Log_redactor_removes_keys_and_bearer_tokens()
    {
        string log = LogRedactor.Redact($"Authorization: Bearer {FakeKey}\nkey={FakeKey}, other text");
        Assert.DoesNotContain("0000000000", log);
        Assert.Contains("Bearer [REDACTED]", log);
        Assert.Contains("other text", log);
    }
}
