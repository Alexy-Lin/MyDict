namespace MyDict.Services.Translation;

public enum TranslationEngine { Microsoft, DeepSeek }

public enum TranslationDirection { Auto, EnToZh, ZhToEn }

public sealed record TokenUsage(int PromptTokens, int CompletionTokens, int CacheHitTokens, int CacheMissTokens);

public sealed record TranslationResult(
    string Text,
    TranslationEngine Engine,
    string From,
    string To,
    TokenUsage? Usage = null,
    decimal? EstimatedCostCny = null,
    bool Truncated = false);

/// <summary>A failure whose message is safe to show to the user and to write to the log (never contains secrets).</summary>
public sealed class TranslationException(string message, Exception? inner = null) : Exception(message, inner);

public interface ITranslator
{
    TranslationEngine Engine { get; }

    /// <param name="from">Source language code ("en", "zh-Hans") or "" to auto-detect.</param>
    /// <param name="to">Target language code ("en" or "zh-Hans").</param>
    Task<TranslationResult> TranslateAsync(string text, string from, string to, CancellationToken ct);
}

public static class EngineInfo
{
    public static string DisplayName(TranslationEngine engine) => engine switch
    {
        TranslationEngine.DeepSeek => "DeepSeek AI（付费）",
        _ => "微软免费翻译",
    };

    /// <summary>Who receives the text, shown in the consent prompt and settings.</summary>
    public static string Recipient(TranslationEngine engine) => engine switch
    {
        TranslationEngine.DeepSeek => "DeepSeek（深度求索）的服务器 api.deepseek.com",
        _ => "微软 Microsoft 的服务器 edge.microsoft.com（Edge 浏览器网页翻译使用的内部接口）",
    };
}
