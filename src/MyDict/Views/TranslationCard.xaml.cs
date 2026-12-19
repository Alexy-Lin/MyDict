using System.Windows;
using MyDict.Services;
using MyDict.Services.Translation;

namespace MyDict.Views;

/// <summary>
/// Runs one full-text translation with all pre-flight checks (length, key, consent, budget) and shows the
/// outcome. Nothing is sent over the network unless <see cref="TranslationGate"/> returns Ok.
/// </summary>
public partial class TranslationCard : System.Windows.Controls.UserControl
{
    private int _version;
    private Action? _primary;
    private Action? _secondary;

    public TranslationCard()
    {
        InitializeComponent();
    }

    /// <summary>Show a one-line preview of the source text (used by the popup).</summary>
    public bool ShowSource { get; set; }

    public string? CurrentSource { get; private set; }

    public string? CurrentTranslation => ResultPanel.Visibility == Visibility.Visible ? ResultText.Text : null;

    /// <summary>Raised when the user wants to change something in settings (key, budget, consent).</summary>
    public event Action? SettingsRequested;

    public void Clear()
    {
        _version++;
        CurrentSource = null;
        SetPanel(null);
        SourceText.Visibility = Visibility.Collapsed;
    }

    public void Translate(string text, TranslationDirection direction) => Run(text.Trim(), direction, budgetConfirmed: false);

    private void Run(string text, TranslationDirection direction, bool budgetConfirmed)
    {
        var app = App.Instance;
        var settings = app.Settings;
        var engine = settings.TranslationEngine;
        int version = ++_version;
        CurrentSource = text;
        SourceText.Text = text.Replace("\r", " ").Replace("\n", " ");
        SourceText.Visibility = ShowSource && text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        switch (TranslationGate.Evaluate(text, engine, settings, app.Secrets.HasKey, DateTime.Now, budgetConfirmed))
        {
            case GateResult.Empty:
                ShowMessage("没有要翻译的文字", "请输入或选中要翻译的句子、段落。");
                return;
            case GateResult.TooLong:
                ShowMessage("文字过长，未发送",
                    $"当前 {text.Length} 字，单次最多 {TranslationGate.MaxChars} 字。请缩短或分段后再翻译。");
                return;
            case GateResult.MissingKey:
                ShowMessage("尚未设置 DeepSeek API Key",
                    "当前翻译引擎为 DeepSeek（付费）。请在“设置 → 全文翻译”中输入你自己的 API Key，或改回微软免费翻译。",
                    "打开设置", () => SettingsRequested?.Invoke());
                return;
            case GateResult.NeedsConsent:
                ShowMessage($"需要你同意：全文将发送给 {(engine == TranslationEngine.DeepSeek ? "DeepSeek" : "微软")}",
                    ConsentText(engine, text),
                    "同意并翻译", () =>
                    {
                        settings.SetConsent(engine, true);
                        Run(text, direction, budgetConfirmed);
                    },
                    "取消", Clear);
                return;
            case GateResult.OverBudget:
                decimal spent = settings.DeepSeekSpentThisMonth(DateTime.Now);
                ShowMessage("可能超出本月 DeepSeek 预算，未发送",
                    $"本月估算已用 ¥{spent:0.####}，月预算 ¥{settings.DeepSeekMonthlyBudgetCny:0.##}。" +
                    $"本次最多约 ¥{DeepSeekPricing.UpperBound(text):0.####}。\n继续会从你的 DeepSeek 账户扣费（金额为估算，以账单为准）。",
                    "仍然翻译这一次", () => Run(text, direction, budgetConfirmed: true),
                    "取消", Clear);
                return;
        }

        _ = SendAsync(text, engine, direction, version);
    }

    private static string ConsentText(TranslationEngine engine, string text)
    {
        string common = $"即将把这段文字（{text.Length} 字）发送到 {EngineInfo.Recipient(engine)} 进行翻译。";
        string detail = engine == TranslationEngine.DeepSeek
            ? "DeepSeek 是付费服务，按 token 计费，费用从你自己的 DeepSeek 账户扣除。" +
              $"本次最多约 ¥{DeepSeekPricing.UpperBound(text):0.####}（估算，以账单为准）。"
            : "这是 Edge 浏览器网页翻译使用的内部接口，免费但非官方公开 API，不保证可用；失败时不会自动改用付费的 DeepSeek。";
        return $"{common}\n{detail}\n请勿翻译密码、证件号等敏感信息。同意后不再每次询问，可在“设置 → 全文翻译”中随时撤销。";
    }

    private async Task SendAsync(string text, TranslationEngine engine, TranslationDirection direction, int version)
    {
        var app = App.Instance;
        LoadingText.Text = $"正在通过{EngineInfo.DisplayName(engine)}翻译…";
        SetPanel(LoadingPanel);
        try
        {
            var result = await app.Translation.TranslateAsync(text, engine, direction, CancellationToken.None);
            // Record the cost even if a newer request replaced this one on screen.
            if (result.EstimatedCostCny is decimal cost) app.Settings.AddDeepSeekCost(cost, DateTime.Now);
            if (version == _version) ShowResult(result);
        }
        catch (TranslationException ex)
        {
            if (version == _version)
                ShowMessage("翻译失败", ex.Message, "打开设置", () => SettingsRequested?.Invoke());
        }
        catch (Exception ex)
        {
            App.Log(ex);
            if (version == _version) ShowMessage("翻译失败", $"发生意外错误（{ex.GetType().Name}），详情已写入日志。");
        }
    }

    private void ShowResult(TranslationResult r)
    {
        ResultText.Text = r.Text;
        WarningText.Visibility = r.Truncated ? Visibility.Visible : Visibility.Collapsed;
        WarningText.Text = "译文达到长度上限，可能不完整。";
        string dir = r.To == "en" ? "中 → 英" : "→ 中文";
        InfoText.Text = r.Engine == TranslationEngine.DeepSeek
            ? $"{dir} · DeepSeek（{DeepSeekTranslator.Model}）" +
              (r.Usage is { } u ? $" · 输入 {u.PromptTokens} / 输出 {u.CompletionTokens} tokens" : "") +
              $" · 估算 ¥{r.EstimatedCostCny:0.#####}（以 DeepSeek 账单为准）"
            : $"{dir} · 微软免费翻译（Edge 内部接口，非官方，不保证可用）";
        SetPanel(ResultPanel);
    }

    private void ShowMessage(string title, string body, string? primary = null, Action? onPrimary = null,
        string? secondary = null, Action? onSecondary = null)
    {
        MessageTitle.Text = title;
        MessageBody.Text = body;
        _primary = onPrimary;
        _secondary = onSecondary;
        PrimaryButton.Content = primary;
        PrimaryButton.Visibility = primary != null ? Visibility.Visible : Visibility.Collapsed;
        SecondaryButton.Content = secondary;
        SecondaryButton.Visibility = secondary != null ? Visibility.Visible : Visibility.Collapsed;
        SetPanel(MessagePanel);
    }

    private void SetPanel(FrameworkElement? visible)
    {
        foreach (var p in new FrameworkElement[] { LoadingPanel, ResultPanel, MessagePanel })
            p.Visibility = p == visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Primary_Click(object sender, RoutedEventArgs e) => _primary?.Invoke();

    private void Secondary_Click(object sender, RoutedEventArgs e) => _secondary?.Invoke();

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ResultText.Text);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ShowMessage("复制失败", "无法访问剪贴板，请稍后重试。");
        }
    }
}
