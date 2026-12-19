#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyDict.Models;
using MyDict.Views;
using static MyDict.Native.NativeMethods;

namespace MyDict;

/// <summary>
/// Debug-only visual check: when MYDICT_SNAPSHOT_DIR is set, renders the main window, a lookup result,
/// the popup and the settings window to PNG files, then exits.
/// </summary>
internal static class DebugSnapshot
{
    public static async void RunIfRequested(App app, MainWindow main, PopupWindow popup)
    {
        // MYDICT_TEST_TRIGGER=<delayMs>;<reportFile>: simulates a double-tap (real taps can't be injected,
        // the hook ignores synthetic keys), then reports what the popup shows.
        string? trig = Environment.GetEnvironmentVariable("MYDICT_TEST_TRIGGER");
        if (!string.IsNullOrEmpty(trig))
        {
            var parts = trig.Split(';', 3);
            await Task.Delay(int.Parse(parts[0]));
            IntPtr fg = GetForegroundWindow();
            string fgProc = fg == IntPtr.Zero ? "none" : System.Diagnostics.Process.GetProcessById((int)GetWindowProcessId(fg)).ProcessName;
            if (parts.Length < 3 || parts[2] != "watch") app.OnDoubleTap();
            await Task.Delay(2000);
            var v = popup.Card.DataContext as WordView;
            string clip;
            try { clip = System.Windows.Clipboard.GetText(); } catch (Exception ex) { clip = "<" + ex.GetType().Name + ">"; }
            File.WriteAllText(parts[1],
                $"fg={fgProc}; visible={popup.IsVisible}; word={v?.Word}; msg={v?.MessageTitle}; clipboard={clip}");
            return;
        }

        string? dir = Environment.GetEnvironmentVariable("MYDICT_SNAPSHOT_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        string word = Environment.GetEnvironmentVariable("MYDICT_SNAPSHOT_WORD") ?? "running";

        await Task.Delay(1500);
        Save(main, Path.Combine(dir, "1-home.png"));

        main.ShowWord(word);
        await Task.Delay(500);
        Save(main, Path.Combine(dir, "2-result.png"));
        string[] words = word.Split('|');
        for (int i = 0; words.Length > 1 && i < words.Length; i++)
        {
            main.ShowWord(words[i]);
            await Task.Delay(500);
            Save(main, Path.Combine(dir, $"2-result-{i}.png"));
        }

        var result = app.Dictionary.Lookup("abandon")!;
        popup.ShowAt(WordView.From(result), new POINT { X = 200, Y = 200 });
        await Task.Delay(500);
        Save(popup, Path.Combine(dir, "3-popup.png"));
        popup.Hide();

        app.ShowSettings();
        await Task.Delay(800);
        foreach (Window w in app.Windows)
            if (w is SettingsWindow s) Save(s, Path.Combine(dir, "4-settings.png"));

        main.ShowTranslatePage("Hello world. This is a test of full-text translation.");
        await Task.Delay(500);
        Save(main, Path.Combine(dir, "5-translate.png"));

        // Only while consent is missing, so the gate stops before any network request.
        if (!app.Settings.HasConsent(app.Settings.TranslationEngine))
        {
            popup.ShowTranslationAt("Hello world. This is a test.", new POINT { X = 200, Y = 200 });
            await Task.Delay(500);
            Save(popup, Path.Combine(dir, "6-popup-consent.png"));
            popup.Hide();
        }

        app.ExitApp();
    }

    private static void Save(Window window, string path)
    {
        if (window.Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(window);
        double w = root.ActualWidth, h = root.ActualHeight;
        var bg = (Application.Current.TryFindResource("ApplicationBackgroundBrush") as Brush) ?? Brushes.White;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (window is not PopupWindow) dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, w, h));
        }
        var rtb = new RenderTargetBitmap((int)(w * dpi.DpiScaleX), (int)(h * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
#endif
