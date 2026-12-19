using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.Win32;
using MyDict.Models;
using MyDict.Services;
using MyDict.Services.Translation;
using MyDict.Views;
using Wpf.Ui.Appearance;
using static MyDict.Native.NativeMethods;

namespace MyDict;

public partial class App : Application
{
    private const string MutexName = @"Local\MyDict.SingleInstance";
    private const string ShowEventName = @"Local\MyDict.ShowMainWindow";

    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private InputHooks? _hooks;
    private ClipboardService? _clipboard;
    private TaskbarIcon? _tray;
    private MenuItem? _hotkeyMenuItem;
    private MainWindow? _main;
    private PopupWindow? _popup;
    private SettingsWindow? _settingsWindow;

    public static App Instance => (App)Current;
    public static bool IsElevated { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public AppSettings Settings { get; private set; } = null!;
    public DictionaryService Dictionary { get; private set; } = null!;
    public SpeechService Speech { get; } = new();
    public SecretStore Secrets { get; } = new(SecretStore.DefaultPath);
    public TranslationService Translation { get; private set; } = null!;
    private HttpClient? _http;
    public int WordCount { get; private set; }
    public bool IsExiting { get; private set; }

    private static string LogPath => Path.Combine(Path.GetDirectoryName(AppSettings.FilePath)!, "error.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            Log(ex.Exception);
            ex.Handled = true;
        };

        bool restarting = e.Args.Contains("--restarting");
        bool minimized = e.Args.Contains("--minimized");

        if (!AcquireSingleInstance(restarting))
        {
            // Another instance is running: ask it to show its window, then quit.
            try
            {
                AllowSetForegroundWindow(-1);
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
            }
            catch { }
            Shutdown();
            return;
        }

        string dbPath = Path.Combine(AppContext.BaseDirectory, "Data", "dict.db");
        if (!File.Exists(dbPath))
        {
            MessageBox.Show($"找不到词典文件：\n{dbPath}\n\n请重新解压完整的软件包。", "MyDict", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        Dictionary = new DictionaryService(dbPath);
        Task.Run(() => WordCount = Dictionary.Count());
        Task.Run(() =>
        {
            try { Dictionary.WarmUp(); } catch { } // optional speed-up; loaded on demand otherwise
        });

        Settings = AppSettings.Load();
        Settings.RunAtStartup = StartupService.IsEnabled();
        Settings.PropertyChanged += Settings_PropertyChanged;

        _http = new HttpClient();
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MyDict/1.2");
        Translation = new TranslationService(
            new MicrosoftEdgeTranslator(_http),
            new DeepSeekTranslator(_http, () => Secrets.Load() ?? ""));
        ApplicationThemeManager.ApplySystemTheme(true);
        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

        _popup = new PopupWindow();
        _popup.IsVisibleChanged += (_, _) =>
        {
            if (_hooks != null) _hooks.WatchPopupDismiss = _popup.IsVisible;
        };

        _hooks = new InputHooks
        {
            DoubleTapEnabled = Settings.HotkeyEnabled,
            Key = Settings.HotkeyKey,
            IntervalMs = Settings.HotkeyIntervalMs,
        };
        _hooks.DoubleTap += () => Dispatcher.BeginInvoke(OnDoubleTap);
        _hooks.MouseDown += (x, y) => Dispatcher.BeginInvoke(() =>
        {
            if (_popup.IsVisible && !_popup.IsPinned && !_popup.ContainsScreenPoint(x, y)) _popup.Hide();
        });
        _hooks.EscapePressed += () => Dispatcher.BeginInvoke(() => _popup.Hide());
        _hooks.Start();

        _clipboard = new ClipboardService { MonitorEnabled = Settings.ClipboardMonitorEnabled };
        _clipboard.TextCopied += OnClipboardText;
        _clipboard.Start();

        CreateTray();

        _main = new MainWindow();
        if (!minimized) ShowMainWindow();
#if DEBUG
        DebugSnapshot.RunIfRequested(this, _main, _popup);
#endif
    }

    private bool AcquireSingleInstance(bool waitForPrevious)
    {
        _mutex = new Mutex(false, MutexName);
        try
        {
            // When restarting (e.g. as administrator) the old instance needs a moment to exit.
            _ownsMutex = _mutex.WaitOne(waitForPrevious ? 10000 : 0);
        }
        catch (AbandonedMutexException)
        {
            _ownsMutex = true;
        }
        if (!_ownsMutex) return false;

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var listener = new Thread(() =>
        {
            while (_showEvent.WaitOne())
            {
                if (IsExiting) break;
                Dispatcher.BeginInvoke(() => ShowMainWindow());
            }
        })
        { IsBackground = true, Name = "ShowEventListener" };
        listener.Start();
        return true;
    }

    private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        Dispatcher.BeginInvoke(() =>
        {
            SystemThemeManager.UpdateSystemThemeCache();
            ApplicationThemeManager.ApplySystemTheme(true);
        });
    }

    private void Settings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSettings.HotkeyEnabled):
                _hooks!.DoubleTapEnabled = Settings.HotkeyEnabled;
                break;
            case nameof(AppSettings.HotkeyKey):
                _hooks!.Key = Settings.HotkeyKey;
                UpdateTrayMenuText();
                break;
            case nameof(AppSettings.HotkeyIntervalMs):
                _hooks!.IntervalMs = Settings.HotkeyIntervalMs;
                break;
            case nameof(AppSettings.ClipboardMonitorEnabled):
                _clipboard!.MonitorEnabled = Settings.ClipboardMonitorEnabled;
                break;
            case nameof(AppSettings.RunAtStartup):
                try
                {
                    StartupService.SetEnabled(Settings.RunAtStartup);
                }
                catch (Exception ex)
                {
                    Log(ex);
                }
                break;
        }
        Settings.Save();
    }

    private void CreateTray()
    {
        var menu = new ContextMenu();
        menu.Items.Add(MakeItem("打开主窗口", (_, _) => ShowMainWindow()));
        menu.Items.Add(new Separator());
        _hotkeyMenuItem = MakeToggle(nameof(AppSettings.HotkeyEnabled));
        menu.Items.Add(_hotkeyMenuItem);
        var clip = MakeToggle(nameof(AppSettings.ClipboardMonitorEnabled));
        clip.Header = "剪贴板监控";
        menu.Items.Add(clip);
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("设置…", (_, _) => ShowSettings()));
        menu.Items.Add(MakeItem("退出", (_, _) => ExitApp()));

        _tray = new TaskbarIcon
        {
            ToolTipText = "MyDict 英汉词典",
            IconSource = new BitmapImage(new Uri("pack://application:,,,/Assets/app.ico")),
            ContextMenu = menu,
            MenuActivation = PopupActivationMode.RightClick,
            NoLeftClickDelay = true,
        };
        _tray.TrayLeftMouseUp += (_, _) => ShowMainWindow();
        _tray.ForceCreate(false);
        UpdateTrayMenuText();
    }

    private static MenuItem MakeItem(string header, RoutedEventHandler onClick)
    {
        var item = new MenuItem { Header = header };
        item.Click += onClick;
        return item;
    }

    private MenuItem MakeToggle(string settingName)
    {
        var item = new MenuItem { IsCheckable = true };
        item.SetBinding(MenuItem.IsCheckedProperty, new Binding(settingName) { Source = Settings, Mode = BindingMode.TwoWay });
        return item;
    }

    private void UpdateTrayMenuText()
    {
        if (_hotkeyMenuItem != null) _hotkeyMenuItem.Header = $"双击 {Settings.HotkeyKey} 查词";
    }

    public void ShowMainWindow(string? word = null)
    {
        if (_main == null) return;
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        if (!string.IsNullOrWhiteSpace(word)) _main.ShowWord(word);
    }

    /// <summary>Opens the main window on the translation page with the given text (not translated automatically).</summary>
    public void ShowMainWindowTranslate(string? text)
    {
        ShowMainWindow();
        _main?.ShowTranslatePage(text);
    }

    public void OnMainWindowHidden()
    {
        if (Settings.CloseHintShown) return;
        Settings.CloseHintShown = true;
        Settings.Save();
        try
        {
            _tray?.ShowNotification("MyDict 仍在后台运行", "可以随时选词查询。右键托盘图标可打开主窗口或退出。");
        }
        catch { }
    }

    public void ShowSettings()
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow();
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        _settingsWindow.Show();
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    internal async void OnDoubleTap()
    {
        if (!Settings.HotkeyEnabled || _clipboard == null || _popup == null) return;
        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && GetWindowProcessId(fg) == Environment.ProcessId) return; // our own windows
        GetCursorPos(out POINT pt);

        string? text = await _clipboard.GrabSelectionAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            _popup.ShowAt(WordView.Message("没有获取到选中的文字",
                $"请先用鼠标选中英文单词，或整句、整段文字，再快速按两下 {Settings.HotkeyKey}。"), pt);
            return;
        }
        switch (TextRouter.Classify(text))
        {
            case SelectionKind.FullText:
                _popup.ShowTranslationAt(text, pt);
                return;
            case SelectionKind.EnglishTerm when TextRouter.IsPhrase(text) && Dictionary.Lookup(text) is { Found: false }:
                // A phrase the dictionary doesn't know: translate with the engine the user chose.
                _popup.ShowTranslationAt(text, pt);
                return;
        }
        ShowLookupPopup(text, pt, showNotFound: true);
    }

    private void OnClipboardText(string text)
    {
        if (!Settings.ClipboardMonitorEnabled || !DictionaryService.LooksLikeEnglishTerm(text)) return;
        GetCursorPos(out POINT pt);
        ShowLookupPopup(text, pt, showNotFound: false);
    }

    private void ShowLookupPopup(string text, POINT pt, bool showNotFound)
    {
        var result = Dictionary.Lookup(text);
        if (result == null)
        {
            if (showNotFound)
            {
                // Selected Chinese text: show matching English words instead.
                if (DictionaryService.NormalizeChinese(text) is { } zh)
                {
                    _popup!.ShowAt(WordView.FromReverse(zh, Dictionary.ReverseLookup(zh, 12)), pt);
                    return;
                }
                string shown = text.Trim();
                if (shown.Length > 30) shown = shown[..30] + "…";
                _popup!.ShowAt(WordView.Message("不是英文单词", $"选中的内容：{shown}"), pt);
            }
            return;
        }
        if (!result.Found && !showNotFound) return;
        if (result.Entry != null) Settings.AddHistory(result.Entry.Word);
        _popup!.ShowAt(WordView.From(result), pt);
    }

    /// <summary>Navigates the popup to a related word (base form / inflection).</summary>
    public void ShowPopupForWord(string word)
    {
        var result = Dictionary.Lookup(word);
        if (result == null || _popup == null) return;
        if (result.Entry != null) Settings.AddHistory(result.Entry.Word);
        _popup.Update(WordView.From(result));
    }

    public void RestartAsAdmin()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--restarting")
            {
                UseShellExecute = true,
                Verb = "runas",
            });
        }
        catch (Win32Exception)
        {
            return; // user declined the UAC prompt
        }
        ExitApp();
    }

    public void ExitApp()
    {
        IsExiting = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsExiting = true;
        SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
        _tray?.Dispose();
        _hooks?.Dispose();
        _clipboard?.Dispose();
        Speech.Dispose();
        _http?.Dispose();
        Settings?.Save();
        Dictionary?.Dispose();
        _showEvent?.Set();
        if (_ownsMutex)
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch { }
        }
        _mutex?.Dispose();
        base.OnExit(e);
    }

    public static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {LogRedactor.Redact(ex.ToString())}\n\n");
        }
        catch { }
    }
}
