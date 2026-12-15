using System.Windows;
using CosmicWin.Core;
using CosmicWin.Core.Configuration;
using CosmicWin.Core.Interop;

namespace CosmicWin.App;

/// <summary>Window rules, bezier curves and inactive-window dimming.</summary>
public partial class App
{
    // ──────────────── Bezier Curves & Window Rules ────────────────

    /// <summary>
    /// Register named bezier curves from config into the global Easing registry.
    /// </summary>
    private static void RegisterBeziers(CosmicWinConfig config)
    {
        Easing.ClearBeziers();
        foreach (var b in config.Beziers)
        {
            if (string.IsNullOrWhiteSpace(b.Name)) continue;
            Easing.RegisterBezier(b.Name, b.X0, b.Y0, b.X1, b.Y1);
        }
    }

    /// <summary>
    /// Convert config window rules into WindowRule objects and load them into the engine.
    /// </summary>
    private void LoadWindowRules(CosmicWinConfig config)
    {
        var rules = new List<WindowRule>();
        foreach (var rc in config.WindowRules)
        {
            try
            {
                var rule = new WindowRule
                {
                    MatchProcess = ToRegex(rc.MatchProcess),
                    MatchClass = ToRegex(rc.MatchClass),
                    MatchTitle = ToRegex(rc.MatchTitle),
                    Float = rc.Float,
                    Fullscreen = rc.Fullscreen,
                    Workspace = rc.Workspace,
                    Pin = rc.Pin,
                    Center = rc.Center,
                    NoAnim = rc.NoAnim,
                    Opacity = rc.Opacity,
                    BorderColor = rc.BorderColor,
                    BorderSize = rc.BorderSize,
                    Size = ParsePair(rc.Size),
                    Move = ParsePair(rc.Move),
                };
                rules.Add(rule);
            }
            catch (Exception ex)
            {
                Logger.Instance.Warn($"Invalid window rule: {ex.Message}");
            }
        }
        _windowRuleEngine.SetRules(rules);
    }

    /// <summary>
    /// Apply evaluated window rule effects to a managed window.
    /// </summary>
    private void ApplyWindowRuleResult(ManagedWindow window, WindowRuleResult result)
    {
        try
        {
            // Opacity (via WS_EX_LAYERED + SetLayeredWindowAttributes)
            if (result.Opacity.HasValue)
            {
                byte alpha = (byte)Math.Clamp((int)(result.Opacity.Value * 255), 0, 255);
                int exStyle = NativeMethods.GetWindowLong(
                    window.Handle, NativeMethods.GWL_EXSTYLE);
                NativeMethods.SetWindowLong(
                    window.Handle, NativeMethods.GWL_EXSTYLE,
                    exStyle | (int)NativeMethods.WS_EX_LAYERED);
                NativeMethods.SetLayeredWindowAttributes(
                    window.Handle, 0, alpha, NativeMethods.LWA_ALPHA);
                Logger.Instance.Debug($"Window rule: opacity {result.Opacity.Value:F2} applied to {window.ProcessName}");
            }

            // Size
            if (result.Size.HasValue)
            {
                var (w, h) = result.Size.Value;
                NativeMethods.SetWindowPos(
                    window.Handle, IntPtr.Zero, 0, 0, w, h,
                    NativeMethods.SWP_NOMOVE |
                    NativeMethods.SWP_NOZORDER);
            }

            // Move
            if (result.Move.HasValue)
            {
                var (x, y) = result.Move.Value;
                NativeMethods.SetWindowPos(
                    window.Handle, IntPtr.Zero, x, y, 0, 0,
                    NativeMethods.SWP_NOSIZE |
                    NativeMethods.SWP_NOZORDER);
            }

            // Float (remove from tiling — Hyprland togglefloating)
            if (result.Float == true)
            {
                _dispatcher.ToggleFloat();
            }

            // Workspace assignment
            if (result.Workspace.HasValue)
            {
                // Workspaces are Windows virtual desktops now, and sending a new window to
                // another one would switch the desktop under the user every time the
                // program opens. The setting is kept readable but does nothing.
                Logger.Instance.WarnOnce("rule-workspace",
                    "A window rule sets \"workspace\": this is no longer supported and is ignored (workspaces are Windows virtual desktops).");
            }

            // Center on screen
            if (result.Center == true)
            {
                NativeMethods.GetWindowRect(window.Handle, out var rect);
                int ww = rect.Right - rect.Left;
                int wh = rect.Bottom - rect.Top;
                var mon = _monitorManager.GetMonitorForWindow(window.Handle) ?? _monitorManager.GetByIndex(0);
                if (mon != null)
                {
                    int cx = mon.WorkArea.Left + (mon.WorkArea.Right - mon.WorkArea.Left - ww) / 2;
                    int cy = mon.WorkArea.Top + (mon.WorkArea.Bottom - mon.WorkArea.Top - wh) / 2;
                    NativeMethods.SetWindowPos(
                        window.Handle, IntPtr.Zero, cx, cy, 0, 0,
                        NativeMethods.SWP_NOSIZE |
                        NativeMethods.SWP_NOZORDER);
                }
            }

            // Fullscreen
            if (result.Fullscreen == true)
            {
                _dispatcher.ToggleFullscreen();
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Warn($"Error applying window rule to {window.ProcessName}: {ex.Message}");
        }
    }

    private void UpdateInactiveOpacity(IntPtr activeHwnd, double inactiveOpacity)
    {
        if (inactiveOpacity >= 1.0) return;

        try
        {
            var monIdx = _workspaceManager.GetFocusedMonitorIndex();
            var activeWs = _workspaceManager.GetActiveWorkspace(monIdx);
            if (activeWs == null) return;

            byte inactiveAlpha = (byte)Math.Clamp((int)(inactiveOpacity * 255), 30, 255);

            foreach (var w in activeWs.Windows)
            {
                if (w.Handle == activeHwnd)
                {
                    // Restore full opacity on active window
                    NativeMethods.SetLayeredWindowAttributes(
                        w.Handle, 0, 255, NativeMethods.LWA_ALPHA);
                }
                else if (!w.IsFullscreen)
                {
                    // Apply inactive dimming
                    int exStyle = NativeMethods.GetWindowLong(
                        w.Handle, NativeMethods.GWL_EXSTYLE);
                    if ((exStyle & (int)NativeMethods.WS_EX_LAYERED) == 0)
                    {
                        NativeMethods.SetWindowLong(
                            w.Handle, NativeMethods.GWL_EXSTYLE,
                            exStyle | (int)NativeMethods.WS_EX_LAYERED);
                    }
                    NativeMethods.SetLayeredWindowAttributes(
                        w.Handle, 0, inactiveAlpha, NativeMethods.LWA_ALPHA);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Debug($"Inactive opacity error: {ex.Message}");
        }
    }

    private static System.Text.RegularExpressions.Regex? ToRegex(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return null;
        return new System.Text.RegularExpressions.Regex(pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.Compiled);
    }

    private static (int, int)? ParsePair(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split('x', 'X', ',', ' ');
        if (parts.Length >= 2 &&
            int.TryParse(parts[0].Trim(), out int a) &&
            int.TryParse(parts[1].Trim(), out int b))
            return (a, b);
        return null;
    }
}
