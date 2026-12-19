using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using MyDict.Models;
using static MyDict.Native.NativeMethods;

namespace MyDict.Views;

public partial class PopupWindow : Window
{
    private POINT _anchor;
    private bool _userMoved;
    private bool _positioning;

    public PopupWindow()
    {
        InitializeComponent();
        Card.WordRequested += word => App.Instance.ShowPopupForWord(word);
        TransCard.SettingsRequested += () =>
        {
            Hide();
            App.Instance.ShowSettings();
        };
        SizeChanged += (_, _) =>
        {
            if (IsVisible && !_positioning) Reposition();
        };
    }

    public bool IsPinned => PinButton.IsChecked == true;

    public bool IsShowingTranslation => TransCard.Visibility == Visibility.Visible;

    public string? CurrentWord => (Card.DataContext as WordView) is { Found: true } v ? v.Word : null;

    /// <summary>Shows the card near the given screen point (physical pixels).</summary>
    public void ShowAt(WordView view, POINT anchor)
    {
        ShowWordCard(view);
        Present(anchor);
    }

    /// <summary>Shows the full-text translation card near the given point and starts translating.</summary>
    public void ShowTranslationAt(string text, POINT anchor)
    {
        Card.Visibility = Visibility.Collapsed;
        TransCard.Visibility = Visibility.Visible;
        TransCard.Translate(text, Services.Translation.TranslationDirection.Auto);
        Present(anchor);
    }

    private void ShowWordCard(WordView view)
    {
        TransCard.Clear();
        TransCard.Visibility = Visibility.Collapsed;
        Card.Visibility = Visibility.Visible;
        Card.DataContext = view;
    }

    private void Present(POINT anchor)
    {
        if (!IsVisible || !IsPinned)
        {
            _anchor = anchor;
            _userMoved = false;
        }
        if (!IsVisible)
        {
            // Show off-screen first so the real size (at the right DPI) is known before placing it.
            Left = -32000;
            Top = -32000;
            Show();
        }
        UpdateLayout();
        Reposition();
    }

    /// <summary>Replaces the content in place (e.g. when clicking a related word).</summary>
    public void Update(WordView view)
    {
        ShowWordCard(view);
        UpdateLayout();
    }

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    private void Reposition()
    {
        IntPtr hwnd = Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT r)) return;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;

        POINT reference = _userMoved ? new POINT { X = r.Left, Y = r.Top } : _anchor;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromPoint(reference, MONITOR_DEFAULTTONEAREST), ref mi);
        RECT wa = mi.rcWork;

        int x, y;
        if (_userMoved)
        {
            x = r.Left;
            y = r.Top;
        }
        else
        {
            // The window includes a ~12 DIP transparent shadow margin around the card.
            x = _anchor.X - 4;
            y = _anchor.Y + 14;
            if (y + h > wa.Bottom) y = _anchor.Y - h - 2;
        }
        x = Math.Max(wa.Left, Math.Min(x, wa.Right - w));
        y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - h));

        _positioning = true;
        try
        {
            SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        }
        finally
        {
            _positioning = false;
        }
    }

    /// <summary>True if the physical screen point lies inside this window.</summary>
    public bool ContainsScreenPoint(int x, int y)
    {
        IntPtr hwnd = Handle;
        return hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT r)
               && x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try
        {
            DragMove();
            _userMoved = true;
        }
        catch (InvalidOperationException) { }
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (IsShowingTranslation)
        {
            string? source = TransCard.CurrentSource;
            Hide();
            App.Instance.ShowMainWindowTranslate(source);
            return;
        }
        string? word = CurrentWord;
        Hide();
        App.Instance.ShowMainWindow(word);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Hide();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Reused for the app lifetime; only hidden.
        if (!App.Instance.IsExiting)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
}
