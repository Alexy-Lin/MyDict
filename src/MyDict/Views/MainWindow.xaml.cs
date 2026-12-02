using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MyDict.Models;
using MyDict.Services;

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
        App.Instance.Settings.PropertyChanged += Settings_PropertyChanged;
        RefreshHistory();
        RefreshHotkeyText();
        Activated += (_, _) => SearchBox.Focus();
    }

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
        StatusText.Text = s.HotkeyEnabled ? $"双击 {key} 查词：已开启" : $"双击 {key} 查词：已关闭";
    }

    /// <summary>Looks up a word and shows the result (used by search, history, popup and tray).</summary>
    public void ShowWord(string text)
    {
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
