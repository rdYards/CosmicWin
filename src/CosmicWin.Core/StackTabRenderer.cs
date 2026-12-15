using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CosmicWin.Core.Interop;
using CosmicWin.Layout;

namespace CosmicWin.Core;

/// <summary>
/// Draws the tab strip above every stack (a tile holding several windows): a rounded bar in
/// the colours of Windows 11, with a tab per window showing its icon and title. The front
/// one is raised and underlined in the outline's colour. Clicking a tab brings its window
/// to the front; the cross or the middle button closes it. Dragging a tab along the strip
/// reorders it, and dragging it off the strip moves the window like any drag-to-tile.
/// Each strip is a small borderless window that never takes focus.
/// </summary>
public sealed class StackTabRenderer : IDisposable
{
    // At 100% scaling.
    private const double MinWidthForTitle = 64;
    private const double MinWidthForClose = 112;
    /// <summary>Space between the bar and the window below it, where that window's outline runs.</summary>
    private const double GapBelow = 3;

    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private sealed class Strip
    {
        public required Window Window;
        public required IntPtr Hwnd;
        public required Border Bar;
        public required UniformGrid Panel;
        public List<Tab> Tabs = new();
        public CosmicWin.Layout.Rect Shown;
    }

    private sealed class Tab
    {
        public required IntPtr Hwnd;
        public required Border Root;
        public required FrameworkElement Icon;
        public required TextBlock Title;
        public required Border Underline;
        public required Border Close;
        public required TextBlock Cross;
        public required ToolTip Tip;
        public bool Front;
        public bool Focused;
    }

    private readonly Dictionary<TileNode, Strip> _strips = new();
    private readonly Func<IntPtr, string> _titleOf;
    private readonly Action<IntPtr> _activate;
    private readonly Action<IntPtr> _close;
    private readonly DragTileController _drag;
    private readonly DispatcherTimer _dragTimer;
    private IntPtr _pressed;
    private NativeMethods.POINT _pressedAt;
    private bool _dragging;
    private IntPtr _pressedClose;
    private OverlayTheme _theme = new(Colors.CornflowerBlue, Dark: true);

