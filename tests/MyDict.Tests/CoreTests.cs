using System.IO;
using MyDict.Models;
using MyDict.Services;
using static MyDict.Native.NativeMethods;

namespace MyDict.Tests;

public sealed class DictionaryFixture : IDisposable
{
    public DictionaryService Dict { get; }

    public DictionaryFixture()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Data", "dict.db");
        if (!File.Exists(path))
            path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\..\src\MyDict\Data\dict.db"));
        Dict = new DictionaryService(path);
    }

    public void Dispose() => Dict.Dispose();
}

public class DictionaryTests(DictionaryFixture fx) : IClassFixture<DictionaryFixture>
{
    [Theory]
    [InlineData("hello", "hello")]
    [InlineData("  Hello. ", "hello")]
    [InlineData("“abandon”", "abandon")]
    [InlineData("knives", "knife")]
    [InlineData("studies", "study")]
    [InlineData("stopped", "stop")]
    [InlineData("making", "make")]
    [InlineData("John’s", "john")]
    public void Lookup_finds_word_or_base_form(string input, string expected)
    {
        var r = fx.Dict.Lookup(input);
        Assert.NotNull(r?.Entry);
        string found = r!.LemmaEntry?.Word ?? r.Entry!.Word;
        Assert.True(string.Equals(found, expected, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(r.Entry!.Word, expected, StringComparison.OrdinalIgnoreCase),
            $"{input} -> {r.Entry!.Word}/{r.LemmaEntry?.Word}");
    }

    [Fact]
    public void Lookup_inflected_form_also_loads_lemma()
    {
        var r = fx.Dict.Lookup("running")!;
        Assert.Equal("running", r.Entry!.Word, ignoreCase: true);
        Assert.Equal("run", r.LemmaEntry?.Word, ignoreCase: true);
    }

    [Theory]
    [InlineData("recieve", "receive")]
    [InlineData("beleive", "believe")]
    [InlineData("acommodate", "accommodate")]
    public void Lookup_misspelling_suggests_correct_word(string input, string expected)
    {
        var r = fx.Dict.Lookup(input)!;
        Assert.Null(r.Entry);
        Assert.Equal(expected, r.DidYouMean?.FirstOrDefault());
    }

    [Theory]
    [InlineData("放弃", "abandon")]
    [InlineData(" 苹果。", "apple")]
    [InlineData("电脑", "computer")]
    public void ReverseLookup_finds_english_for_chinese(string input, string expected)
    {
        var items = fx.Dict.ReverseLookup(input);
        Assert.Equal(expected, items.FirstOrDefault()?.Word);
    }

    [Fact]
    public void ReverseLookup_falls_back_to_prefix_matches()
    {
        var items = fx.Dict.ReverseLookup("放弃权");
        Assert.NotEmpty(items);
    }

    [Theory]
    [InlineData("你好")]
    [InlineData("12345")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Normalize_rejects_non_english(string? input) => Assert.Null(DictionaryService.Normalize(input));

    [Fact]
    public void Suggest_returns_prefix_matches_common_first()
    {
        var s = fx.Dict.Suggest("app", 5);
        Assert.NotEmpty(s);
        Assert.All(s, x => Assert.StartsWith("app", x.Word, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("hello", true)]
    [InlineData("give up", true)]
    [InlineData("state-of-the-art", true)]
    [InlineData("this is a long sentence", false)]
    [InlineData("line1\nline2", false)]
    [InlineData("中文", false)]
    [InlineData("var x = 1;", false)]
    [InlineData("https://example.com", false)]
    public void LooksLikeEnglishTerm_filters_clipboard(string text, bool expected)
        => Assert.Equal(expected, DictionaryService.LooksLikeEnglishTerm(text));
}

public class WordViewTests
{
    [Fact]
    public void ParseDefinitions_splits_part_of_speech()
    {
        var defs = WordView.ParseDefinitions("vt. 放弃, 抛弃\nn. 放任");
        Assert.Equal(2, defs.Count);
        Assert.Equal("vt.", defs[0].Pos);
        Assert.Equal("放弃, 抛弃", defs[0].Text);
        Assert.Equal("n.", defs[1].Pos);
    }

    [Fact]
    public void ParseDefinitions_keeps_lines_without_pos()
    {
        var defs = WordView.ParseDefinitions("[计] 应用程序");
        Assert.Single(defs);
        Assert.Contains("应用程序", defs[0].Text);
        Assert.Equal("计算机", defs[0].Pos);
    }

    [Fact]
    public void ParseDefinitions_drops_domain_line_that_repeats_general_meaning()
    {
        var defs = WordView.ParseDefinitions("放弃, 停止, 献出, 抛弃, 认输, 把...送交\n[法] 放弃, 停止, 把...送交");
        Assert.Single(defs);
    }

    [Fact]
    public void ParseDefinitions_keeps_domain_line_with_new_meaning()
    {
        var defs = WordView.ParseDefinitions("n. 动作\n[法] 诉讼");
        Assert.Equal(2, defs.Count);
        Assert.Equal("法律", defs[1].Pos);
    }
}

public class DoubleTapTests
{
    private const uint Ctrl = VK_LCONTROL, C = 0x43, V = 0x56;

    private static (InputHooks hooks, Func<int> count) Create()
    {
        var h = new InputHooks();
        int n = 0;
        h.DoubleTap += () => n++;
        return (h, () => n);
    }

    private static void Tap(InputHooks h, uint vk, uint at, uint hold = 60)
    {
        h.OnKey(vk, true, false, at);
        h.OnKey(vk, false, true, at + hold);
    }

    [Fact]
    public void Two_quick_taps_trigger()
    {
        var (h, count) = Create();
        Tap(h, Ctrl, 1000);
        Tap(h, Ctrl, 1200);
        Assert.Equal(1, count());
    }

    [Fact]
    public void Slow_taps_do_not_trigger()
    {
        var (h, count) = Create();
        Tap(h, Ctrl, 1000);
        Tap(h, Ctrl, 1600);
        Assert.Equal(0, count());
    }

    [Fact]
    public void CtrlC_then_CtrlV_does_not_trigger()
    {
        var (h, count) = Create();
        h.OnKey(Ctrl, true, false, 1000); Tap(h, C, 1020, 30); h.OnKey(Ctrl, false, true, 1080);
        h.OnKey(Ctrl, true, false, 1200); Tap(h, V, 1220, 30); h.OnKey(Ctrl, false, true, 1280);
        Assert.Equal(0, count());
    }

    [Fact]
    public void Tap_after_CtrlC_does_not_pair_with_it()
    {
        var (h, count) = Create();
        h.OnKey(Ctrl, true, false, 1000); Tap(h, C, 1020, 30); h.OnKey(Ctrl, false, true, 1080);
        Tap(h, Ctrl, 1200);
        Assert.Equal(0, count());
    }

    [Fact]
    public void Long_hold_does_not_count_as_tap()
    {
        var (h, count) = Create();
        Tap(h, Ctrl, 1000, hold: 800);
        Tap(h, Ctrl, 1900);
        Assert.Equal(0, count());
    }

    [Fact]
    public void Mouse_click_between_taps_cancels()
    {
        var (h, count) = Create();
        Tap(h, Ctrl, 1000);
        h.ResetTap();
        Tap(h, Ctrl, 1200);
        Assert.Equal(0, count());
    }

    [Fact]
    public void Triple_tap_triggers_once()
    {
        var (h, count) = Create();
        Tap(h, Ctrl, 1000);
        Tap(h, Ctrl, 1150);
        Tap(h, Ctrl, 1300);
        Assert.Equal(1, count());
    }

    [Fact]
    public void Other_trigger_key_is_respected()
    {
        var (h, count) = Create();
        h.Key = TriggerKey.Alt;
        Tap(h, Ctrl, 1000);
        Tap(h, Ctrl, 1200);
        Assert.Equal(0, count());
        Tap(h, VK_LMENU, 2000);
        Tap(h, VK_LMENU, 2200);
        Assert.Equal(1, count());
    }
}
