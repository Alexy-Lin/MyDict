using System.Text;
using System.Text.RegularExpressions;

namespace MyDict.Models;

public sealed record DefLine(string Pos, string Text)
{
    public bool HasPos => Pos.Length > 0;
}

public sealed record FormItem(string Label, string Word);

/// <summary>Display-ready representation of a lookup result, shared by the main window and the popup.</summary>
public sealed partial class WordView
{
    private static readonly (string Key, string Label)[] FormOrder =
    {
        ("p", "过去式"), ("d", "过去分词"), ("i", "现在分词"), ("3", "第三人称单数"),
        ("s", "复数"), ("r", "比较级"), ("t", "最高级"),
    };

    private static readonly Dictionary<string, string> TagNames = new()
    {
        ["zk"] = "中考", ["gk"] = "高考", ["cet4"] = "四级", ["cet6"] = "六级",
        ["ky"] = "考研", ["toefl"] = "托福", ["ielts"] = "雅思", ["gre"] = "GRE",
    };

    public bool Found { get; private init; }
    public string Word { get; private init; } = "";
    public string Phonetic { get; private init; } = "";
    public bool HasPhonetic => Phonetic.Length > 0;
    public string Stars { get; private init; } = "";
    public bool HasStars => Stars.Length > 0;
    public string Note { get; private init; } = "";
    public bool HasNote => Note.Length > 0;
    public IReadOnlyList<DefLine> Definitions { get; private init; } = Array.Empty<DefLine>();
    public string LemmaWord { get; private init; } = "";
    public bool HasLemma => LemmaWord.Length > 0;
    public IReadOnlyList<DefLine> LemmaDefinitions { get; private init; } = Array.Empty<DefLine>();
    public IReadOnlyList<FormItem> Forms { get; private init; } = Array.Empty<FormItem>();
    public bool HasForms => Forms.Count > 0;
    public IReadOnlyList<string> Tags { get; private init; } = Array.Empty<string>();
    public bool HasTags => Tags.Count > 0;
    public string MessageTitle { get; private init; } = "";
    public string MessageText { get; private init; } = "";
    public bool HasMessageText => MessageText.Length > 0;
    /// <summary>"Did you mean" words for a misspelled query.</summary>
    public IReadOnlyList<string> DidYouMean { get; private init; } = Array.Empty<string>();
    public bool HasDidYouMean => DidYouMean.Count > 0;
    /// <summary>English words found for a Chinese query.</summary>
    public IReadOnlyList<Suggestion> ReverseItems { get; private init; } = Array.Empty<Suggestion>();
    public bool HasReverseItems => ReverseItems.Count > 0;

    public static WordView Message(string title, string text) => new() { MessageTitle = title, MessageText = text };

    public static WordView FromReverse(string query, IReadOnlyList<Suggestion> items) => items.Count == 0
        ? Message($"未找到“{query}”对应的英文", "换个说法试试，比如用更常见或更短的词。")
        : new WordView { MessageTitle = $"“{query}”的英文", ReverseItems = items };

