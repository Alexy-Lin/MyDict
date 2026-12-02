using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using MyDict.Services;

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
    }

    private void Settings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.History)) RefreshHistory();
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
