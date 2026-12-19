using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using MyDict.Services;
using MyDict.Services.Translation;

namespace MyDict.Views;

public partial class SettingsWindow : Wpf.Ui.Controls.FluentWindow
{
    public SettingsWindow()
    {
        InitializeComponent();
        var app = App.Instance;
        DataContext = app.Settings;
        app.Settings.PropertyChanged += Settings_PropertyChanged;
        Closed += (_, _) => app.Settings.PropertyChanged -= Settings_PropertyChanged;

        if (App.IsElevated)
        {
            AdminButton.IsEnabled = false;
            AdminButton.Content = "已是管理员";
            AdminDesc.Text = "当前已以管理员身份运行，可以在所有软件中查词";
        }
        RefreshHistory();
        AboutDesc.Text = app.WordCount > 0
            ? $"词典数据：ECDICT（MIT 开源协议），共 {app.WordCount:N0} 个词条"
            : "词典数据：ECDICT（MIT 开源协议）";
        RefreshKeyStatus();
        RefreshConsent();
        RefreshBudget();
    }

    private void Settings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSettings.History):
                RefreshHistory();
                break;
            case nameof(AppSettings.MicrosoftConsent):
            case nameof(AppSettings.DeepSeekConsent):
                RefreshConsent();
                break;
            case nameof(AppSettings.DeepSeekSpentCny):
            case nameof(AppSettings.DeepSeekMonthlyBudgetCny):
                RefreshBudget();
                break;
        }
    }

    private void RefreshKeyStatus()
    {
        var store = App.Instance.Secrets;
        if (!store.HasKey)
        {
            KeyStatus.Text = "未设置。只有选择 DeepSeek 引擎时才需要。";
            return;
        }
        try
        {
            // Only checks that the saved key can still be decrypted; the value is discarded immediately.
            KeyStatus.Text = store.Load() != null ? "已加密保存在本机（出于安全不会显示）。如需更换，直接输入新 Key 并保存。" : "未设置。";
        }
        catch (SecretStoreException ex)
        {
            KeyStatus.Text = ex.Message;
        }
    }

    private void ShowKeyMessage(string text)
    {
        KeyMessage.Text = text;
        KeyMessage.Visibility = Visibility.Visible;
    }

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            App.Instance.Secrets.Save(KeyBox.Password);
            KeyBox.Clear();
            ShowKeyMessage("已加密保存。");
        }
        catch (SecretStoreException ex)
        {
            ShowKeyMessage(ex.Message);
        }
        RefreshKeyStatus();
    }

    private void DeleteKey_Click(object sender, RoutedEventArgs e)
    {
        KeyBox.Clear();
        if (!App.Instance.Secrets.HasKey)
        {
            ShowKeyMessage("当前没有保存的 Key。");
            return;
        }
        if (MessageBox.Show(this, "确定从本机删除已保存的 DeepSeek API Key 吗？", "MyDict", MessageBoxButton.OKCancel,
                MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try
        {
            App.Instance.Secrets.Delete();
            ShowKeyMessage("已删除。");
        }
        catch (SecretStoreException ex)
        {
            ShowKeyMessage(ex.Message);
        }
        RefreshKeyStatus();
    }

    private void RefreshConsent()
    {
        var s = App.Instance.Settings;
        MsConsentText.Text = s.MicrosoftConsent ? "微软（edge.microsoft.com）：已同意" : "微软（edge.microsoft.com）：未授权";
        DsConsentText.Text = s.DeepSeekConsent ? "DeepSeek（api.deepseek.com）：已同意" : "DeepSeek（api.deepseek.com）：未授权";
        RevokeMsButton.IsEnabled = s.MicrosoftConsent;
        RevokeDsButton.IsEnabled = s.DeepSeekConsent;
    }

    private void RevokeMs_Click(object sender, RoutedEventArgs e) => App.Instance.Settings.SetConsent(TranslationEngine.Microsoft, false);

    private void RevokeDs_Click(object sender, RoutedEventArgs e) => App.Instance.Settings.SetConsent(TranslationEngine.DeepSeek, false);

    private void RefreshBudget()
    {
        var s = App.Instance.Settings;
        if (!BudgetBox.IsKeyboardFocusWithin) BudgetBox.Text = s.DeepSeekMonthlyBudgetCny.ToString("0.##", CultureInfo.InvariantCulture);
        SpentText.Text = $"本月估算已用 ¥{s.DeepSeekSpentThisMonth(DateTime.Now):0.####}（估算，以 DeepSeek 账单为准）";
    }

    private void ApplyBudget()
    {
        if (decimal.TryParse(BudgetBox.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal v) && v >= 0)
            App.Instance.Settings.DeepSeekMonthlyBudgetCny = v;
        BudgetBox.Text = App.Instance.Settings.DeepSeekMonthlyBudgetCny.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private void BudgetBox_LostFocus(object sender, RoutedEventArgs e) => ApplyBudget();

    private void BudgetBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyBudget();
            e.Handled = true;
        }
    }

    private void DeepSeekKeys_Click(object sender, RoutedEventArgs e) => OpenUrl("https://platform.deepseek.com/api_keys");

    private void Pricing_Click(object sender, RoutedEventArgs e) => OpenUrl(DeepSeekPricing.PricingUrl);

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log(ex);
            MessageBox.Show("无法打开链接，请检查默认浏览器设置。", "MyDict", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RefreshHistory() =>
        HistoryDesc.Text = $"最近 {AppSettings.MaxHistory} 个查过的单词，当前 {App.Instance.Settings.History.Count} 个";

    private void RestartAdmin_Click(object sender, RoutedEventArgs e) => App.Instance.RestartAsAdmin();

    private void ClearHistory_Click(object sender, RoutedEventArgs e) => App.Instance.Settings.ClearHistory();

    private void Ecdict_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/skywind3000/ECDICT") { UseShellExecute = true });
        }
        catch { }
    }
}
