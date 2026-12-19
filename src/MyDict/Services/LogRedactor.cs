using System.Text.RegularExpressions;

namespace MyDict.Services;

/// <summary>Removes anything that looks like an API key or bearer token before text is written to the log.</summary>
public static partial class LogRedactor
{
    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = BearerRegex().Replace(text, "Bearer [REDACTED]");
        return KeyRegex().Replace(text, "sk-[REDACTED]");
    }

    [GeneratedRegex(@"Bearer\s+[^\s""',;]+", RegexOptions.IgnoreCase)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"\bsk-[A-Za-z0-9_\-]{6,}")]
    private static partial Regex KeyRegex();
}
