using System.Runtime.InteropServices;
using static MyDict.Native.NativeMethods;

namespace MyDict.Services;

public enum TriggerKey { Ctrl, Alt, Shift }

/// <summary>
/// Global low-level keyboard/mouse hooks running on a dedicated thread, so a busy UI thread never
/// delays system-wide input. Events are raised on the hook thread; subscribers must marshal to the UI.
/// </summary>
public sealed class InputHooks : IDisposable
{
    private const uint MaxTapHoldMs = 350;

    private readonly LowLevelProc _kbProc;
    private readonly LowLevelProc _mouseProc;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _kbHook, _mouseHook;

    private bool _keyDown;
    private uint _downTime;
    private bool _interrupted;
    private uint _lastTapUpTime;
    private bool _hasLastTap;

    public volatile bool DoubleTapEnabled = true;
    public volatile TriggerKey Key = TriggerKey.Ctrl;
    public volatile int IntervalMs = 400;
    /// <summary>When true, mouse button presses and Esc are reported (used while the popup is visible).</summary>
    public volatile bool WatchPopupDismiss;

    public event Action? DoubleTap;
    public event Action<int, int>? MouseDown;
    public event Action? EscapePressed;

    public InputHooks()
    {
        _kbProc = KeyboardProc;
        _mouseProc = MouseProc;
    }

    public void Start()
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            IntPtr hMod = GetModuleHandle(null);
            _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, hMod, 0);
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);
            ready.Set();
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            if (_kbHook != IntPtr.Zero) UnhookWindowsHookEx(_kbHook);
            if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        })
        { IsBackground = true, Name = "InputHooks" };
        _thread.Start();
        ready.Wait(3000);
    }

    public bool IsKeyboardHookActive => _kbHook != IntPtr.Zero;

    private bool IsTriggerKey(uint vk) => Key switch
    {
        TriggerKey.Ctrl => vk is VK_LCONTROL or VK_RCONTROL or VK_CONTROL,
        TriggerKey.Alt => vk is VK_LMENU or VK_RMENU or VK_MENU,
        TriggerKey.Shift => vk is VK_LSHIFT or VK_RSHIFT or VK_SHIFT,
        _ => false,
    };

    internal void ResetTap()
    {
        _interrupted = true;
        _hasLastTap = false;
    }

    private IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                int msg = (int)wParam;
                // Ignore synthetic input (including our own simulated Ctrl+C).
                if ((k.flags & LLKHF_INJECTED) == 0)
                    OnKey(k.vkCode, msg is WM_KEYDOWN or WM_SYSKEYDOWN, msg is WM_KEYUP or WM_SYSKEYUP, k.time);
            }
            catch { }
        }
        return CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    internal void OnKey(uint vk, bool down, bool up, uint time)
    {
        bool isTrigger = IsTriggerKey(vk);
        if (down)
        {
            if (vk == VK_ESCAPE && WatchPopupDismiss) EscapePressed?.Invoke();
            if (isTrigger)
            {
                if (!_keyDown) // ignore auto-repeat while held
                {
                    _keyDown = true;
                    _downTime = time;
                    _interrupted = false;
                }
            }
            else
            {
                // Any other key (e.g. the C in Ctrl+C) cancels the sequence.
                ResetTap();
            }
            return;
        }

        if (up && isTrigger && _keyDown)
        {
            _keyDown = false;
            bool cleanTap = !_interrupted && unchecked(time - _downTime) <= MaxTapHoldMs;
            if (!cleanTap)
            {
                _hasLastTap = false;
                return;
            }
            if (_hasLastTap && unchecked(_downTime - _lastTapUpTime) <= (uint)IntervalMs)
            {
                _hasLastTap = false;
                if (DoubleTapEnabled) DoubleTap?.Invoke();
            }
            else
            {
                _hasLastTap = true;
                _lastTapUpTime = time;
            }
        }
    }

    private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN or WM_MOUSEWHEEL)
            {
                try
                {
                    var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    // Ctrl+Click (multi-select) must not count as a Ctrl tap.
                    ResetTap();
                    if (WatchPopupDismiss && msg != WM_MOUSEWHEEL) MouseDown?.Invoke(m.pt.X, m.pt.Y);
                }
                catch { }
            }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_thread == null) return;
        PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(2000);
        _thread = null;
    }
}