    /// <param name="titleOf">Returns the caption of a window.</param>
    /// <param name="activate">Called when the user clicks a tab.</param>
    /// <param name="close">Called when the user closes a tab.</param>
    /// <param name="drag">Moves tabs, and windows whose tab is dragged off the strip.</param>
    public StackTabRenderer(Func<IntPtr, string> titleOf, Action<IntPtr> activate, Action<IntPtr> close,
        DragTileController drag)
    {
        _titleOf = titleOf;
        _activate = activate;
        _close = close;
        _drag = drag;
        _dragTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(15) };
        _dragTimer.Tick += (_, _) => FollowDrag();
    }

    // ──────────────── Dragging ────────────────

    /// <summary>
    /// The pointer is asked for rather than captured: bringing the tab's window to the front
    /// on the press may take a capture away from the strip.
    /// </summary>
    private void Press(IntPtr hwnd)
    {
        if (!NativeMethods.GetCursorPos(out _pressedAt)) return;
        _pressed = hwnd;
        _dragging = false;
        _dragTimer.Start();
    }

    private void FollowDrag()
    {
        bool held = NativeMethods.IsPrimaryButtonDown();
        var tile = _strips.Keys.FirstOrDefault(t => t.Windows.Contains(_pressed));
        if (tile == null || !NativeMethods.GetCursorPos(out var pt))
        {
            // The window closed, or the strip went away with a pause or a desktop switch.
            if (_dragging) _drag.Cancel();
            EndDrag();
            return;
        }

        var strip = tile.HeaderRect;
        if (!_dragging)
        {
            double tolerance = 5 * VisualTreeHelper.GetDpi(_strips[tile].Window).DpiScaleX; // a click, not a drag
            _dragging = held && (Math.Abs(pt.X - _pressedAt.X) > tolerance || Math.Abs(pt.Y - _pressedAt.Y) > tolerance);
            if (!_dragging)
            {
                if (!held) EndDrag();
                return;
            }
        }

        // A little above or below still counts, so a hand that is not quite steady pulls nothing out.
        int slack = strip.Height / 2;
        bool onStrip = pt.X >= strip.Left && pt.X < strip.Right && pt.Y >= strip.Top - slack && pt.Y < strip.Bottom + slack;
        if (onStrip)
            _drag.MoveTab(_pressed, (int)((long)(pt.X - strip.Left) * tile.Windows.Count / strip.Width));
        else if (held)
            _drag.Preview(_pressed, pt.X, pt.Y);

        if (held) return;
        var dropped = _pressed;
        EndDrag();
        if (!onStrip) _drag.Commit(dropped, pt.X, pt.Y);
    }

    private void EndDrag()
    {
        _dragTimer.Stop();
        _pressed = IntPtr.Zero;
        _dragging = false;
    }

    /// <summary>Takes effect with the next <see cref="Refresh"/>.</summary>
    public void SetColor(string hex) => _theme = _theme with { Accent = OverlayTheme.ParseAccent(hex) };

    /// <summary>
    /// Show a strip for every stack in the given (currently visible) workspaces and
    /// remove strips whose stack is gone or no longer visible.
    /// </summary>
    public void Refresh(IEnumerable<Workspace> visibleWorkspaces)
    {
        var wanted = new HashSet<TileNode>();
        foreach (var ws in visibleWorkspaces)
        {
            if (!ws.TilingEnabled) continue;
            foreach (var tile in ws.Layout.Tiles)
            {
                if (!tile.IsStack || tile.HeaderRect.Height <= 0 || tile.HeaderRect.Width <= 0) continue;
                if (wanted.Count == 0) _theme = _theme with { Dark = OverlayTheme.AppsUseDarkTheme() };
                wanted.Add(tile);
                Draw(tile);
            }
        }

        foreach (var stale in _strips.Keys.Where(t => !wanted.Contains(t)).ToList())
        {
            _strips[stale].Window.Close();
            _strips.Remove(stale);
        }
    }

    public void HideAll() => Refresh(Array.Empty<Workspace>());

    private void Draw(TileNode tile)
    {
        if (!_strips.TryGetValue(tile, out var strip))
        {
            strip = CreateStrip();
            _strips[tile] = strip;
        }

        if (!strip.Tabs.Select(t => t.Hwnd).SequenceEqual(tile.Windows))
        {
            var known = strip.Tabs.ToDictionary(t => t.Hwnd);
            strip.Tabs = tile.Windows.Select(w => known.TryGetValue(w, out var tab) ? tab : CreateTab(w)).ToList();
            strip.Panel.Children.Clear();
            strip.Panel.Columns = strip.Tabs.Count;
            foreach (var tab in strip.Tabs) strip.Panel.Children.Add(tab.Root);
        }

        if (strip.Shown != tile.HeaderRect)
        {
            // Not topmost: fullscreen and floating windows may cover the strip, like any tile.
            var r = strip.Shown = tile.HeaderRect;
            for (int attempt = 0; attempt < 2; attempt++) // again if WPF resized it for other scaling
            {
                NativeMethods.SetWindowPos(strip.Hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
                if (!NativeMethods.GetWindowRect(strip.Hwnd, out var now)
                    || (now.Width == r.Width && now.Height == r.Height)) break;
            }
        }

        strip.Bar.Background = OverlayTheme.Solid(_theme.Surface);
        strip.Bar.BorderBrush = OverlayTheme.Solid(_theme.Outline);

        double scale = VisualTreeHelper.GetDpi(strip.Window).DpiScaleX;
        double width = tile.HeaderRect.Width / scale / strip.Tabs.Count; // the tabs share the whole strip
        bool focused = tile.Windows.Contains(NativeMethods.GetForegroundWindow());

        foreach (var tab in strip.Tabs)
        {
            string title = _titleOf(tab.Hwnd);
            tab.Title.Text = title;
            tab.Tip.Content = title;
            tab.Front = tab.Hwnd == tile.Active;
            tab.Focused = focused;
            tab.Title.Visibility = width >= MinWidthForTitle ? Visibility.Visible : Visibility.Collapsed;
            tab.Close.Visibility = width >= MinWidthForClose ? Visibility.Visible : Visibility.Collapsed;
            Paint(tab);
        }
    }

    private void Paint(Tab tab)
    {
        bool hover = tab.Root.IsMouseOver;
        tab.Root.Background = tab.Front ? OverlayTheme.Solid(OverlayTheme.Mix(_theme.Surface, _theme.Accent, 0.28))
            : hover ? OverlayTheme.Solid(OverlayTheme.Mix(_theme.Surface, _theme.Accent, 0.12))
            : Brushes.Transparent; // not null: that would let clicks through
        tab.Title.Foreground = OverlayTheme.Solid(_theme.Text, tab.Front || hover ? 1 : 0.72);
        tab.Title.FontWeight = tab.Front ? FontWeights.SemiBold : FontWeights.Normal;
        tab.Icon.Opacity = tab.Front || hover ? 1 : 0.8;
        if (tab.Icon is TextBlock glyph) glyph.Foreground = OverlayTheme.Solid(_theme.Icon);

        tab.Underline.Visibility = tab.Front ? Visibility.Visible : Visibility.Hidden;
        tab.Underline.Background = OverlayTheme.Solid(tab.Focused ? _theme.Accent : _theme.Text, tab.Focused ? 1 : 0.35);

        tab.Close.Opacity = tab.Front || hover ? 1 : 0;
        tab.Close.Background = tab.Close.IsMouseOver
            ? OverlayTheme.Solid(_theme.Text, 0.14) : Brushes.Transparent;
        tab.Cross.Foreground = OverlayTheme.Solid(_theme.Text, 0.85);

        tab.Tip.Background = OverlayTheme.Solid(_theme.Surface);
        tab.Tip.BorderBrush = OverlayTheme.Solid(_theme.Outline);
        tab.Tip.Foreground = OverlayTheme.Solid(_theme.Text);
    }

    private Tab CreateTab(IntPtr hwnd)
    {
        FrameworkElement icon = IconOf(hwnd) is { } image
            ? new Image { Source = image, Width = 14, Height = 14 }
            : new TextBlock { Text = "", FontFamily = IconFont, FontSize = 13 }; // AppIconDefault
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(6, 0, 0, 0);
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);

        var title = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 1),
        };
        var cross = new TextBlock
        {
            Text = "", // ChromeClose
            FontFamily = IconFont,
            FontSize = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var close = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = cross,
        };
        var underline = new Border
        {
            Height = 2,
            Width = 16,
            CornerRadius = new CornerRadius(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
        };

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(title, 1);
        Grid.SetColumn(close, 2);
        Grid.SetColumnSpan(underline, 3);
        foreach (var part in new UIElement[] { icon, title, close, underline }) content.Children.Add(part);

        var tip = new ToolTip { Padding = new Thickness(8, 4, 8, 5), FontFamily = TextFont, FontSize = 12 };
        var tab = new Tab
        {
            Hwnd = hwnd, Icon = icon, Title = title, Underline = underline, Close = close, Cross = cross, Tip = tip,
            Root = new Border
            {
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(1, 1, 1, 1),
                Child = content,
                ToolTip = tip,
            },
        };

        tab.Root.MouseEnter += (_, _) => Paint(tab);
        tab.Root.MouseLeave += (_, _) => Paint(tab);
        close.MouseEnter += (_, _) => Paint(tab);
        close.MouseLeave += (_, _) => Paint(tab);
        // Closing does not bring it to the front first. A drag that ends on a cross closes nothing.
        close.MouseLeftButtonDown += (_, e) => { e.Handled = true; _pressedClose = hwnd; };
        close.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_pressedClose == hwnd) _close(hwnd);
            _pressedClose = IntPtr.Zero;
        };
        // On the press, not the release: it feels immediate, as in a browser.
        tab.Root.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _pressedClose = IntPtr.Zero;
            Press(hwnd);
            _activate(hwnd);
        };
        tab.Root.MouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle) return;
            e.Handled = true;
            _close(hwnd);
        };
        return tab;
    }

    /// <summary>The icon a window shows in its title bar. Read once, when its tab is made.</summary>
    private static ImageSource? IconOf(IntPtr hwnd)
    {
        try
        {
            var icon = NativeMethods.GetWindowIcon(hwnd);
            if (icon == IntPtr.Zero) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            Logger.Instance.LogOnce(Logger.Level.DEBUG, "tab-icon|" + ex.GetType().Name,
                $"Could not read the icon of [{hwnd}]: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static Strip CreateStrip()
    {
        var panel = new UniformGrid { Rows = 1, Margin = new Thickness(1, 0, 1, 0) };
        var bar = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, GapBelow),
            Child = panel,
        };
        var window = new Window
        {
            Title = "CosmicWinStackTabs",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Background = Brushes.Transparent,
            AllowsTransparency = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            Focusable = false,
            UseLayoutRounding = true,
            Width = 1,
            Height = 1,
            Left = -10000,
            Top = -10000,
            Content = bar,
        };
        window.Show();
        var hwnd = new WindowInteropHelper(window).Handle;

        // Never activate on click (focus stays with the app windows), hide from Alt+Tab.
        int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE,
            exStyle | (int)NativeMethods.WS_EX_TOOLWINDOW | (int)NativeMethods.WS_EX_NOACTIVATE);

        return new Strip { Window = window, Hwnd = hwnd, Bar = bar, Panel = panel };
    }

    public void Dispose()
    {
        EndDrag();
        foreach (var strip in _strips.Values) strip.Window.Close();
        _strips.Clear();
    }
}
