namespace MyDict.Services.Translation;

public enum SelectionKind
{
    /// <summary>No letters or Chinese characters (numbers, symbols, whitespace).</summary>
    NotText,
    /// <summary>An English word or short phrase (≤ 3 words): local dictionary.</summary>
    EnglishTerm,
    /// <summary>A short Chinese word without punctuation: local reverse lookup.</summary>
    ChineseTerm,
    /// <summary>A sentence or paragraph: full-text translation.</summary>
    FullText,
}

/// <summary>Decides how selected text is handled and which way it should be translated.</summary>
public static class TextRouter
{
    public const int MaxChineseTermLength = 6;

    public static SelectionKind Classify(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return SelectionKind.NotText;
        string t = text.Trim();
        if (!t.Any(c => char.IsLetter(c))) return SelectionKind.NotText;
        if (DictionaryService.LooksLikeEnglishTerm(t)) return SelectionKind.EnglishTerm;
        if (IsChineseTerm(t)) return SelectionKind.ChineseTerm;
        return SelectionKind.FullText;
    }

    /// <summary>True for a multi-word English term, which falls back to translation when the dictionary has no entry.</summary>
    public static bool IsPhrase(string text) =>
        text.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length > 1;

    private static bool IsChineseTerm(string t)
    {
        // Quotes or a full stop around a selected word are fine; punctuation inside means a sentence.
        int start = 0, end = t.Length;
        while (start < end && IsEdgeNoise(t[start])) start++;
        while (end > start && IsEdgeNoise(t[end - 1])) end--;
        int len = end - start;
        if (len == 0 || len > MaxChineseTermLength) return false;
        for (int i = start; i < end; i++)
            if (t[i] is not (>= '\u3400' and <= '\u9FFF')) return false;
        return true;
    }

    private static bool IsEdgeNoise(char c) => char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c);

    public static bool IsCjk(char c) => c is >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF';

    /// <summary>Source and target language codes. Auto: mostly Chinese → English, otherwise → Simplified Chinese.</summary>
    public static (string From, string To) ResolveLanguages(string text, TranslationDirection direction) => direction switch
    {
        TranslationDirection.EnToZh => ("en", "zh-Hans"),
        TranslationDirection.ZhToEn => ("zh-Hans", "en"),
        _ => IsMostlyChinese(text) ? ("zh-Hans", "en") : ("en", "zh-Hans"),
    };

    public static bool IsMostlyChinese(string text)
    {
        int cjk = 0, latin = 0;
        foreach (char c in text)
        {
            if (IsCjk(c)) cjk++;
            else if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z') latin++;
        }
        // A Chinese character carries roughly as much as a short English word.
        return cjk > 0 && cjk * 4 >= latin;
    }
}
