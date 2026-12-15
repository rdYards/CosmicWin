using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using CosmicWin.Core.Interop;

namespace CosmicWin.Core;

/// <summary>What <see cref="DropPreviewOverlay"/> says with the icon in its middle.</summary>
public enum PreviewKind { Place, Stack, Swap }

/// <summary>
/// The area where a dragged window will land, or the window marked for swapping. Drawn like
/// Windows 11's own snap preview (rounded, translucent, light or dark like the rest of
/// Windows) with a tint and an edge in the outline's colour.
/// Click-through, never takes focus, hidden from Alt+Tab.
/// </summary>
public sealed class DropPreviewOverlay : IDisposable
{
    private Window? _window;
    private IntPtr _hwnd;
    private Border? _panel;
    private Border? _badge;
    private TextBlock? _icon;
    private NativeMethods.RECT _shown;
    private PreviewKind _kind;
    private bool _visible;
    private OverlayTheme _theme = new(Colors.CornflowerBlue, Dark: true);

    public void SetColor(string hex)
    {
        _theme = _theme with { Accent = OverlayTheme.ParseAccent(hex) };
        Paint();
    }

    /// <summary>
    /// Create the (hidden) overlay window up front, on the UI thread, so the first drag
    /// does not have to wait for it.
    /// </summary>
    public void Start()
    {
        EnsureCreated();
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
    }

    private void EnsureCreated()
    {
        if (_window != null) return;

        _icon = new TextBlock
        {
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _badge = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _icon,
        };
        _panel = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(2),
            Child = _badge,
        };
        _window = new Window
        {
            Title = "CosmicWinDropPreview",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            IsHitTestVisible = false,
            Focusable = false,
            Width = 1,
            Height = 1,
            Left = -10000,
            Top = -10000,
            Content = _panel,
        };
        Paint();
        _window.Show();
        _hwnd = new WindowInteropHelper(_window).Handle;

        int exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE,
            exStyle | (int)NativeMethods.WS_EX_TRANSPARENT | (int)NativeMethods.WS_EX_TOOLWINDOW
                    | (int)NativeMethods.WS_EX_NOACTIVATE);
    }

    private void Paint()
    {
        if (_panel == null || _badge == null || _icon == null) return;

        _panel.Background = OverlayTheme.Solid(OverlayTheme.Mix(_theme.Surface, _theme.Accent, 0.25), opacity: 0.55);
        _panel.BorderBrush = OverlayTheme.Solid(_theme.Accent, opacity: 0.9);
        _badge.Background = OverlayTheme.Solid(_theme.Surface);
        _badge.BorderBrush = OverlayTheme.Solid(_theme.Outline);
        _badge.Visibility = _kind == PreviewKind.Place ? Visibility.Collapsed : Visibility.Visible;
        _icon.Foreground = OverlayTheme.Solid(_theme.Icon);
        _icon.Text = _kind == PreviewKind.Swap ? "" : ""; // Switch, MapLayers
    }

    /// <summary>Show the preview over a screen rectangle (physical pixels).</summary>
    public void Show(NativeMethods.RECT rect, PreviewKind kind = PreviewKind.Place)
    {
        EnsureCreated();
        if (_visible && kind == _kind && rect.Left == _shown.Left && rect.Top == _shown.Top
            && rect.Right == _shown.Right && rect.Bottom == _shown.Bottom) return;

        if (!_visible) _theme = _theme with { Dark = OverlayTheme.AppsUseDarkTheme() };
        if (!_visible || kind != _kind)
        {
            _kind = kind;
            Paint();
        }

        // Arriving on a monitor with other scaling makes WPF resize the window by itself:
        // when that happened, say the size once more.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST,
                rect.Left, rect.Top, rect.Width, rect.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
            if (!NativeMethods.GetWindowRect(_hwnd, out var now)
                || (now.Width == rect.Width && now.Height == rect.Height)) break;
        }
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
