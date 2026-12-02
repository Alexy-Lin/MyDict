using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using MyDict.Models;

namespace MyDict.Services;

public sealed partial class DictionaryService : IDisposable
{
    private const string Columns = "word,phonetic,translation,exchange,tag,collins,oxford";
    private readonly SqliteConnection _conn;
    private readonly object _lock = new();
    private readonly Lazy<(string Word, int Weight)[]> _lexicon;

    public DictionaryService(string dbPath)
    {
        var csb = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly };
        _conn = new SqliteConnection(csb.ToString());
        _conn.Open();
        _lexicon = new Lazy<(string, int)[]>(LoadLexicon, LazyThreadSafetyMode.PublicationOnly);
    }

    public int Count()
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM dict";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    /// <summary>Exact (case-insensitive) lookup.</summary>
    public WordEntry? Get(string word)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT {Columns} FROM dict WHERE word = $w LIMIT 1";
            cmd.Parameters.AddWithValue("$w", word);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new WordEntry(
                r.GetString(0),
                r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetInt32(5),
                r.IsDBNull(6) ? null : r.GetInt32(6));
        }
    }

    /// <summary>Looks up free text (typed, selected or copied), trying spelling variants and base forms.</summary>
    public LookupResult? Lookup(string? raw)
    {
        string? q = Normalize(raw);
        if (q == null) return null;

        foreach (string candidate in Variants(q))
        {
            var e = Get(candidate);
            if (e != null) return Build(q, e, null);
        }
        foreach (string stem in Stems(q.ToLowerInvariant()))
        {
            var e = Get(stem);
            if (e != null) return Build(q, e, $"{q} → {e.Word}");
        }
        return new LookupResult(q, null, null, null, SpellSuggest(q));
    }

    private LookupResult Build(string query, WordEntry entry, string? note)
    {
        WordEntry? lemma = null;
        string? lemmaWord = entry.Lemma;
        if (!string.IsNullOrEmpty(lemmaWord) && !lemmaWord.Equals(entry.Word, StringComparison.OrdinalIgnoreCase))
            lemma = Get(lemmaWord);
        return new LookupResult(query, entry, lemma, note);
    }

    public IReadOnlyList<Suggestion> Suggest(string prefix, int limit = 8)
    {
        prefix = WhitespaceRegex().Replace(prefix.TrimStart(), " ");
        if (prefix.Length == 0) return Array.Empty<Suggestion>();
        var list = new List<Suggestion>();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            // Range scan on the NOCASE primary key; most frequent words first.
            cmd.CommandText = """
                SELECT word, translation FROM dict
                WHERE word >= $lo AND word < $hi
                ORDER BY rank IS NULL, rank, length(word)
                LIMIT $n
                """;
            cmd.Parameters.AddWithValue("$lo", prefix);
            cmd.Parameters.AddWithValue("$hi", prefix + "\U0010FFFF");
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string brief = r.IsDBNull(1) ? "" : r.GetString(1).Split('\n')[0];
                list.Add(new Suggestion(r.GetString(0), brief));
            }
        }
        return list;
    }

    /// <summary>Common single words (lowercase) with a frequency weight, used for spelling suggestions.</summary>
    private (string Word, int Weight)[] Lexicon => _lexicon.Value;

    private (string Word, int Weight)[] LoadLexicon()
    {
        var list = new List<(string, int)>(64_000);
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT word, rank FROM dict
                WHERE rank IS NOT NULL OR collins IS NOT NULL OR oxford IS NOT NULL OR tag IS NOT NULL
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string w = r.GetString(0);
                if (w.Length < 2 || !w.All(c => c is >= 'a' and <= 'z')) continue;
                list.Add((w, r.IsDBNull(1) ? 30000 : r.GetInt32(1)));
            }
        }
        return list.ToArray();
    }

    /// <summary>Loads the spelling lexicon ahead of time so the first misspelling is answered instantly.</summary>
    public void WarmUp() => _ = Lexicon;

    /// <summary>Suggests likely intended words for a misspelled single word ("recieve" → "receive").</summary>
    public IReadOnlyList<string> SpellSuggest(string query, int limit = 5)
    {
        string q = query.Trim().ToLowerInvariant();
        if (q.Length < 3 || q.Length > 30 || !q.All(c => c is >= 'a' and <= 'z')) return Array.Empty<string>();
        int maxDist = q.Length <= 4 ? 1 : 2;
        var hits = new List<(string Word, int Dist, int Weight)>();
        foreach (var (word, weight) in Lexicon)
        {
            if (Math.Abs(word.Length - q.Length) > maxDist) continue;
            int d = EditDistance(q, word, maxDist);
            if (d > 0 && d <= maxDist) hits.Add((word, d, weight));
        }
        return hits
            .OrderBy(h => h.Dist)
            .ThenBy(h => h.Word[0] == q[0] ? 0 : 1)
            .ThenBy(h => h.Weight)
            .Take(limit)
            .Select(h => h.Word)
            .ToList();
    }

    /// <summary>Optimal string alignment distance (adjacent swaps count as 1); returns max+1 once it exceeds max.</summary>
    internal static int EditDistance(string a, string b, int max)
    {
        int n = a.Length, m = b.Length;
        var prev2 = new int[m + 1];
        var prev = new int[m + 1];
        var cur = new int[m + 1];
        for (int j = 0; j <= m; j++) prev[j] = j;
        for (int i = 1; i <= n; i++)
        {
            cur[0] = i;
            int rowMin = cur[0];
            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int v = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    v = Math.Min(v, prev2[j - 2] + 1);
                cur[j] = v;
                if (v < rowMin) rowMin = v;
            }
            if (rowMin > max) return max + 1;
            (prev2, prev, cur) = (prev, cur, prev2);
        }
        return Math.Min(prev[m], max + 1);
    }

    /// <summary>True if the text contains Chinese characters.</summary>
    public static bool ContainsChinese(string? text) =>
        !string.IsNullOrEmpty(text) && text.Any(c => c is >= '\u3400' and <= '\u9FFF');

    /// <summary>Cleans up a Chinese query; returns null if it is not a short Chinese term.</summary>
    public static string? NormalizeChinese(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = new(raw.Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c) && !char.IsSymbol(c)).ToArray());
        if (s.Length == 0 || s.Length > 10 || !s.All(c => c is >= '\u3400' and <= '\u9FFF')) return null;
        return s;
    }

    /// <summary>Chinese → English: exact meaning matches first, then meanings starting with the query.</summary>
    public IReadOnlyList<Suggestion> ReverseLookup(string? text, int limit = 20)
    {
        string? q = NormalizeChinese(text);
        if (q == null) return Array.Empty<Suggestion>();
        var list = new List<Suggestion>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT z.word, d.translation FROM zh z JOIN dict d ON d.word = z.word
                WHERE z.term = $q ORDER BY z.weight LIMIT $n
                """;
            cmd.Parameters.AddWithValue("$q", q);
            cmd.Parameters.AddWithValue("$n", limit);
            Read(cmd);
            if (list.Count < limit)
            {
                cmd.CommandText = """
                    SELECT z.word, d.translation FROM zh z JOIN dict d ON d.word = z.word
                    WHERE z.term > $q AND z.term < $hi ORDER BY z.weight LIMIT $n
                    """;
                cmd.Parameters.AddWithValue("$hi", q + "\U0010FFFF");
                cmd.Parameters["$n"].Value = limit * 3;
                Read(cmd);
            }
        }
        return list;

        void Read(SqliteCommand cmd)
        {
            using var r = cmd.ExecuteReader();
            while (r.Read() && list.Count < limit)
            {
                string word = r.GetString(0);
                if (!seen.Add(word)) continue;
                list.Add(new Suggestion(word, BriefFor(r.IsDBNull(1) ? "" : r.GetString(1), q)));
            }
        }
    }

    // Shows the definition line that mentions the query, falling back to the first line.
    private static string BriefFor(string translation, string query)
    {
        var lines = translation.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0) return "";
        return lines.FirstOrDefault(l => l.Contains(query, StringComparison.Ordinal) && !l.StartsWith('[')) ?? lines[0];
    }

    /// <summary>Cleans up raw text; returns null if it does not look like English.</summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            sb.Append(c switch
            {
                '\u2019' or '\u2018' or '\u02BC' => '\'',
                '\u2010' or '\u2011' or '\u2012' or '\u2013' => '-',
                '\u00A0' => ' ',
                _ => c,
            });
        }
        string s = WhitespaceRegex().Replace(sb.ToString(), " ");
        int start = 0, end = s.Length - 1;
        while (start <= end && !char.IsLetterOrDigit(s[start])) start++;
        while (end >= start && !char.IsLetterOrDigit(s[end])) end--;
        if (start > end) return null;
        s = s[start..(end + 1)];
        if (s.Length > 64) return null;
        bool hasLatin = false;
        foreach (char c in s)
        {
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z') hasLatin = true;
            else if (c >= '\u2E80') return null; // CJK and other non-Latin scripts
        }
        return hasLatin ? s : null;
    }

    /// <summary>True for short English words/phrases (used to filter clipboard monitoring).</summary>
    public static bool LooksLikeEnglishTerm(string text, int maxWords = 3)
    {
        string t = text.Trim();
        if (t.Length == 0 || t.Length > 48 || t.Contains('\n')) return false;
        string? n = Normalize(t);
        if (n == null) return false;
        return EnglishTermRegex().IsMatch(n) && n.Split(' ').Length <= maxWords;
    }

    private static IEnumerable<string> Variants(string q)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> Raw()
        {
            yield return q;
            if (q.EndsWith("'s", StringComparison.OrdinalIgnoreCase)) yield return q[..^2];
            if (q.EndsWith("s'", StringComparison.OrdinalIgnoreCase)) yield return q[..^1];
            if (q.Contains('-'))
            {
                yield return q.Replace('-', ' ');
                yield return q.Replace("-", "");
            }
            if (q.Contains(' '))
            {
                yield return q.Replace(' ', '-');
                yield return q.Replace(" ", "");
            }
        }
        foreach (string v in Raw())
            if (v.Length > 0 && seen.Add(v)) yield return v;
    }

    private static IEnumerable<string> Stems(string w)
    {
        if (w.Contains(' ') || w.Length < 4) yield break;
        static bool IsVowel(char c) => "aeiou".Contains(c);
        static bool DoubledEnd(string s) => s.Length >= 3 && s[^1] == s[^2] && !IsVowel(s[^1]);

        if (w.EndsWith("ies") || w.EndsWith("ied")) yield return w[..^3] + "y";
        if (w.EndsWith("ier")) yield return w[..^3] + "y";
        if (w.EndsWith("iest")) yield return w[..^4] + "y";
        if (w.EndsWith("ves"))
        {
            yield return w[..^3] + "f";
            yield return w[..^3] + "fe";
        }
        if (w.EndsWith("es")) yield return w[..^2];
        if (w.EndsWith("s") && !w.EndsWith("ss")) yield return w[..^1];
        foreach (string suffix in new[] { "ed", "er", "ing", "est" })
        {
            if (!w.EndsWith(suffix)) continue;
            string b = w[..^suffix.Length];
            if (b.Length < 2) continue;
            yield return b;
            yield return b + "e";
            if (DoubledEnd(b)) yield return b[..^1];
        }
        if (w.EndsWith("ly")) yield return w[..^2];
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z'\-\.]*( [A-Za-z][A-Za-z'\-\.]*)*$")]
    private static partial Regex EnglishTermRegex();

    public void Dispose() => _conn.Dispose();
}
