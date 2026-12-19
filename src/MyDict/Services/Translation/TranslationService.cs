namespace MyDict.Services.Translation;

public enum GateResult
{
    Ok,
    Empty,
    TooLong,
    /// <summary>DeepSeek selected but no key saved.</summary>
    MissingKey,
    /// <summary>The user has not (or no longer) agreed to send text to this provider.</summary>
    NeedsConsent,
    /// <summary>This DeepSeek call could push the month's estimated spend over the budget.</summary>
    OverBudget,
}

/// <summary>
/// Checks run before any network request. A request may only be sent when this returns <see cref="GateResult.Ok"/>.
/// </summary>
public static class TranslationGate
{
    public const int MaxChars = 5000;

    public static GateResult Evaluate(string? text, TranslationEngine engine, AppSettings settings, bool hasKey,
        DateTime now, bool budgetConfirmed)
    {
        string t = text?.Trim() ?? "";
        if (t.Length == 0) return GateResult.Empty;
        if (t.Length > MaxChars) return GateResult.TooLong;
        if (engine == TranslationEngine.DeepSeek && !hasKey) return GateResult.MissingKey;
        if (!settings.HasConsent(engine)) return GateResult.NeedsConsent;
        if (engine == TranslationEngine.DeepSeek && !budgetConfirmed && WouldExceedBudget(t, settings, now))
            return GateResult.OverBudget;
        return GateResult.Ok;
    }

    public static bool WouldExceedBudget(string text, AppSettings settings, DateTime now) =>
        settings.DeepSeekSpentThisMonth(now) + DeepSeekPricing.UpperBound(text) > settings.DeepSeekMonthlyBudgetCny;
}

/// <summary>Sends text to exactly the engine requested. There is no automatic fallback between engines.</summary>
public sealed class TranslationService(ITranslator microsoft, ITranslator deepSeek)
{
    public async Task<TranslationResult> TranslateAsync(string text, TranslationEngine engine,
        TranslationDirection direction, CancellationToken ct)
    {
        string t = text.Trim();
        if (t.Length == 0) throw new TranslationException("没有要翻译的文字。");
        if (t.Length > TranslationGate.MaxChars)
            throw new TranslationException($"文字过长（{t.Length} 字），单次最多 {TranslationGate.MaxChars} 字。");

        var (from, to) = TextRouter.ResolveLanguages(t, direction);
        if (engine == TranslationEngine.DeepSeek)
        {
            var r = await deepSeek.TranslateAsync(t, from, to, ct).ConfigureAwait(false);
            // Without usage data, count the worst case so the budget is never under-estimated.
            return r.EstimatedCostCny == null ? r with { EstimatedCostCny = DeepSeekPricing.UpperBound(t) } : r;
        }
        // Let Microsoft detect the source language itself in auto mode.
        return await microsoft.TranslateAsync(t, direction == TranslationDirection.Auto ? "" : from, to, ct).ConfigureAwait(false);
    }
}
