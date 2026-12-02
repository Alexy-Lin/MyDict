// Converts ECDICT's ecdict.csv into a compact SQLite database used by MyDict.
// Usage: DictBuilder <ecdict.csv> <output.db>
using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;

if (args.Length < 2)
{
    Console.WriteLine("Usage: DictBuilder <ecdict.csv> <output.db>");
    return 1;
}

string csvPath = args[0];
string dbPath = args[1];
if (File.Exists(dbPath)) File.Delete(dbPath);
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dbPath))!);

var sw = Stopwatch.StartNew();
using var conn = new SqliteConnection($"Data Source={dbPath}");
conn.Open();
Exec(conn, "PRAGMA journal_mode=OFF; PRAGMA synchronous=OFF; PRAGMA page_size=4096;");
Exec(conn, """
    CREATE TABLE dict(
        word TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
        phonetic TEXT,
        translation TEXT,
        exchange TEXT,
        tag TEXT,
        collins INTEGER,
        oxford INTEGER,
        rank INTEGER
    ) WITHOUT ROWID;
    """);

int total = 0, kept = 0;
// Chinese term -> English word reverse index, (term, word) -> best weight (lower = better).
var reverse = new Dictionary<(string Term, string Word), int>();
using (var tx = conn.BeginTransaction())
using (var cmd = conn.CreateCommand())
{
    cmd.Transaction = tx;
    // ECDICT words are unique case-insensitively; OR IGNORE just guards against future data changes.
    cmd.CommandText = "INSERT OR IGNORE INTO dict(word,phonetic,translation,exchange,tag,collins,oxford,rank) VALUES($w,$p,$t,$e,$g,$c,$o,$r)";
    var pW = cmd.Parameters.Add("$w", SqliteType.Text);
    var pP = cmd.Parameters.Add("$p", SqliteType.Text);
    var pT = cmd.Parameters.Add("$t", SqliteType.Text);
    var pE = cmd.Parameters.Add("$e", SqliteType.Text);
    var pG = cmd.Parameters.Add("$g", SqliteType.Text);
    var pC = cmd.Parameters.Add("$c", SqliteType.Integer);
    var pO = cmd.Parameters.Add("$o", SqliteType.Integer);
    var pR = cmd.Parameters.Add("$r", SqliteType.Integer);

    using var reader = new StreamReader(csvPath, Encoding.UTF8);
    string[]? header = ReadRecord(reader) ?? throw new InvalidDataException("Empty CSV");
    var idx = header.Select((h, i) => (h, i)).ToDictionary(x => x.h, x => x.i);
    int iWord = idx["word"], iPh = idx["phonetic"], iTr = idx["translation"], iEx = idx["exchange"],
        iTag = idx["tag"], iCol = idx["collins"], iOx = idx["oxford"], iBnc = idx["bnc"], iFrq = idx["frq"];

    string[]? rec;
    while ((rec = ReadRecord(reader)) != null)
    {
        total++;
        if (rec.Length < header.Length) continue;
        string word = rec[iWord].Trim();
        if (word.Length == 0) continue;
        string translation = rec[iTr].Replace("\\n", "\n").Replace("\\r", "").Trim();
        string exchange = rec[iEx].Trim();
        // Skip entries that have neither a Chinese translation nor a lemma to fall back to.
        if (translation.Length == 0 && !exchange.Contains("0:")) continue;

        pW.Value = word;
        pP.Value = NullIfEmpty(rec[iPh].Replace('\u04D9', '\u0259').Trim());
        pT.Value = NullIfEmpty(translation);
        pE.Value = NullIfEmpty(exchange);
        pG.Value = NullIfEmpty(rec[iTag].Trim());
        pC.Value = ParseInt(rec[iCol]) is int c and > 0 ? c : DBNull.Value;
        pO.Value = ParseInt(rec[iOx]) is int o and > 0 ? o : DBNull.Value;
        int bnc = ParseInt(rec[iBnc]) ?? 0, frq = ParseInt(rec[iFrq]) ?? 0;
        // Frequency rank (lower = more common); NULL when unknown to save space.
        int? rank = bnc > 0 || frq > 0 ? new[] { bnc, frq }.Where(v => v > 0).Min() : null;
        pR.Value = rank.HasValue ? rank.Value : DBNull.Value;
        cmd.ExecuteNonQuery();
        AddReverse(reverse, word, translation, rank, pC.Value is int || pO.Value is int || pG.Value is string, exchange.Contains("0:"));
        kept++;
        if (kept % 100_000 == 0) Console.WriteLine($"  {kept:N0} entries...");
    }
    tx.Commit();
}

