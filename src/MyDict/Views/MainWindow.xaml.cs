using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MyDict.Models;
using MyDict.Services;
using MyDict.Services.Translation;

namespace MyDict.Views;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly DispatcherTimer _suggestTimer;
    private bool _suppressTextChanged;
    private int _suggestVersion;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = App.Instance.Settings;
        _suggestTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _suggestTimer.Tick += (_, _) =>
        {
            _suggestTimer.Stop();
            RunSuggest();
        };
        ResultCard.WordRequested += word => ShowWord(word);
        MainTransCard.SettingsRequested += () => App.Instance.ShowSettings();
        App.Instance.Settings.PropertyChanged += Settings_PropertyChanged;
        RefreshHistory();
        RefreshHotkeyText();
        RefreshTranslateInfo();
        Activated += (_, _) =>
        {
            if (IsTranslateMode) TranslateInput.Focus();
            else SearchBox.Focus();
        };
    }

    private bool IsTranslateMode => TranslatePanel.Visibility == Visibility.Visible;

    private void Settings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSettings.History):
                RefreshHistory();
                break;
            case nameof(AppSettings.HotkeyEnabled):
            case nameof(AppSettings.HotkeyKey):
                RefreshHotkeyText();
                break;
            case nameof(AppSettings.TranslationEngine):
            case nameof(AppSettings.DeepSeekSpentCny):
            case nameof(AppSettings.DeepSeekMonthlyBudgetCny):
                RefreshTranslateInfo();
                break;
        }
    }

    private void RefreshHistory()
    {
        var items = App.Instance.Settings.History.ToList();
        HistoryList.ItemsSource = items;
        NoHistoryText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshHotkeyText()
    {
        var s = App.Instance.Settings;
        string key = s.HotkeyKey.ToString();
        HotkeyTip.Text = $"在任何软件中选中单词，快速按两下 {key}";
        TranslateTip.Text = $"点右上角“翻译”图标翻译整段；选中整句后按两下 {key} 也会翻译";
        StatusText.Text = s.HotkeyEnabled ? $"双击 {key} 查词：已开启" : $"双击 {key} 查词：已关闭";
    }

    private void RefreshTranslateInfo()
    {
        var s = App.Instance.Settings;
        string text = TranslateInput.Text.Trim();
        CountText.Text = $"{text.Length} / {TranslationGate.MaxChars}";
        CountText.Foreground = text.Length > TranslationGate.MaxChars
            ? (System.Windows.Media.Brush)FindResource("SystemFillColorCriticalBrush")
            : (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush");
        if (s.TranslationEngine == TranslationEngine.DeepSeek)
        {
            string bound = text.Length > 0 ? $"本次最多约 ¥{DeepSeekPricing.UpperBound(text):0.####}；" : "";
            EngineNote.Text = $"DeepSeek 付费翻译，从你的 DeepSeek 账户扣费。{bound}本月估算已用 ¥{s.DeepSeekSpentThisMonth(DateTime.Now):0.####} / 预算 ¥{s.DeepSeekMonthlyBudgetCny:0.##}（估算，以账单为准）";
        }
        else
        {
            EngineNote.Text = "微软免费翻译：使用 Edge 浏览器网页翻译的内部接口，非官方 API，不保证可用；失败时不会自动改用付费引擎。";
        }
    }

    /// <summary>Switches to the translation page, optionally filling in text (the user still presses 翻译).</summary>
    public void ShowTranslatePage(string? text)
    {
        SetTranslateMode(true);
        if (!string.IsNullOrWhiteSpace(text))
        {
            TranslateInput.Text = text.Trim();
            TranslateInput.CaretIndex = TranslateInput.Text.Length;
        }
        TranslateInput.Focus();
    }

    private void SetTranslateMode(bool on)
    {
        HideSuggestions();
        SearchBox.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        TranslateTitle.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        TranslatePanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ModeButton.Icon = new Wpf.Ui.Controls.SymbolIcon(on ? Wpf.Ui.Controls.SymbolRegular.BookOpen24 : Wpf.Ui.Controls.SymbolRegular.Translate24);
        ModeButton.ToolTip = on ? "返回查词" : "全文翻译";
        if (on)
        {
            HomePanel.Visibility = Visibility.Collapsed;
            ResultPanel.Visibility = Visibility.Collapsed;
            RefreshTranslateInfo();
            TranslateInput.Focus();
        }
        else
        {
            if (string.IsNullOrWhiteSpace(SearchBox.Text)) ShowHome();
            else ResultPanel.Visibility = Visibility.Visible;
            SearchBox.Focus();
        }
    }

    private void Mode_Click(object sender, RoutedEventArgs e) => SetTranslateMode(!IsTranslateMode);

    private void TranslateInput_TextChanged(object sender, TextChangedEventArgs e) => RefreshTranslateInfo();

    private void TranslateInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            StartTranslate();
            e.Handled = true;
        }
    }

    private void Translate_Click(object sender, RoutedEventArgs e) => StartTranslate();

    private void StartTranslate()
    {
        TranslateEmpty.Visibility = Visibility.Collapsed;
        MainTransCard.Translate(TranslateInput.Text, App.Instance.Settings.TranslationDirection);
    }

    private void Swap_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Instance.Settings;
        string source = TranslateInput.Text.Trim();
        bool wasZhToEn = s.TranslationDirection switch
        {
            TranslationDirection.ZhToEn => true,
            TranslationDirection.EnToZh => false,
            _ => TextRouter.IsMostlyChinese(source),
        };
        s.TranslationDirection = wasZhToEn ? TranslationDirection.EnToZh : TranslationDirection.ZhToEn;
        if (MainTransCard.CurrentTranslation is { Length: > 0 } translated)
        {
            TranslateInput.Text = translated;
            MainTransCard.Clear();
            TranslateEmpty.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Looks up a word and shows the result (used by search, history, popup and tray).</summary>
    public void ShowWord(string text)
    {
        if (IsTranslateMode) SetTranslateMode(false);
        if (DictionaryService.ContainsChinese(text))
        {
            string? q = DictionaryService.NormalizeChinese(text);
            if (q == null) return;
            SetSearchText(q);
            ShowResult(WordView.FromReverse(q, App.Instance.Dictionary.ReverseLookup(q)));
            return;
        }
        var result = App.Instance.Dictionary.Lookup(text);
        if (result == null) return;
        SetSearchText(result.Entry?.Word ?? result.Query);
        ShowResult(WordView.From(result));
        if (result.Entry != null) App.Instance.Settings.AddHistory(result.Entry.Word);
    }

    private void ShowResult(WordView view)
    {
        HideSuggestions();
        ResultCard.DataContext = view;
        HomePanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Visible;
    }

    private void ShowHome()
    {
        HideSuggestions();
        ResultPanel.Visibility = Visibility.Collapsed;
        HomePanel.Visibility = Visibility.Visible;
    }

    private void SetSearchText(string text)
    {
        _suppressTextChanged = true;
        SearchBox.Text = text;
        SearchBox.CaretIndex = text.Length;
        _suppressTextChanged = false;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextChanged) return;
        _suggestTimer.Stop();
        if (string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            _suggestVersion++;
            ShowHome();
            return;
        }
        _suggestTimer.Start();
    }

    private async void RunSuggest()
    {
        string text = SearchBox.Text;
        int version = ++_suggestVersion;
        var dict = App.Instance.Dictionary;
        var items = await Task.Run(() => DictionaryService.ContainsChinese(text) ? dict.ReverseLookup(text, 8) : dict.Suggest(text, 8));
        if (version != _suggestVersion) return; // a newer keystroke superseded this query
        SuggestList.ItemsSource = items;
        SuggestPanel.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HideSuggestions()
    {
        _suggestTimer.Stop();
        _suggestVersion++;
        SuggestPanel.Visibility = Visibility.Collapsed;
        SuggestList.ItemsSource = null;
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                if (!string.IsNullOrWhiteSpace(SearchBox.Text)) ShowWord(SearchBox.Text);
                e.Handled = true;
                break;
            case Key.Down when SuggestPanel.Visibility == Visibility.Visible && SuggestList.Items.Count > 0:
                SuggestList.SelectedIndex = 0;
                (SuggestList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
                e.Handled = true;
                break;
            case Key.Escape:
                if (SuggestPanel.Visibility == Visibility.Visible) HideSuggestions();
                else
                {
                    SetSearchText("");
                    ShowHome();
                }
                e.Handled = true;
                break;
        }
    }

    private void SuggestList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when SuggestList.SelectedItem is Suggestion s:
                ShowWord(s.Word);
                SearchBox.Focus();
                e.Handled = true;
                break;
            case Key.Up when SuggestList.SelectedIndex <= 0:
            case Key.Escape:
                HideSuggestionsKeepText();
                e.Handled = true;
                break;
        }
    }

    private void HideSuggestionsKeepText()
    {
        HideSuggestions();
        SearchBox.Focus();
    }

    private void SuggestList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Suggestion s)
        {
            ShowWord(s.Word);
            SearchBox.Focus();
        }
    }

    private void HistoryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: string word }) ShowWord(word);
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e) => App.Instance.Settings.ClearHistory();

    private void Settings_Click(object sender, RoutedEventArgs e) => App.Instance.ShowSettings();

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window keeps the app running in the tray.
        if (!App.Instance.IsExiting)
        {
            e.Cancel = true;
            Hide();
            App.Instance.OnMainWindowHidden();
        }
        base.OnClosing(e);
    }
}