    public static WordView From(LookupResult r)
    {
        if (r.Entry is not { } e)
        {
            var dym = r.DidYouMean ?? Array.Empty<string>();
            return new WordView
            {
                MessageTitle = $"未找到“{r.Query}”",
                MessageText = dym.Count > 0 ? "你是不是要找：" : "词典中没有这个词，请检查拼写。",
                DidYouMean = dym,
            };
        }

        var tags = new List<string>();
        if (!string.IsNullOrEmpty(e.Tag))
            foreach (string t in e.Tag.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (TagNames.TryGetValue(t, out string? name)) tags.Add(name);
        if (e.Oxford > 0) tags.Add("牛津核心词");

        var exchange = e.ParseExchange().ToList();
        var forms = new List<FormItem>();
        foreach (var (key, label) in FormOrder)
            foreach (var kv in exchange.Where(x => x.Key == key && !x.Value.Equals(e.Word, StringComparison.OrdinalIgnoreCase)))
                forms.Add(new FormItem(label, kv.Value));

        var lemma = r.LemmaEntry;
        return new WordView
        {
            Found = true,
            Word = e.Word,
            Phonetic = string.IsNullOrWhiteSpace(e.Phonetic) ? "" : $"/{FormatPhonetic(e.Phonetic)}/",
            Stars = e.Collins is > 0 and <= 5 ? new string('★', e.Collins.Value) : "",
            Note = r.Note ?? "",
            Definitions = ParseDefinitions(e.Translation),
            LemmaWord = lemma?.Word ?? "",
            LemmaDefinitions = lemma == null ? Array.Empty<DefLine>() : ParseDefinitions(lemma.Translation).Take(3).ToList(),
            Forms = forms,
            Tags = tags,
        };
    }

    // ECDICT writes primary/secondary stress as ' and , ; show the proper IPA marks.
    private static string FormatPhonetic(string p) => p.Trim().Replace('\'', 'ˈ').Replace(',', 'ˌ');

    public static IReadOnlyList<DefLine> ParseDefinitions(string? translation)
    {
        if (string.IsNullOrWhiteSpace(translation)) return Array.Empty<DefLine>();
        var list = new List<DefLine>();
        var generalItems = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in translation.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = PosRegex().Match(raw);
            if (!m.Success)
            {
                list.Add(new DefLine("", raw));
                foreach (string item in SplitItems(raw)) generalItems.Add(item);
                continue;
            }
            string pos = m.Groups[1].Value.Trim();
            string text = m.Groups[2].Value.Trim();
            if (pos.StartsWith('['))
            {
                // ECDICT domain tags such as "[法]" (law) often just repeat the general meanings.
                if (text.Length > 0 && SplitItems(text).All(generalItems.Contains)) continue;
                string tag = pos.Trim('[', ']').Trim();
                pos = DomainNames.TryGetValue(tag, out string? full) ? full : tag;
            }
            else
            {
                pos = pos switch { "a." or "s." => "adj.", "ad." => "adv.", _ => pos };
                foreach (string item in SplitItems(text)) generalItems.Add(item);
            }
            list.Add(text.Length == 0 ? new DefLine("", raw) : new DefLine(pos, text));
        }
        return list;
    }

    private static IEnumerable<string> SplitItems(string text) =>
        text.Split(new[] { ',', '，', ';', '；', '、' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static readonly Dictionary<string, string> DomainNames = new()
    {
        ["医"] = "医学", ["化"] = "化学", ["计"] = "计算机", ["经"] = "经济", ["法"] = "法律", ["电"] = "电学",
        ["机"] = "机械", ["建"] = "建筑", ["动"] = "动物", ["植"] = "植物", ["矿"] = "矿物", ["拉"] = "拉丁语",
        ["生"] = "生物", ["美"] = "美式", ["英"] = "英式", ["药"] = "药学", ["气"] = "气象", ["天"] = "天文",
        ["解"] = "解剖", ["数"] = "数学", ["物"] = "物理", ["商"] = "商业", ["冶"] = "冶金", ["纺"] = "纺织",
        ["俚"] = "俚语", ["美俚"] = "美式俚语", ["古"] = "古语", ["宗"] = "宗教", ["军"] = "军事", ["农"] = "农业",
        ["哲"] = "哲学", ["语"] = "语言学", ["史"] = "历史", ["音"] = "音乐", ["体"] = "体育", ["地"] = "地理",
        ["无"] = "无线电", ["核"] = "核物理", ["航"] = "航空", ["海"] = "航海", ["自"] = "自动化", ["统"] = "统计",
        ["德"] = "德语", ["法语"] = "法语", ["意"] = "意大利语", ["西"] = "西班牙语", ["日"] = "日语", ["苏"] = "苏格兰",
    };

    public string ToPlainText()
    {
        if (!Found) return MessageTitle;
        var sb = new StringBuilder(Word);
        if (HasPhonetic) sb.Append(' ').Append(Phonetic);
        foreach (var d in Definitions)
            sb.AppendLine().Append(d.HasPos ? $"{d.Pos} {d.Text}" : d.Text);
        return sb.ToString();
    }

    [GeneratedRegex(@"^((?:[a-z]{1,5}\.\s*)+|\[[^\]]{1,8}\])\s*(.*)$")]
    private static partial Regex PosRegex();
}
