using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using CosmicWin.Core.Interop;
using CosmicWin.Layout;
using Microsoft.Win32;
using Orientation = CosmicWin.Layout.Orientation;
using Rect = CosmicWin.Layout.Rect;

namespace CosmicWin.Core;

/// <summary>
/// The arrows shown while the resize keys are held: one badge at every edge of the focused
/// tile that can move, pointing the way that edge will go (out when growing, in when
/// shrinking). Drawn like a Windows 11 flyout button (light or dark like the rest of
/// Windows, Segoe icon, soft shadow) with a tint of the outline's colour.
/// Click-through, never takes focus, hidden from Alt+Tab.
/// </summary>
public sealed class ResizeArrowsOverlay : IDisposable
{
    // At 100% scaling. The window is larger than the button it shows, to leave room for its shadow.
    private const int BadgeSize = 56;
    private const int ButtonSize = 36;
    private const int EdgeMargin = 2;

    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private sealed record Badge(Window Window, IntPtr Hwnd, Border Button, TextBlock Icon);

    private readonly Func<(Rect Area, IReadOnlyList<Direction> Edges, uint Dpi)?> _target;
    private readonly Dictionary<Direction, Badge> _badges = new();
    private readonly DispatcherTimer _flash;
    private Direction? _lit;
    private bool _active;
    private bool _outward;
    private Color _accent = Colors.CornflowerBlue;
    private bool _dark = true;

    /// <param name="target">The focused tile, its movable edges and its DPI; null when it cannot be resized.</param>
    public ResizeArrowsOverlay(Func<(Rect Area, IReadOnlyList<Direction> Edges, uint Dpi)?> target)
    {
        _target = target;
        _flash = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _flash.Tick += (_, _) => { _flash.Stop(); _lit = null; Paint(); };
    }

    public void SetColor(string hex)
    {
        try { _accent = (Color)ColorConverter.ConvertFromString(hex); }
        catch { _accent = Colors.CornflowerBlue; }
        Paint();
    }

    /// <summary>The app theme chosen under Windows' Settings > Personalization > Colors.</summary>
    private static bool AppsUseDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, writable: false);
            return key?.GetValue("AppsUseLightTheme") is 0;
        }
        catch (Exception ex)
        {
            Logger.Instance.WarnOnce("app-theme", $"Could not read the Windows app theme, using light: {ex.Message}");
            return false;
        }
    }

    /// <summary>The resize keys went down.</summary>
    public void Begin(bool outward)
    {
        _active = true;
        _outward = outward;
        _dark = AppsUseDarkTheme();
        Paint();
        Refresh();
    }

    /// <summary>The resize keys were released.</summary>
    public void End()
    {
        _active = false;
        _flash.Stop();
        _lit = null;
        foreach (var badge in _badges.Values) NativeMethods.ShowWindow(badge.Hwnd, NativeMethods.SW_HIDE);
    }

    /// <summary>An arrow key was pressed: light up its badge for a moment.</summary>
    public void Pressed(Direction edge)
    {
        if (!_active) return;
        _lit = edge;
        _flash.Stop();
        _flash.Start();
        Paint();
    }

    /// <summary>Put the badges where the focused tile is now. Does nothing while the keys are up.</summary>
    public void Refresh()
    {
        if (!_active) return;

        var target = _target();
        foreach (var edge in Enum.GetValues<Direction>())
        {
            if (target is { } t && t.Edges.Contains(edge))
                Place(edge, t.Area, t.Dpi);
            else if (_badges.TryGetValue(edge, out var unused))
                NativeMethods.ShowWindow(unused.Hwnd, NativeMethods.SW_HIDE);
        }
    }

    private void Place(Direction edge, Rect area, uint dpi)
    {
        if (!_badges.TryGetValue(edge, out var badge))
        {
            badge = Create();
            _badges[edge] = badge;
            Paint();
        }

        bool forward = edge.IsForward() == _outward;
        badge.Icon.Text = (edge.Axis() == Orientation.Horizontal, forward) switch
        {
            (true, true) => "\uE72A",   // Forward
            (true, false) => "\uE72B",  // Back
            (false, true) => "\uE74B",  // Down
            (false, false) => "\uE74A", // Up
        };

        double scale = (dpi == 0 ? 96 : dpi) / 96.0;
        int size = (int)(BadgeSize * scale), margin = (int)(EdgeMargin * scale);
        int x = edge switch
        {
            Direction.Left => area.Left + margin,
            Direction.Right => area.Right - margin - size,
            _ => area.Left + (area.Width - size) / 2,
        };
        int y = edge switch
        {
            Direction.Up => area.Top + margin,
            Direction.Down => area.Bottom - margin - size,
            _ => area.Top + (area.Height - size) / 2,
        };

        // Arriving on a monitor with other scaling makes WPF resize the window by itself:
        // when that happened, say the size once more.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            NativeMethods.SetWindowPos(badge.Hwnd, NativeMethods.HWND_TOPMOST, x, y, size, size,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
            if (!NativeMethods.GetWindowRect(badge.Hwnd, out var now) || (now.Width == size && now.Height == size)) break;
        }
    }

    private void Paint()
    {
        // Windows' own flyout colours, with a little of the accent mixed in.
        var surface = Mix(_dark ? Color.FromRgb(0x2C, 0x2C, 0x2C) : Color.FromRgb(0xF9, 0xF9, 0xF9), _accent, 0.14);
        var outline = Mix(_dark ? Color.FromRgb(0x45, 0x45, 0x45) : Color.FromRgb(0xD6, 0xD6, 0xD6), _accent, 0.30);
        // Pastel accents read well on dark but vanish on light: deepen them there.
        var icon = _dark ? Mix(_accent, Colors.White, 0.25) : Mix(_accent, Colors.Black, 0.50);
        bool brightAccent = 0.299 * _accent.R + 0.587 * _accent.G + 0.114 * _accent.B > 140;

        foreach (var (edge, badge) in _badges)
        {
            bool lit = edge == _lit; // like a pressed accent button
            badge.Button.Background = Solid(lit ? _accent : surface);
            badge.Button.BorderBrush = Solid(lit ? _accent : outline);
            badge.Icon.Foreground = Solid(!lit ? icon : brightAccent ? Colors.Black : Colors.White);
        }
    }

    private static Color Mix(Color a, Color b, double amount) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * amount),
        (byte)(a.G + (b.G - a.G) * amount),
        (byte)(a.B + (b.B - a.B) * amount));

    private static Brush Solid(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    private static Badge Create()
    {
        var icon = new TextBlock
        {
            // Windows 11's icon font, or Windows 10's: the same arrows at the same codes.
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var button = new Border
        {
            Width = ButtonSize,
            Height = ButtonSize,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = 0.28 },
            Child = icon,
        };
        var room = new Grid { Width = BadgeSize, Height = BadgeSize };
        room.Children.Add(button);

        var window = new Window
        {
            Title = "CosmicWinResizeArrow",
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
            Content = new Viewbox { Child = room }, // fills whatever size the window gets
        };
        window.Show();
        var hwnd = new WindowInteropHelper(window).Handle;

        int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE,
            exStyle | (int)NativeMethods.WS_EX_TRANSPARENT | (int)NativeMethods.WS_EX_TOOLWINDOW
                    | (int)NativeMethods.WS_EX_NOACTIVATE);
        return new Badge(window, hwnd, button, icon);
    }

    public void Dispose()
    {
        End();
        foreach (var badge in _badges.Values) badge.Window.Close();
        _badges.Clear();
    }
}
