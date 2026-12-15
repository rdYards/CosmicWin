using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CosmicWin.Core.Interop;
using CosmicWin.Layout;
using Orientation = CosmicWin.Layout.Orientation;
using Rect = CosmicWin.Layout.Rect;

namespace CosmicWin.Core;

/// <summary>
/// The arrows shown while the resize keys are held: one round badge at every edge of the
/// focused tile that can move, pointing the way that edge will go (out when growing, in when
/// shrinking). Click-through, never takes focus, hidden from Alt+Tab.
/// </summary>
public sealed class ResizeArrowsOverlay : IDisposable
{
    private const int BadgeSize = 40; // at 100% scaling
    private const int EdgeMargin = 8;

    private sealed record Badge(Window Window, IntPtr Hwnd, Ellipse Disc, Polygon Arrow, RotateTransform Turn);

    private readonly Func<(Rect Area, IReadOnlyList<Direction> Edges, uint Dpi)?> _target;
    private readonly Dictionary<Direction, Badge> _badges = new();
    private readonly DispatcherTimer _flash;
    private Direction? _lit;
    private bool _active;
    private bool _outward;
    private Brush _disc = Brushes.CornflowerBlue;
    private Brush _arrow = Brushes.Black;

    /// <param name="target">The focused tile, its movable edges and its DPI; null when it cannot be resized.</param>
    public ResizeArrowsOverlay(Func<(Rect Area, IReadOnlyList<Direction> Edges, uint Dpi)?> target)
    {
        _target = target;
        _flash = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _flash.Tick += (_, _) => { _flash.Stop(); _lit = null; Paint(); };
    }

    public void SetColor(string hex)
    {
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(hex); }
        catch { c = Colors.CornflowerBlue; }

        var brush = new SolidColorBrush(c);
        brush.Freeze();
        _disc = brush;
        // Readable on light and dark accents alike.
        _arrow = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 140 ? Brushes.Black : Brushes.White;
        Paint();
    }

    /// <summary>The resize keys went down.</summary>
    public void Begin(bool outward)
    {
        _active = true;
        _outward = outward;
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
        badge.Turn.Angle = (edge.Axis() == Orientation.Horizontal ? 0 : 90) + (forward ? 0 : 180);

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
        foreach (var (edge, badge) in _badges)
        {
            bool lit = edge == _lit;
            badge.Disc.Fill = lit ? _arrow : _disc;
            badge.Disc.Stroke = lit ? _disc : _arrow;
            badge.Arrow.Fill = lit ? _disc : _arrow;
        }
    }

    private static Badge Create()
    {
        var turn = new RotateTransform(0, 20, 20);
        var disc = new Ellipse { Width = 40, Height = 40, StrokeThickness = 2 };
        var arrow = new Polygon // points right
        {
            Points = new PointCollection
            {
                new(9, 17), new(20, 17), new(20, 10), new(31, 20), new(20, 30), new(20, 23), new(9, 23),
            },
            RenderTransform = turn,
        };
        var canvas = new Canvas { Width = 40, Height = 40 };
        canvas.Children.Add(disc);
        canvas.Children.Add(arrow);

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
            Content = new Viewbox { Child = canvas }, // fills whatever size the window gets
        };
        window.Show();
        var hwnd = new WindowInteropHelper(window).Handle;

        int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE,
            exStyle | (int)NativeMethods.WS_EX_TRANSPARENT | (int)NativeMethods.WS_EX_TOOLWINDOW
                    | (int)NativeMethods.WS_EX_NOACTIVATE);
        return new Badge(window, hwnd, disc, arrow, turn);
    }

    public void Dispose()
    {
        End();
        foreach (var badge in _badges.Values) badge.Window.Close();
        _badges.Clear();
    }
}
