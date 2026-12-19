namespace MyDict.Services.Translation;

/// <summary>
/// Cost estimate for deepseek-flash in CNY, from DeepSeek's published prices (Dec 2026).
/// These are estimates only; the DeepSeek bill is authoritative.
/// </summary>
public static class DeepSeekPricing
{
    /// <summary>¥ per 1M input tokens (cache miss) during peak hours.</summary>
    public const decimal InputPeakPerMillion = 2m;
    /// <summary>¥ per 1M output tokens during peak hours.</summary>
    public const decimal OutputPeakPerMillion = 8m;
    /// <summary>Off-peak prices are half of peak prices.</summary>
    public const decimal OffPeakFactor = 0.5m;

    public const string PricingUrl = "https://api-docs.deepseek.com/zh-cn/quick_start/pricing";

    /// <summary>
    /// Peak hours: 01:00–04:00 and 06:00–10:00 UTC (09–12 and 14–18 Beijing time), Monday–Friday.
    /// Chinese public holidays are off-peak but are not detected here, so the estimate errs on the high side.
    /// </summary>
    public static bool IsPeak(DateTimeOffset time)
    {
        var utc = time.UtcDateTime;
        if (utc.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return false;
        return utc.Hour is >= 1 and < 4 or >= 6 and < 10;
    }

    /// <summary>
    /// Estimated cost of a finished call. Cache-hit input tokens are counted at the cache-miss price,
    /// so the estimate is never lower than the real charge.
    /// </summary>
    public static decimal Estimate(TokenUsage usage, DateTimeOffset time)
    {
        decimal factor = IsPeak(time) ? 1m : OffPeakFactor;
        decimal input = usage.PromptTokens * InputPeakPerMillion * factor;
        decimal output = usage.CompletionTokens * OutputPeakPerMillion * factor;
        return (input + output) / 1_000_000m;
    }

    /// <summary>Output token limit sent with each request; also bounds the worst-case cost.</summary>
    public static int MaxOutputTokens(string text) => Math.Clamp(text.Length * 2 + 200, 512, 8192);

    /// <summary>Worst-case cost before sending: generous input estimate plus the full output limit at peak price.</summary>
    public static decimal UpperBound(string text)
    {
        int input = text.Length + 200; // one token per character is generous for both English and Chinese
        return (input * InputPeakPerMillion + MaxOutputTokens(text) * OutputPeakPerMillion) / 1_000_000m;
    }
}
