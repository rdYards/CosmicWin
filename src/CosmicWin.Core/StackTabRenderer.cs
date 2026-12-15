using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CosmicWin.Core.Interop;
using CosmicWin.Layout;
using Orientation = System.Windows.Controls.Orientation;

namespace CosmicWin.Core;

/// <summary>
/// Draws the tab strip above every stack (a tile holding several windows): a rounded bar in
/// the colours of Windows 11, with a tab per window showing its icon and title. The front
/// one is raised and underlined in the outline's colour. Clicking a tab brings its window
/// to the front; the cross or the middle button closes it.
/// Each strip is a small borderless window that never takes focus.
/// </summary>
public sealed class StackTabRenderer : IDisposable
{
    // At 100% scaling.
    private const double MaxTabWidth = 220;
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
        public required StackPanel Panel;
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
    private OverlayTheme _theme = new(Colors.CornflowerBlue, Dark: true);

    /// <param name="titleOf">Returns the caption of a window.</param>
    /// <param name="activate">Called when the user clicks a tab.</param>
    /// <param name="close">Called when the user closes a tab.</param>
    public StackTabRenderer(Func<IntPtr, string> titleOf, Action<IntPtr> activate, Action<IntPtr> close)
    {
        _titleOf = titleOf;
        _activate = activate;
        _close = close;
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
        double room = tile.HeaderRect.Width / scale - 4; // less the bar's own edges
        double width = Math.Clamp(room / strip.Tabs.Count, 1, MaxTabWidth);
        bool focused = tile.Windows.Contains(NativeMethods.GetForegroundWindow());

        foreach (var tab in strip.Tabs)
        {
            string title = _titleOf(tab.Hwnd);
            tab.Title.Text = title;
            tab.Tip.Content = title;
            tab.Front = tab.Hwnd == tile.Active;
            tab.Focused = focused;
            tab.Root.Width = Math.Max(1, width - 2); // its margin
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
        close.MouseLeftButtonDown += (_, e) => e.Handled = true; // closing does not bring it to the front first
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; _close(hwnd); };
        // On the press, not the release: it feels immediate, as in a browser.
        tab.Root.MouseLeftButtonDown += (_, e) => { e.Handled = true; _activate(hwnd); };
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
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(1, 0, 1, 0) };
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
        foreach (var strip in _strips.Values) strip.Window.Close();
        _strips.Clear();
    }
}
