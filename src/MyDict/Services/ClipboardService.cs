using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using static MyDict.Native.NativeMethods;

namespace MyDict.Services;

/// <summary>
/// Clipboard monitoring (WM_CLIPBOARDUPDATE) and "grab the current selection" via a simulated copy.
/// Must be used from the UI (STA) thread.
/// </summary>
public sealed class ClipboardService : IDisposable
{
    private static readonly HashSet<string> TerminalClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ConsoleWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS", "mintty", "PuTTY", "VirtualConsoleClass",
        "org.wezfurlong.wezterm", "Alacritty", "kitty",
    };

    private static readonly HashSet<string> TerminalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "OpenConsole", "conhost", "cmd", "powershell", "pwsh", "wezterm-gui", "alacritty",
        "putty", "kitty", "mintty", "ConEmu", "ConEmu64", "Tabby", "Hyper", "MobaXterm", "Xshell", "SecureCRT", "WindTerm",
    };

    private const string ExcludeFromHistoryFormat = "ExcludeClipboardContentFromMonitorProcessing";

    private HwndSource? _source;
    private bool _grabbing;
    private long _ignoreUntil;
    private string? _lastText;
    private long _lastTextTick;

    public bool MonitorEnabled { get; set; }

    /// <summary>Raised (on the UI thread) when another application copies text while monitoring is on.</summary>
    public event Action<string>? TextCopied;

    public void Start()
    {
        var p = new HwndSourceParameters("MyDictClipboardListener")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE: message-only window
        };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
        AddClipboardFormatListener(_source.Handle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE) OnClipboardUpdate();
        return IntPtr.Zero;
    }

    private bool ShouldIgnore() => !MonitorEnabled || _grabbing || Environment.TickCount64 < _ignoreUntil;

    private async void OnClipboardUpdate()
    {
        if (ShouldIgnore()) return;
        IntPtr owner = GetClipboardOwner();
        if (owner != IntPtr.Zero && GetWindowProcessId(owner) == Environment.ProcessId) return;

        // Give the source application a moment to finish writing all formats.
        await Task.Delay(60);
        if (ShouldIgnore()) return;

        string? text = TryGetText();
        if (string.IsNullOrWhiteSpace(text)) return;
        long now = Environment.TickCount64;
        // Some apps write the clipboard several times for a single copy.
        if (text == _lastText && now - _lastTextTick < 1500) return;
        _lastText = text;
        _lastTextTick = now;
        TextCopied?.Invoke(text);
    }

    /// <summary>Copies the selection of the foreground app, returns its text and restores the previous clipboard.</summary>
    public async Task<string?> GrabSelectionAsync()
    {
        if (_grabbing) return null;
        _grabbing = true;
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || GetWindowProcessId(fg) == Environment.ProcessId) return null;
            bool terminal = IsTerminalWindow(fg);

            // Wait until the user has physically released modifiers so the simulated copy is clean.
            for (int i = 0; i < 25 && AnyModifierDown(); i++) await Task.Delay(15);

            var backup = Backup();
            uint seq = GetClipboardSequenceNumber();
            SendCopyShortcut(terminal);

            bool changed = false;
            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(20);
                if (GetClipboardSequenceNumber() != seq) { changed = true; break; }
            }
            if (!changed) return null; // nothing selected (or the app ignored the shortcut)

            await Task.Delay(40);
            string? text = TryGetText();
            Restore(backup);
            return text;
        }
        finally
        {
            _ignoreUntil = Environment.TickCount64 + 700;
            _grabbing = false;
        }
    }

    private static bool AnyModifierDown()
    {
        foreach (int vk in new[] { VK_CONTROL, VK_MENU, VK_SHIFT, VK_LWIN, VK_RWIN })
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) return true;
        return false;
    }

    private static bool IsTerminalWindow(IntPtr hwnd)
    {
        if (TerminalClasses.Contains(GetWindowClass(hwnd))) return true;
        try
        {
            using var p = Process.GetProcessById((int)GetWindowProcessId(hwnd));
            return TerminalProcesses.Contains(p.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    // Terminals treat Ctrl+C as "interrupt", so use Ctrl+Insert (copy) there instead.
    private static void SendCopyShortcut(bool useCtrlInsert)
    {
        ushort key = useCtrlInsert ? VK_INSERT : VK_C;
        uint ext = useCtrlInsert ? KEYEVENTF_EXTENDEDKEY : 0;
        var inputs = new[]
        {
            KeyInput(VK_CONTROL, 0),
            KeyInput(key, ext),
            KeyInput(key, ext | KEYEVENTF_KEYUP),
            KeyInput(VK_CONTROL, KEYEVENTF_KEYUP),
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT KeyInput(ushort vk, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } },
    };

    private static string? TryGetText()
    {
        for (int i = 0; i < 6; i++)
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : null;
            }
            catch (ExternalException)
            {
                Thread.Sleep(30); // clipboard temporarily locked by another app
            }
        }
        return null;
    }

    private sealed record ClipboardBackup(DataObject? Data, string? Text);

    private static ClipboardBackup Backup()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                var src = Clipboard.GetDataObject();
                if (src == null) return new ClipboardBackup(null, null);
                var dst = new DataObject();
                int count = 0;
                foreach (string f in src.GetFormats(false))
                {
                    try
                    {
                        object? d = src.GetData(f, false);
                        if (d == null) continue;
                        if (d is MemoryStream ms) d = new MemoryStream(ms.ToArray());
                        dst.SetData(f, d, false);
                        count++;
                    }
                    catch
                    {
                        // Some private formats cannot be read back; skip them.
                    }
                }
                string? text = src.GetDataPresent(DataFormats.UnicodeText) ? src.GetData(DataFormats.UnicodeText) as string : null;
                return new ClipboardBackup(count > 0 ? dst : null, text);
            }
            catch (ExternalException)
            {
                Thread.Sleep(30);
            }
        }
        return new ClipboardBackup(null, null);
    }

    private static void Restore(ClipboardBackup backup)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (backup.Data == null)
                {
                    Clipboard.Clear();
                    return;
                }
                // Keep the restore out of Windows clipboard history (Win+V) to avoid duplicates.
                backup.Data.SetData(ExcludeFromHistoryFormat, new MemoryStream(new byte[4]), false);
                Clipboard.SetDataObject(backup.Data, true);
                return;
            }
            catch (ExternalException)
            {
                Thread.Sleep(30);
            }
            catch
            {
                break; // a format could not be re-rendered; fall back to plain text below
            }
        }
        try
        {
            if (backup.Text != null) Clipboard.SetText(backup.Text);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_source == null) return;
        RemoveClipboardFormatListener(_source.Handle);
        _source.Dispose();
        _source = null;
    }
}
