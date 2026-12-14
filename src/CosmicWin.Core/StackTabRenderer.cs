using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CosmicWin.Core.Interop;
using CosmicWin.Layout;

namespace CosmicWin.Core;

/// <summary>
/// Draws the tab strip above every stack (a tile holding several windows): one tab per
/// window, the front one highlighted. Clicking a tab brings that window to the front.
/// Each strip is a small borderless window that never takes focus.
/// </summary>
public sealed class StackTabRenderer : IDisposable
{
    private sealed class Strip
    {
        public required Window Window;
        public required IntPtr Hwnd;
        public required UniformGrid Tabs;
        public string Signature = "";
    }

    private readonly Dictionary<TileNode, Strip> _strips = new();
    private readonly Func<IntPtr, string> _titleOf;
    private readonly Action<IntPtr> _activate;

    private Brush _active = Brushes.SteelBlue;
    private Brush _inactive = Brushes.DimGray;
    private static readonly Brush Text = Brushes.White;

    /// <param name="titleOf">Returns the caption of a window.</param>
    /// <param name="activate">Called when the user clicks a tab.</param>
    public StackTabRenderer(Func<IntPtr, string> titleOf, Action<IntPtr> activate)
    {
        _titleOf = titleOf;
        _activate = activate;
    }

    public void UpdateTheme(string activeColor, string inactiveColor)
    {
        _active = Parse(activeColor, Colors.SteelBlue);
        _inactive = Parse(inactiveColor, Colors.DimGray);
        foreach (var strip in _strips.Values) strip.Signature = ""; // force redraw
    }

    private static Brush Parse(string hex, Color fallback)
    {
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(hex); }
        catch { c = fallback; }
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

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
            strip = Create();
            _strips[tile] = strip;
        }

        var r = tile.HeaderRect;
        var titles = tile.Windows.Select(w => _titleOf(w)).ToList();
        string signature = $"{r}|{tile.ActiveIndex}|{string.Join('\u001f', titles)}|{string.Join(',', tile.Windows)}";
        if (signature == strip.Signature) return;
        strip.Signature = signature;

        strip.Tabs.Children.Clear();
        strip.Tabs.Columns = tile.Windows.Count;
        for (int i = 0; i < tile.Windows.Count; i++)
        {
            IntPtr hwnd = tile.Windows[i];
            var tab = new Border
            {
                Background = i == tile.ActiveIndex ? _active : _inactive,
                Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0),
                CornerRadius = new CornerRadius(4, 4, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = titles[i],
                Child = new TextBlock
                {
                    Text = titles[i],
                    Foreground = Text,
                    FontWeight = i == tile.ActiveIndex ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(8, 0, 8, 0),
                },
            };
            tab.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _activate(hwnd);
            };
            strip.Tabs.Children.Add(tab);
        }

        // Not topmost: fullscreen and floating windows may cover the strip, like any tile.
        NativeMethods.SetWindowPos(strip.Hwnd, IntPtr.Zero,
            r.Left, r.Top, r.Width, r.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    private static Strip Create()
    {
        var tabs = new UniformGrid { Rows = 1 };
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
            Width = 1,
            Height = 1,
            Left = -10000,
            Top = -10000,
            Content = tabs,
        };
        window.Show();
        var hwnd = new WindowInteropHelper(window).Handle;

        // Never activate on click (focus stays with the app windows), hide from Alt+Tab.
        int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE,
            exStyle | (int)NativeMethods.WS_EX_TOOLWINDOW | (int)NativeMethods.WS_EX_NOACTIVATE);

        return new Strip { Window = window, Hwnd = hwnd, Tabs = tabs };
    }

    public void Dispose()
    {
        foreach (var strip in _strips.Values) strip.Window.Close();
        _strips.Clear();
    }
}