Console.WriteLine($"Writing {reverse.Count:N0} reverse-index rows...");
Exec(conn, """
    CREATE TABLE zh(
        term TEXT NOT NULL,
        weight INTEGER NOT NULL,
        word TEXT NOT NULL,
        PRIMARY KEY(term, weight, word)
    ) WITHOUT ROWID;
    """);
using (var tx = conn.BeginTransaction())
using (var cmd = conn.CreateCommand())
{
    cmd.Transaction = tx;
    cmd.CommandText = "INSERT INTO zh(term,weight,word) VALUES($t,$g,$w)";
    var pT = cmd.Parameters.Add("$t", SqliteType.Text);
    var pG = cmd.Parameters.Add("$g", SqliteType.Integer);
    var pW = cmd.Parameters.Add("$w", SqliteType.Text);
    foreach (var ((term, word), weight) in reverse)
    {
        pT.Value = term;
        pG.Value = weight;
        pW.Value = word;
        cmd.ExecuteNonQuery();
    }
    tx.Commit();
}

Console.WriteLine("Compacting...");
Exec(conn, "VACUUM;");
conn.Close();
SqliteConnection.ClearAllPools();

Console.WriteLine($"Done: read {total:N0}, kept {kept:N0}, size {new FileInfo(dbPath).Length / 1024.0 / 1024.0:F1} MB, {sw.Elapsed.TotalSeconds:F0}s");
return 0;

static void Exec(SqliteConnection c, string sql)
{
    using var cmd = c.CreateCommand();
    cmd.CommandText = sql;
    cmd.ExecuteNonQuery();
}

static object NullIfEmpty(string s) => s.Length == 0 ? DBNull.Value : s;

// Indexes the Chinese meanings of common words and short lowercase phrases so users can search in Chinese.
static void AddReverse(Dictionary<(string, string), int> index, string word, string translation, int? rank, bool notable, bool inflected)
{
    if (translation.Length == 0) return;
    if (!System.Text.RegularExpressions.Regex.IsMatch(word, @"^[A-Za-z][A-Za-z' \-\.]*$")) return;
    bool phrase = word.Contains(' ');
    int baseWeight;
    if (rank.HasValue) baseWeight = rank.Value;
    else if (notable) baseWeight = 30000;
    else if (phrase && word.Split(' ').Length <= 3 && word == word.ToLowerInvariant()) baseWeight = 50000;
    else return;
    if (inflected) baseWeight += 20000; // prefer "study" over "studies"
    var lines = translation.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    // Domain-specific lines ("[医] ...") are only used when the word has no general meaning.
    var general = lines.Where(l => !l.StartsWith('[')).ToArray();
    if (general.Length == 0) general = lines.Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"^\[[^\]]*\]\s*", "")).ToArray();

    int pos = 0;
    foreach (string line in general)
    {
        string body = System.Text.RegularExpressions.Regex.Replace(line, @"^(?:[a-z]{1,5}\.\s*)+", "");
        foreach (string piece in body.Split(',', '，', ';', '；', '、'))
        {
            string term = System.Text.RegularExpressions.Regex.Replace(piece, @"[（(<\[【].*?[）)>\]】]", "").Trim();
            if (term.Length is 0 or > 10 || !term.All(c => c is >= '\u3400' and <= '\u9FFF')) continue;
            int weight = baseWeight + Math.Min(pos, 10) * 2000;
            Add(term, weight);
            if (term.Length >= 3 && term.EndsWith('的')) Add(term[..^1], weight + 1000);
            pos++;
        }
    }

    void Add(string term, int weight)
    {
        var key = (term, word);
        if (!index.TryGetValue(key, out int old) || weight < old) index[key] = weight;
    }
}

static int? ParseInt(string s) => int.TryParse(s.Trim(), out int v) ? v : null;

// Minimal RFC 4180 CSV record reader (quoted fields may contain commas, quotes and newlines).
static string[]? ReadRecord(TextReader r)
{
    if (r.Peek() == -1) return null;
    var fields = new List<string>();
    var sb = new StringBuilder();
    bool inQuotes = false;
    while (true)
    {
        int ch = r.Read();
        if (ch == -1)
        {
            fields.Add(sb.ToString());
            return fields.ToArray();
        }
        char c = (char)ch;
        if (inQuotes)
        {
            if (c == '"')
            {
                if (r.Peek() == '"') { r.Read(); sb.Append('"'); }
                else inQuotes = false;
            }
            else sb.Append(c);
        }
        else if (c == '"') inQuotes = true;
        else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
        else if (c == '\r') { }
        else if (c == '\n')
        {
            fields.Add(sb.ToString());
            return fields.ToArray();
        }
        else sb.Append(c);
    }
}
