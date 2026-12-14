using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using CosmicWin.Core.Interop;

namespace CosmicWin.Core;

/// <summary>
/// Translucent rectangle shown while a window is dragged, marking where it will land.
/// Click-through, never takes focus, hidden from Alt+Tab.
/// </summary>
public sealed class DropPreviewOverlay : IDisposable
{
    private Window? _window;
    private IntPtr _hwnd;
    private NativeMethods.RECT _shown;
    private bool _visible;
    private string _color = "#89b4fa";

    public void SetColor(string hex)
    {
        _color = hex;
        if (_window != null) _window.Background = Brush(hex);
    }

    private static Brush Brush(string hex)
    {
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(hex); }
        catch { c = Colors.CornflowerBlue; }
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Create the (hidden) overlay window up front, on the UI thread, so the first drag
    /// does not pay for window creation inside a mouse-hook callback.
    /// </summary>
    public void Start()
    {
        EnsureCreated();
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
    }

    private void EnsureCreated()
    {
        if (_window != null) return;

        _window = new Window
        {
            Title = "CosmicWinDropPreview",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Background = Brush(_color),
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            IsHitTestVisible = false,
            Focusable = false,
            Width = 1,
            Height = 1,
            Left = -10000,
            Top = -10000,
        };
        _window.Show();
        _hwnd = new WindowInteropHelper(_window).Handle;

        int exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE,
            exStyle | (int)NativeMethods.WS_EX_TRANSPARENT | (int)NativeMethods.WS_EX_LAYERED
                    | (int)NativeMethods.WS_EX_TOOLWINDOW | (int)NativeMethods.WS_EX_NOACTIVATE);
        NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, 90, NativeMethods.LWA_ALPHA); // ~35% opaque
    }

    /// <summary>Show the preview over a screen rectangle (physical pixels).</summary>
    public void Show(NativeMethods.RECT rect)
    {
        EnsureCreated();
        if (_visible && rect.Left == _shown.Left && rect.Top == _shown.Top
            && rect.Right == _shown.Right && rect.Bottom == _shown.Bottom) return;

        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST,
            rect.Left, rect.Top, rect.Width, rect.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        _shown = rect;
        _visible = true;
    }

    public void Hide()
    {
        if (!_visible || _hwnd == IntPtr.Zero) return;
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
        _visible = false;
    }

    public void Dispose()
    {
        _window?.Close();
        _window = null;
        _hwnd = IntPtr.Zero;
    }
}
