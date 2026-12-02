namespace MyDict.Models;

public sealed record WordEntry(
    string Word,
    string? Phonetic,
    string? Translation,
    string? Exchange,
    string? Tag,
    int? Collins,
    int? Oxford)
{
    /// <summary>The base form recorded in ECDICT's exchange field ("0:run"), if this word is an inflection.</summary>
    public string? Lemma => ParseExchange().FirstOrDefault(x => x.Key == "0").Value;

    public IEnumerable<KeyValuePair<string, string>> ParseExchange()
    {
        if (string.IsNullOrEmpty(Exchange)) yield break;
        foreach (string part in Exchange.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            int i = part.IndexOf(':');
            if (i <= 0 || i == part.Length - 1) continue;
            yield return new(part[..i], part[(i + 1)..]);
        }
    }
}

public sealed record LookupResult(string Query, WordEntry? Entry, WordEntry? LemmaEntry, string? Note,
    IReadOnlyList<string>? DidYouMean = null)
{
    public bool Found => Entry != null;
}

public sealed record Suggestion(string Word, string Brief);
