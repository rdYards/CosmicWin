using System.Diagnostics;
using CosmicWin.Core.Configuration;
using CosmicWin.Core.Interop;
using CosmicWin.Layout;

namespace CosmicWin.Core;

/// <summary>
/// Dispatches window management actions (focus, move, close, toggle float, fullscreen, etc.)
/// in response to keybind triggers.
/// </summary>
public sealed class WindowDispatcher
{
    private readonly WindowTracker _windowTracker;
    private readonly WorkspaceManager _workspaceManager;
    private readonly TilingEngine _tilingEngine;
    private readonly MonitorManager _monitorManager;
    private string _terminalCommand = "wt.exe";
    private string _workspaceMode = "virtual"; // "virtual" or "monitor_bound"
    private readonly Dictionary<IntPtr, bool> _fullscreenWasFloating = new();
    private readonly Dictionary<(int MonitorIndex, int WorkspaceId), HashSet<IntPtr>> _minimizeAllBatches = new();
    private (int MonitorIndex, int WorkspaceId)? _lastMinimizeAllWorkspace;

    public WindowDispatcher(
        WindowTracker windowTracker,
        WorkspaceManager workspaceManager,
        TilingEngine tilingEngine,
        MonitorManager monitorManager)
    {
        _windowTracker = windowTracker;
        _workspaceManager = workspaceManager;
        _tilingEngine = tilingEngine;
        _monitorManager = monitorManager;
    }

    public void SetTerminalCommand(string command) => _terminalCommand = command;
    public void SetWorkspaceMode(string mode) => _workspaceMode = mode;

    // ──────────────── Focus Navigation ────────────────

    public void FocusLeft() => FocusInDirection(-1, 0);
    public void FocusRight() => FocusInDirection(1, 0);
    public void FocusUp() => FocusInDirection(0, -1);
    public void FocusDown() => FocusInDirection(0, 1);

    /// <summary>
    /// Move focus to the nearest window in the given direction — Hyprland-style edge-biased scoring.
    /// Uses DWM extended frame bounds (visual rect without shadow) for accurate hit testing,
    /// same approach as Komorebi's window_rect().
    /// </summary>
    private void FocusInDirection(int dx, int dy)
    {
        try
        {
            var fgHwnd = NativeMethods.GetForegroundWindow();
            Logger.Instance.Debug($"FocusInDirection({dx},{dy}) — foreground={fgHwnd}");

            // Tiled windows: follow the tiling tree (walks stack tabs, then bordering tiles).
            var fgWs = _workspaceManager.FindWorkspaceForWindow(fgHwnd);
            if (fgWs != null && fgWs.Layout.Contains(fgHwnd))
            {
                var target = _tilingEngine.FocusTarget(fgWs, fgHwnd, ToDirection(dx, dy));
                if (target != IntPtr.Zero)
                {
                    FocusWindow(target);
                    return;
                }
            }

            // Edge of the tree, or a floating window: nearest window by geometry,
            // which also reaches floating windows and other monitors.
            var focusedRect = GetVisualRect(fgHwnd);
            if (focusedRect.Width <= 0) return;

            var candidates = new List<ManagedWindow>();
            var monitors = _monitorManager.Monitors;
            for (int i = 0; i < monitors.Count; i++)
            {
                var ws = _workspaceManager.GetActiveWorkspace(monitors[i].Index);
                if (ws == null) continue;
                for (int j = 0; j < ws.Windows.Count; j++)
                {
                    var w = ws.Windows[j];
                    if (w.Handle == fgHwnd) continue;
                    if (!NativeMethods.IsWindow(w.Handle)) continue;
                    if (!NativeMethods.IsWindowVisible(w.Handle)) continue;
                    w.IsMinimized = NativeMethods.IsIconic(w.Handle);
                    if (w.IsMinimized) continue;
                    w.RefreshBounds();
                    if (w.Bounds.Left < -5000 || w.Bounds.Top < -5000) continue;
                    // Background tabs of a stack are covered by the front one: skip them.
                    var tile = ws.Layout.FindTile(w.Handle);
                    if (tile != null && tile.Active != w.Handle) continue;
                    candidates.Add(w);
                }
            }

            Logger.Instance.Debug($"FocusInDirection({dx},{dy}): {candidates.Count} candidates across all monitors");
            if (candidates.Count == 0) return;

            ManagedWindow? best = null;
            double bestScore = double.MaxValue;

            foreach (var candidate in candidates)
            {
                var cb = GetVisualRect(candidate.Handle);

                if (cb.Left < -5000 || cb.Top < -5000) continue;
                if (cb.Width <= 0 || cb.Height <= 0) continue;

                // ── Hyprland-style direction check ──────────────────────────────
                // Use EDGE distances rather than center-to-center.
                // Direction is satisfied when the candidate's leading edge
                // is strictly past the focused window's trailing edge in that axis.
                bool inDirection;
                int primaryGap;    // pixels between the two facing edges (can be 0 for adjacent)
                int perpendicular; // off-axis offset between centers

                if (dx != 0)
                {
                    int focusedEdge  = dx > 0 ? focusedRect.Right  : focusedRect.Left;
                    int candidatEdge = dx > 0 ? cb.Left             : cb.Right;
                    int relEdge      = (candidatEdge - focusedEdge) * dx; // positive = in direction
                    inDirection = relEdge > -8; // allow 8px overlap tolerance for adjacent tiles
                    primaryGap  = Math.Max(0, relEdge);
                    perpendicular = Math.Abs(cb.CenterY - focusedRect.CenterY);
                }
                else
                {
                    int focusedEdge  = dy > 0 ? focusedRect.Bottom : focusedRect.Top;
                    int candidatEdge = dy > 0 ? cb.Top              : cb.Bottom;
                    int relEdge      = (candidatEdge - focusedEdge) * dy;
                    inDirection = relEdge > -8;
                    primaryGap  = Math.Max(0, relEdge);
                    perpendicular = Math.Abs(cb.CenterX - focusedRect.CenterX);
                }

                if (!inDirection) continue;

                // Score = gap to the facing edge  +  perpendicular offset (weighted)
                // This mirrors Hyprland's "closest in direction" heuristic:
                // windows directly in line are always preferred over diagonal ones.
                double score = primaryGap + perpendicular * 1.5;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }

            if (best == null)
            {
                Logger.Instance.Debug("FocusInDirection: no candidate in direction, staying put");
                return;
            }

            FocusWindow(best.Handle);

            Logger.Instance.Debug($"Focus moved to: {best}");
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in FocusInDirection", ex);
        }
    }

    // ──────────────── Window Moving ────────────────

    public void MoveLeft() => SwapInDirection(-1, 0);
    public void MoveRight() => SwapInDirection(1, 0);
    public void MoveUp() => SwapInDirection(0, -1);
    public void MoveDown() => SwapInDirection(0, 1);

    // ──────────────── Tile operations ────────────────

    /// <summary>Raised when the window marked for swapping changes (Zero = no mark).</summary>
    public event Action<IntPtr>? SwapMarkChanged;

    /// <summary>Raised after auto-tiling was switched on or off for a workspace.</summary>
    public event Action<Workspace>? TilingToggled;

    private IntPtr _swapMark;

    /// <summary>
    /// Flip the group holding the focused window between side by side and top to bottom
    /// (COSMIC Super+O).
    /// </summary>
    public void ToggleOrientation() =>
        OnFocusedTile("ToggleOrientation", (ws, hwnd) => _tilingEngine.ToggleOrientation(ws, hwnd));

    /// <summary>
    /// Turn the focused tile into a stack (tabbed group) or dissolve the stack it is in
    /// (COSMIC Super+S). New windows opened while a stack is focused join it as tabs.
    /// </summary>
    public void ToggleStack() =>
        OnFocusedTile("ToggleStack", (ws, hwnd) => _tilingEngine.ToggleStack(ws, hwnd));

    private void OnFocusedTile(string name, Func<Workspace, IntPtr, bool> operation)
    {
        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return;
            var ws = _workspaceManager.FindWorkspaceForWindow(hwnd);
            if (ws == null || !ws.Layout.Contains(hwnd)) return;

            if (operation(ws, hwnd))
            {
                _tilingEngine.TileWorkspace(ws, animate: false);
                Logger.Instance.Debug($"{name} on window {hwnd}");
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Error($"Error in {name}", ex);
        }
    }

    /// <summary>
    /// Switch auto-tiling on or off for the active workspace (COSMIC Super+Y). When off,
    /// windows stay where they are and are no longer moved; when switched back on, the
    /// workspace's windows are tiled again.
    /// </summary>
    public void ToggleTiling() => ToggleTiling(_workspaceManager.GetFocusedMonitorIndex());

    /// <summary>Same, for the active workspace of a given monitor (used by the tray menu).</summary>
    public void ToggleTiling(int monIdx)
    {
        try
        {
            var ws = _workspaceManager.GetActiveWorkspace(monIdx);
            if (ws == null) return;

            ws.TilingEnabled = !ws.TilingEnabled;
            ClearSwapMark();
            _tilingEngine.SyncTree(ws);
            _tilingEngine.TileWorkspace(ws, animate: true);
            Logger.Instance.Info($"Workspace {ws.Id} on monitor {monIdx}: tiling {(ws.TilingEnabled ? "on" : "off")}");
            TilingToggled?.Invoke(ws);
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in ToggleTiling", ex);
        }
    }

    /// <summary>
    /// Swap (hold COSMIC Super+X): marks the focused window. The arrows then move the focus
    /// to the window it should trade places with, and <see cref="EndSwap"/> does the rest.
    /// </summary>
    public void BeginSwap()
    {
        ClearSwapMark();
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd != IntPtr.Zero && IsTiled(hwnd)) SetSwapMark(hwnd);
    }

    /// <summary>The swap keys were released: trade places with the window that has the focus now.</summary>
    public void EndSwap()
    {
        var marked = _swapMark;
        ClearSwapMark();
        if (marked != IntPtr.Zero) Swap(marked, NativeMethods.GetForegroundWindow());
    }

    /// <summary>
    /// The same in two steps, for the command line where no key can be held: the first call
    /// marks the focused window, the next one swaps it with the window focused then.
    /// </summary>
    public void SwapWithMarked()
    {
        if (_swapMark != IntPtr.Zero && IsTiled(_swapMark)) EndSwap();
        else BeginSwap();
    }

    private bool IsTiled(IntPtr hwnd) =>
        _workspaceManager.FindWorkspaceForWindow(hwnd) is { } ws && ws.Layout.Contains(hwnd);

    /// <summary>Exchange two tiled windows, on the same monitor or not. The first keeps the focus.</summary>
    private void Swap(IntPtr window, IntPtr other)
    {
        try
        {
            if (window == other || !IsTiled(window) || !IsTiled(other)) return;
            var ws = _workspaceManager.FindWorkspaceForWindow(window)!;
            var otherWs = _workspaceManager.FindWorkspaceForWindow(other)!;

            if (ws == otherWs)
            {
                if (!_tilingEngine.SwapWindows(ws, window, other)) return;
            }
            else
            {
                if (ws.DesktopId != otherWs.DesktopId || ws.MonitorIndex == otherWs.MonitorIndex) return;
                _workspaceManager.MoveWindowToMonitor(window, otherWs.MonitorIndex, fireRetile: false);
                _workspaceManager.MoveWindowToMonitor(other, ws.MonitorIndex, fireRetile: false);
                ws.Layout.Replace(window, other);
                otherWs.Layout.Replace(other, window);
                _tilingEngine.TileWorkspace(otherWs, animate: true);
            }
            _tilingEngine.TileWorkspace(ws, animate: true);
            NativeMethods.ForceForegroundWindow(window);
            Logger.Instance.Debug($"Swapped {window} with {other}");
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error swapping windows", ex);
        }
    }

    private void SetSwapMark(IntPtr hwnd)
    {
        _swapMark = hwnd;
        SwapMarkChanged?.Invoke(hwnd);
    }

    /// <summary>The window was closed: it can no longer be swapped.</summary>
    public void ForgetSwapMark(IntPtr hwnd)
    {
        if (_swapMark == hwnd) ClearSwapMark();
    }

    private void ClearSwapMark()
    {
        if (_swapMark == IntPtr.Zero) return;
        _swapMark = IntPtr.Zero;
        SwapMarkChanged?.Invoke(IntPtr.Zero);
    }

    private static Direction ToDirection(int dx, int dy) =>
        dx < 0 ? Direction.Left : dx > 0 ? Direction.Right : dy < 0 ? Direction.Up : Direction.Down;

    /// <summary>Focus a window and bring the pointer along.</summary>
    private void FocusWindow(IntPtr hwnd)
    {
        NativeMethods.ForceForegroundWindow(hwnd);
        _workspaceManager.UpdateFocus(hwnd);
        var rect = GetVisualRect(hwnd);
        if (rect.Width > 0)
            NativeMethods.SetCursorPos(rect.CenterX, rect.CenterY);
    }

    // ──────────────── Window Resizing ────────────────

    /// <summary>
    /// Grow (outward) or shrink (inward) the focused window's tile by moving one border the
    /// way <paramref name="arrow"/> points (COSMIC: hold Super+R or Super+Shift+R and press
    /// an arrow): growing pushes that side out, shrinking pulls the opposite side in. The
    /// workspace retiles at once, without animation,
    /// so that key-repeats always act on the layout as it is now.
    /// </summary>
    public void Resize(CosmicWin.Layout.Direction arrow, bool outward)
    {
        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return;

            int monIdx = _workspaceManager.GetFocusedMonitorIndex();
            var ws = _workspaceManager.GetActiveWorkspace(monIdx);
            if (ws == null) return;

            var edge = arrow.ResizedEdge(outward);
            if (_tilingEngine.ResizeEdge(ws, hwnd, edge, outward))
            {
                _tilingEngine.TileWorkspace(ws, animate: false);
                Logger.Instance.Debug($"Resized window {hwnd}: {edge} edge {(outward ? "outward" : "inward")}");
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in Resize", ex);
        }
    }

    /// <summary>
    /// The tile <see cref="Resize"/> would act on now, with the edges that can move and
    /// the DPI it is shown at. Null when the focused window is not tiled.
    /// </summary>
    public (CosmicWin.Layout.Rect Area, IReadOnlyList<CosmicWin.Layout.Direction> Edges, uint Dpi)? ResizeTarget()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        var ws = _workspaceManager.GetActiveWorkspace(_workspaceManager.GetFocusedMonitorIndex());
        var tile = ws?.Layout.FindTile(hwnd);
        if (ws == null || tile == null) return null;

        var edges = Enum.GetValues<CosmicWin.Layout.Direction>().Where(d => ws.Layout.CanMoveEdge(hwnd, d)).ToList();
        return (tile.WindowRect, edges, NativeMethods.GetDpiForWindow(hwnd));
    }

    /// <summary>
    /// Move the focused window in the given direction, COSMIC-style:
    /// · Within the workspace: through the tiling tree (see LayoutTree.Move).
    /// · At the edge of the tree: to the adjacent monitor's active workspace.
    /// </summary>
    private void SwapInDirection(int dx, int dy)
    {
        try
        {
            var fgHwnd = NativeMethods.GetForegroundWindow();
            var currentRect = GetVisualRect(fgHwnd);
            if (currentRect.Width <= 0) return;

            int monIdx = _workspaceManager.GetFocusedMonitorIndex();
            var ws    = _workspaceManager.GetActiveWorkspace(monIdx);
            if (ws == null) return;

            // ── 1. Move through the tiling tree: trade places with a neighbour, join a
            //       stack or group, or step out of the current group ──────────────
            if (_tilingEngine.MoveWindow(ws, fgHwnd, ToDirection(dx, dy)))
            {
                _tilingEngine.TileWorkspace(ws, animate: true); // when switched on in the settings
                NativeMethods.ForceForegroundWindow(fgHwnd);
                Logger.Instance.Debug($"Moved window {fgHwnd} within workspace {ws.Id}");
                return;
            }

            // ── 2. No candidate on this workspace → move to adjacent monitor ────
            var adjMon = GetAdjacentMonitor(monIdx, dx, dy);
            if (adjMon == null) return;

            // Capture source workspace now (before the move changes ownership).
            var sourceWs = ws;
            var targetWs = _workspaceManager.GetActiveWorkspace(adjMon.Index);
            if (targetWs == null) return;

            // Transfer the window's workspace/monitor membership.
            // fireRetile:false — we handle retiling explicitly below (animate:false is required
            // so that ForceForegroundWindow finds windows at their final positions)
            _workspaceManager.MoveWindowToMonitor(fgHwnd, adjMon.Index, fireRetile: false);

            // Retile both workspaces immediately — no animation.
            // This settles all window positions before ForceForeground is called,
            // avoiding the "window still mid-animation when focused" glitch.
            _tilingEngine.RebuildTree(sourceWs);
            _tilingEngine.TileWorkspace(sourceWs, animate: false);
            _tilingEngine.EnterWorkspace(targetWs, fgHwnd, ToDirection(dx, dy));
            _tilingEngine.TileWorkspace(targetWs, animate: false);

            NativeMethods.ForceForegroundWindow(fgHwnd);
            Logger.Instance.Debug($"Moved window to monitor {adjMon.Index}");
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in SwapInDirection", ex);
        }
    }

    // ──────────────── Window Actions ────────────────

    /// <summary>
    /// Close the currently focused window.
    /// Proactively removes the window from the tiling tree so tiling is immediately
    /// clean, then sends WM_CLOSE. If the window survives (save dialog, etc.),
    /// the foreground hook's late-discovery code will re-add it automatically.
    /// Only force-kills if the window is truly hung (IsHungAppWindow).
    /// </summary>
    public void CloseWindow()
    {
        try
        {
            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground == IntPtr.Zero) return;

            var hwnd = ResolveCloseTarget(foreground);
            if (hwnd == IntPtr.Zero) return;

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            bool allowForceKill = ShouldAllowForceKillFallback(hwnd, pid);

            // Proactive removal: take the window out of the tiling tree and workspace
            // BEFORE sending WM_CLOSE. This eliminates "ghost node" bugs where the
            // closing window's leaf persists in the tree during the close animation
            // or while a save dialog is shown.
            _windowTracker.UntrackWindow(hwnd);
            _workspaceManager.RemoveWindow(hwnd);

            NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            Logger.Instance.Debug($"Sent WM_CLOSE to {hwnd} (pid={pid}, forceKillFallback={allowForceKill}), proactively removed from tiling");


            if (pid != 0)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(2000);
                    if (!NativeMethods.IsWindow(hwnd)) return;

                    // Owned dialog might ignore WM_CLOSE while owner is waiting;
                    // ask the owner to close once before escalating.
                    var owner = NativeMethods.GetOwner(hwnd);
                    if (owner != IntPtr.Zero && NativeMethods.IsWindow(owner))
                    {
                        NativeMethods.PostMessage(owner, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    }

                    // Only force-kill if the window is truly not responding.
                    // If it's alive but responsive (e.g. showing a save dialog),
                    // leave it alone — user is interacting with it.
                    if (!NativeMethods.IsHungAppWindow(hwnd))
                    {
                        Logger.Instance.Warn($"Window {hwnd} ignored WM_CLOSE but is still responsive; skipping force-kill");
                        return;
                    }

                    if (!allowForceKill)
                    {
                        Logger.Instance.Warn($"Window {hwnd} is hung but force-kill is disabled for this process type");
                        return;
                    }

                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        proc.Kill();
                        Logger.Instance.Info($"Force-killed hung process {proc.ProcessName} (pid={pid})");
                    }
                    catch (ArgumentException) { /* already exited */ }
                    catch (Exception ex) { Logger.Instance.Error($"Error force-killing pid {pid}", ex); }
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error closing window", ex);
        }
    }

    /// <summary>
    /// Toggle floating state for the focused window.
    /// </summary>
    public void ToggleFloat()
    {
        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            var window = _windowTracker.GetWindow(hwnd);
            if (window == null) return;

            int monIdx = _workspaceManager.GetFocusedMonitorIndex();
            var ws = _workspaceManager.GetActiveWorkspace(monIdx);
            if (ws == null) return;

            window.IsFloating = !window.IsFloating;

            if (window.IsFloating)
            {
                // Remove from tiling tree, restore saved bounds
                _tilingEngine.RemoveWindow(ws, hwnd);

                if (window.SavedBounds.HasValue)
                {
                    TilingEngine.ApplyWindowPosition(hwnd, window.SavedBounds.Value);
                }
                else
                {
                    // Center on monitor at 60% size
                    var mon = _monitorManager.GetByIndex(monIdx);
                    if (mon != null)
                    {
                        var wa = mon.EffectiveWorkArea;
                        int w = (int)(wa.Width * 0.6);
                        int h = (int)(wa.Height * 0.6);
                        int x = wa.Left + (wa.Width - w) / 2;
                        int y = wa.Top + (wa.Height - h) / 2;
                        TilingEngine.ApplyWindowPosition(hwnd, new NativeMethods.RECT(x, y, x + w, y + h));
                    }
                }

                Logger.Instance.Info($"Window {hwnd} set to floating");
            }
            else
            {
                // Save current bounds, add back to tiling tree
                NativeMethods.GetWindowRect(hwnd, out var rect);
                window.SavedBounds = rect;
                _tilingEngine.AddWindow(ws, hwnd);
                Logger.Instance.Info($"Window {hwnd} set to tiled");
            }

            _tilingEngine.TileWorkspace(ws);
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error toggling float", ex);
        }
    }

    /// <summary>
    /// Toggle fullscreen for the focused window.
    /// </summary>
    public void ToggleFullscreen()
    {
        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            var window = _windowTracker.GetWindow(hwnd);
            if (window == null) return;

            int monIdx = _workspaceManager.GetFocusedMonitorIndex();
            var ws = _workspaceManager.GetActiveWorkspace(monIdx);
            if (ws == null) return;

            bool enteringFullscreen = !window.IsFullscreen;
            if (enteringFullscreen)
            {
                NativeMethods.GetWindowRect(hwnd, out var rect);
                window.SavedBounds = rect;
                _fullscreenWasFloating[hwnd] = window.IsFloating;

                window.WasTopmost = NativeMethods.IsTopmost(hwnd);
                window.IsFullscreen = true;

                // Make fullscreen windows effectively floating for tiling purposes.
                // For tiled windows, remove from BSP and retile remaining windows.
                if (!window.IsFloating)
                {
                    _tilingEngine.RemoveWindow(ws, hwnd);
                    _tilingEngine.TileWorkspace(ws, animate: false);
                }
                window.IsFloating = true;

                // Fill the entire monitor bounds for true fullscreen (covers top bar)
                var mon = _monitorManager.GetByIndex(monIdx);
                if (mon != null)
                {
                    var fs = mon.Bounds;
                    TilingEngine.ApplyWindowPosition(hwnd, fs);
                    // Above the taskbar, for as long as it has focus (UpdateFullscreenLayers)
                    NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 
                        fs.Left, fs.Top, fs.Width, fs.Height,
                        NativeMethods.SWP_NOACTIVATE);
                }

                Logger.Instance.Info($"Window {hwnd} set to fullscreen");
            }
            else
            {
                window.IsFullscreen = false;
                bool wasFloatingBeforeFullscreen = _fullscreenWasFloating.TryGetValue(hwnd, out var wasFloating) && wasFloating;
                _fullscreenWasFloating.Remove(hwnd);

                // Restore from topmost
                if (!window.WasTopmost) SetLayer(hwnd, NativeMethods.HWND_NOTOPMOST);

                if (window.SavedBounds.HasValue)
                    TilingEngine.ApplyWindowPosition(hwnd, window.SavedBounds.Value);

                if (wasFloatingBeforeFullscreen)
                {
                    // Return to floating mode and keep pre-fullscreen bounds.
                    window.IsFloating = true;
                }
                else
                {
                    // Return to tiled mode and reinsert into the tiling tree.
                    window.IsFloating = false;
                    _tilingEngine.SyncTree(ws);
                    _tilingEngine.AddWindow(ws, hwnd);
                    _tilingEngine.TileWorkspace(ws, animate: false);
                }

                Logger.Instance.Info($"Window {hwnd} exited fullscreen");
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error toggling fullscreen", ex);
        }
    }

    /// <summary>
    /// Keep fullscreen windows above the taskbar only while they are in use: once another
    /// window on the same monitor has focus, that one has to be able to come in front.
    /// </summary>
    public void UpdateFullscreenLayers(IntPtr focused)
    {
        if (focused == IntPtr.Zero) return;
        var fullscreen = _windowTracker.Windows.Where(w => w.IsFullscreen && !w.WasTopmost).ToList();
        if (fullscreen.Count == 0) return;

        // The desktop is below everything: a window put behind it would be out of sight.
        if (NativeMethods.GetWindowClassName(focused) is "Progman" or "WorkerW") return;

        var root = NativeMethods.GetAncestor(focused, NativeMethods.GA_ROOTOWNER);
        var focusedMonitor = NativeMethods.MonitorFromWindow(focused, NativeMethods.MONITOR_DEFAULTTONEAREST);

        foreach (var w in fullscreen)
        {
            if (!NativeMethods.IsWindow(w.Handle) || NativeMethods.IsIconic(w.Handle)) continue;

            bool onTop = FullscreenStaysOnTop(
                hasFocus: w.Handle == focused || w.Handle == root,
                sameMonitor: NativeMethods.MonitorFromWindow(w.Handle, NativeMethods.MONITOR_DEFAULTTONEAREST) == focusedMonitor);
            if (onTop == NativeMethods.IsTopmost(w.Handle)) continue;

            SetLayer(w.Handle, onTop ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST);
            if (!onTop)
            {
                // That left it above all normal windows, the focused one included. Behind the
                // owner of a dialog, so the two stay together.
                var front = root != IntPtr.Zero && NativeMethods.IsWindowVisible(root) ? root : focused;
                if (!NativeMethods.IsTopmost(front)) SetLayer(w.Handle, front);
            }
            Logger.Instance.Debug($"Fullscreen window {w.Handle} {(onTop ? "above the taskbar" : "behind the focused window")}");
        }
    }

    /// <summary>A fullscreen window on another monitor than the focus is in nobody's way.</summary>
    public static bool FullscreenStaysOnTop(bool hasFocus, bool sameMonitor) => hasFocus || !sameMonitor;

    private static void SetLayer(IntPtr hwnd, IntPtr insertAfter) =>
        NativeMethods.SetWindowPosChecked(hwnd, insertAfter, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE, "fullscreen layer");

    // ──────────────── Workspace / Monitor Switching ────────────────

    /// <summary>Set by the app: look again soon at which desktop is in view.</summary>
    public Action? RequestDesktopSync { get; set; }

    /// <summary>Something the user should be told (shown as a notification by the app).</summary>
    public event Action<string>? UserNotice;

    /// <summary>
    /// Switch to workspace N. In monitor_bound mode, this focuses Monitor N. Otherwise
    /// workspace N is Windows virtual desktop N, and Windows does the switching.
    /// </summary>
    public void SwitchToWorkspace(int workspaceIndex)
    {
        ClearSwapMark();
        if (_workspaceMode.Equals("monitor_bound", StringComparison.OrdinalIgnoreCase))
        {
            // Workspace N = Monitor N: focus a window on that monitor
            FocusMonitor(workspaceIndex);
            return;
        }

        if (PlanRoute(workspaceIndex) is not { } route) return;
        WhenModifiersReleased(() =>
        {
            PressRoute(route);
            RequestDesktopSync?.Invoke();
        });
    }

    /// <summary>
    /// Move focused window to workspace N. In monitor_bound mode, moves to Monitor N.
    /// Otherwise the window is taken to Windows virtual desktop N and the view goes with it.
    /// </summary>
    public void MoveToWorkspace(int workspaceIndex)
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return;

        if (_workspaceMode.Equals("monitor_bound", StringComparison.OrdinalIgnoreCase))
        {
            int sourceMonIdx = _workspaceManager.GetFocusedMonitorIndex();
            var sourceWs     = _workspaceManager.GetActiveWorkspace(sourceMonIdx);
            var targetWs = _workspaceManager.GetActiveWorkspace(workspaceIndex);
            _workspaceManager.MoveWindowToMonitor(hwnd, workspaceIndex, fireRetile: false);

            if (sourceWs != null)
            {
                _tilingEngine.RebuildTree(sourceWs);
                _tilingEngine.TileWorkspace(sourceWs, animate: false);
            }
            if (targetWs != null)
            {
                _tilingEngine.RebuildTree(targetWs);
                _tilingEngine.TileWorkspace(targetWs, animate: false);
            }

            NativeMethods.ForceForegroundWindow(hwnd);
            return;
        }

        // Only windows CosmicWin manages are carried; the shell's own windows stay put.
        if (_windowTracker.GetWindow(hwnd) == null) return;
        if (_carrying != IntPtr.Zero) return; // one at a time
        if (PlanRoute(workspaceIndex) is not { } route) return;

        var order = VirtualDesktops.Order();
        Guid? target = workspaceIndex < order.Count ? order[workspaceIndex] : null;
        Guid start = _workspaceManager.CurrentDesktop;

        WhenModifiersReleased(() => CarryToDesktop(hwnd, route, start, target));
    }

    // ──────────────── Windows virtual desktops ────────────────

    private IntPtr _carrying;

    /// <summary>
    /// The native key presses that lead to desktop N, or null if there is nothing to do or
    /// no way to tell (logged).
    /// </summary>
    private (int Steps, int Create)? PlanRoute(int desktopIndex)
    {
        var route = VirtualDesktops.Route(VirtualDesktops.Order(), _workspaceManager.CurrentDesktop, desktopIndex);
        if (route == null)
        {
            Logger.Instance.Warn($"Cannot go to desktop {desktopIndex + 1}: Windows does not say where the current desktop is in the list");
            return null;
        }
        return route is (0, 0) ? null : route;
    }

    /// <summary>Press Windows' own desktop shortcuts: Win+Ctrl+Left/Right to step, Win+Ctrl+D to add one.</summary>
    private static void PressRoute((int Steps, int Create) route)
    {
        for (int i = 0; i < route.Create; i++)
            KeyboardHook.SendWinCombo('D', KeybindParser.Modifiers.Ctrl);

        int arrow = route.Steps > 0 ? NativeMethods.VK_RIGHT : NativeMethods.VK_LEFT;
        for (int i = 0; i < Math.Abs(route.Steps); i++)
            KeyboardHook.SendWinCombo(arrow, KeybindParser.Modifiers.Ctrl);

        Logger.Instance.Debug($"Asked Windows for a desktop change: {route.Steps} step(s), {route.Create} new");
    }

    /// <summary>
    /// Take a window along to another desktop. Windows offers no call that moves another
    /// program's window between desktops, but it places a window that becomes visible on
    /// the desktop in view: so the window is hidden, Windows is asked to switch, and the
    /// window is shown again there. Whatever happens, the window is shown again.
    /// </summary>
    private void CarryToDesktop(IntPtr hwnd, (int Steps, int Create) route, Guid start, Guid? target)
    {
        var window = _windowTracker.GetWindow(hwnd);
        if (window == null || !NativeMethods.IsWindow(hwnd)) return;

        _carrying = hwnd;
        // Out of its layout first: the tiles it leaves close up, and no retile in the
        // meantime can show the window again before Windows has switched.
        _workspaceManager.RemoveWindow(hwnd);
        window.HiddenByCosmicWin = true;
        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
        PressRoute(route);

        bool Arrived()
        {
            var now = VirtualDesktops.CurrentFromRegistry();
            if (now == null) return false;              // cannot tell: wait out the time limit
            return target != null ? now == target : now != start;
        }

        Poll(Arrived, minimumMs: 150, timeoutMs: 1500, then: () =>
        {
            try
            {
                if (!NativeMethods.IsWindow(hwnd)) return;
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
                window.HiddenByCosmicWin = false;
                _workspaceManager.AddWindowToActiveWorkspace(window); // joins the layout of the desktop it is on now
                NativeMethods.ForceForegroundWindow(hwnd);

                if (VirtualDesktops.IsOnCurrent(hwnd) == false)
                {
                    Logger.Instance.Warn($"Window {hwnd} stayed on its desktop: this Windows version does not re-home a window that is shown again");
                    UserNotice?.Invoke("Windows kept that window on its desktop. It can be moved in Task View (Win+Tab).");
                }
                else
                {
                    Logger.Instance.Info($"Took window {hwnd} to another desktop");
                }
            }
            finally
            {
                _carrying = IntPtr.Zero;
                RequestDesktopSync?.Invoke();
            }
        });
    }

    /// <summary>
    /// Run an action once Shift, Ctrl and Alt are up. The native shortcuts pressed for the
    /// user mean something else while one of those is still physically held (the shortcut
    /// that got us here usually includes one).
    /// </summary>
    private void WhenModifiersReleased(Action action)
    {
        static bool Down(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;
        Poll(() => !Down(NativeMethods.VK_SHIFT) && !Down(NativeMethods.VK_CONTROL) && !Down(NativeMethods.VK_MENU),
            minimumMs: 0, timeoutMs: 1500, then: action, giveUp: true);
    }

    /// <summary>
    /// Check a condition every 30 ms on the UI thread and run <paramref name="then"/> once
    /// it holds and at least <paramref name="minimumMs"/> have passed. After
    /// <paramref name="timeoutMs"/> it runs anyway, unless <paramref name="giveUp"/> is set.
    /// </summary>
    private static void Poll(Func<bool> ready, int minimumMs, int timeoutMs, Action then, bool giveUp = false)
    {
        long started = Environment.TickCount64;
        if (minimumMs == 0 && ready()) { then(); return; }

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            long elapsed = Environment.TickCount64 - started;
            bool timedOut = elapsed >= timeoutMs;
            if (!timedOut && (elapsed < minimumMs || !ready())) return;

            timer.Stop();
            if (timedOut && giveUp)
            {
                Logger.Instance.Debug("Desktop shortcut dropped: a modifier key stayed down");
                return;
            }
            try { then(); }
            catch (Exception ex) { Logger.Instance.Error("Error in a delayed desktop action", ex); }
        };
        timer.Start();
    }

    /// <summary>
    /// Toggle the special overlay scratchpad workspace on the currently focused monitor.
    /// </summary>
    public void ToggleSpecialWorkspace()
    {
        int monIdx = _workspaceManager.GetFocusedMonitorIndex();
        _workspaceManager.ToggleSpecialWorkspace(monIdx);
    }

    /// <summary>
    /// Move the active window to the special overlay scratchpad workspace.
    /// </summary>
    public void MoveToSpecialWorkspace()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return;
        _workspaceManager.MoveWindowToSpecialWorkspace(hwnd);
    }

    /// <summary>
    /// Focus the last-focused window on a specific monitor.
    /// </summary>
    private void FocusMonitor(int monitorIndex)
    {
        try
        {
            var mon = _monitorManager.GetByIndex(monitorIndex);
            if (mon == null)
            {
                Logger.Instance.Debug($"FocusMonitor: monitor {monitorIndex} not found");
                return;
            }

            var ws = _workspaceManager.GetActiveWorkspace(monitorIndex);
            if (ws == null) return;

            // Focusing a window that was closed to the tray would open it again.
            if (ws.FocusedWindow != null && NativeMethods.IsWindowVisible(ws.FocusedWindow.Handle))
            {
                NativeMethods.ForceForegroundWindow(ws.FocusedWindow.Handle);
                Logger.Instance.Debug($"Focused monitor {monitorIndex}: {ws.FocusedWindow}");
            }
            else if (ws.Windows.Count > 0)
            {
                var firstVisible = ws.Windows.FirstOrDefault(w =>
                    !w.IsMinimized && NativeMethods.IsWindowVisible(w.Handle));
                if (firstVisible != null)
                {
                    ws.FocusedWindow = firstVisible;
                    NativeMethods.ForceForegroundWindow(firstVisible.Handle);
                    Logger.Instance.Debug($"Focused monitor {monitorIndex}: {firstVisible}");
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Error($"Error focusing monitor {monitorIndex}", ex);
        }
    }

    public void MoveToMonitor(int monitorIndex)
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return;

        int sourceMonIdx = _workspaceManager.GetFocusedMonitorIndex();
        var sourceWs     = _workspaceManager.GetActiveWorkspace(sourceMonIdx);
        var targetWs     = _workspaceManager.GetActiveWorkspace(monitorIndex);

        _workspaceManager.MoveWindowToMonitor(hwnd, monitorIndex, fireRetile: false);

        if (sourceWs != null)
        {
            _tilingEngine.RebuildTree(sourceWs);
            _tilingEngine.TileWorkspace(sourceWs, animate: false);
        }
        if (targetWs != null)
        {
            _tilingEngine.RebuildTree(targetWs);
            _tilingEngine.TileWorkspace(targetWs, animate: false);
        }

        NativeMethods.ForceForegroundWindow(hwnd);
    }

    // ──────────────── Launch Apps ────────────────

    /// <summary>
    /// Minimize all non-minimized windows on the current workspace (SUPER+D).
    /// </summary>
    public void MinimizeAll()
    {
        try
        {
            var ws = ResolveActiveWorkspaceForDesktopAction();
            if (ws == null) return;
            var key = (ws.MonitorIndex, ws.Id);
            _lastMinimizeAllWorkspace = key;

            // Toggle behavior: if we still have a previous minimize-all batch on this workspace,
            // restore that exact batch instead of minimizing again.
            if (_minimizeAllBatches.TryGetValue(key, out var existingBatch) &&
                RestoreWindowBatch(ws, existingBatch) > 0)
            {
                _minimizeAllBatches.Remove(key);
                Logger.Instance.Debug($"MinimizeAll: restored previous batch on workspace {ws.Id}");
                return;
            }

            var newlyMinimized = new HashSet<IntPtr>();
            foreach (var w in ws.Windows)
            {
                if (!w.IsMinimized && NativeMethods.IsWindow(w.Handle)
                    && NativeMethods.IsWindowVisible(w.Handle))
                {
                    NativeMethods.ShowWindow(w.Handle, NativeMethods.SW_MINIMIZE);
                    w.IsMinimized = true;
                    newlyMinimized.Add(w.Handle);
                }
            }

            if (newlyMinimized.Count > 0)
                _minimizeAllBatches[key] = newlyMinimized;
            else
                _minimizeAllBatches.Remove(key);

            Logger.Instance.Debug($"MinimizeAll: minimized {newlyMinimized.Count} window(s) on workspace {ws.Id}");
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in MinimizeAll", ex);
        }
    }

    /// <summary>
    /// Minimize the currently focused window (SUPER+M).
    /// </summary>
    public void MinimizeActiveWindow()
    {
        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return;

            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_MINIMIZE);
            var window = _windowTracker.GetWindow(hwnd);
            if (window != null) window.IsMinimized = true;
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in MinimizeActiveWindow", ex);
        }
    }

    /// <summary>
    /// Restore all minimized windows on the currently active workspace (SUPER+SHIFT+M).
    /// </summary>
    public void RestoreMinimizedOnActiveWorkspace()
    {
        try
        {
            int monIdx = _workspaceManager.GetFocusedMonitorIndex();
            var ws = _workspaceManager.GetActiveWorkspace(monIdx);
            if (ws == null) return;

            int restored = 0;
            foreach (var w in ws.Windows)
            {
                if (!NativeMethods.IsWindowVisible(w.Handle)) continue; // gone, or in the tray
                if (!w.IsMinimized && !NativeMethods.IsIconic(w.Handle)) continue;

                NativeMethods.ShowWindow(w.Handle, NativeMethods.SW_RESTORE);
                w.IsMinimized = false;
                restored++;
            }

            _minimizeAllBatches.Remove((ws.MonitorIndex, ws.Id));
            if (restored > 0)
            {
                _tilingEngine.SyncTree(ws);
                _tilingEngine.TileWorkspace(ws, animate: false);
            }
            Logger.Instance.Debug($"RestoreMinimizedOnActiveWorkspace: restored {restored} window(s) on workspace {ws.Id}");
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in RestoreMinimizedOnActiveWorkspace", ex);
        }
    }

    public void LaunchTerminal()
    {
        // The configured terminal first; if it is not installed (Windows Terminal is
        // missing on some managed images), fall back to ones every Windows has.
        foreach (var command in new[] { _terminalCommand, "wt.exe", "powershell.exe" }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(command)) continue;
            try
            {
                Process.Start(new ProcessStartInfo { FileName = command, UseShellExecute = true });
                Logger.Instance.Debug($"Launched terminal: {command}");
                return;
            }
            catch (Exception ex)
            {
                Logger.Instance.Warn($"Could not launch terminal '{command}': {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Launch an arbitrary program. Used by custom [[launch]] shortcut entries.
    /// </summary>
    public void LaunchProgram(string command, string args = "")
    {
        try
        {
            // A URL or protocol ("https://…", "ms-settings:") with no arguments is handed to
            // explorer.exe, which opens it with the default handler; anything else is started
            // through the shell at the same (unelevated) level as CosmicWin.
            bool isUrl = command.IndexOf("://", StringComparison.Ordinal) >= 0
                      || command.EndsWith(":", StringComparison.Ordinal)
                         && !command.Contains('\\') && !command.Contains('/');

            ProcessStartInfo psi;
            if (isUrl && string.IsNullOrWhiteSpace(args))
            {
                psi = new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = command,
                    UseShellExecute = false,
                };
            }
            else
            {
                psi = new ProcessStartInfo
                {
                    FileName = command,
                    UseShellExecute = true,
                };
                if (!string.IsNullOrWhiteSpace(args))
                    psi.Arguments = args;
            }

            Process.Start(psi);
            Logger.Instance.Debug($"Launched program: {command}");
        }
        catch (Exception ex)
        {
            Logger.Instance.Error($"Failed to launch program '{command}'", ex);
        }
    }

    // ──────────────── Helpers ────────────────

    /// <summary>
    /// Get the visual rect of a window (excluding invisible DWM shadow borders).
    /// Komorebi uses DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS) for this,
    /// falling back to GetWindowRect if DWM fails.
    /// This gives the actual on-screen painted area, which is critical for
    /// accurate direction-based focus/swap operations.
    /// </summary>
    internal static NativeMethods.RECT GetVisualRect(IntPtr hwnd)
    {
        var extRect = NativeMethods.GetExtendedFrameBounds(hwnd);
        if (extRect.Width > 0 && extRect.Height > 0)
            return extRect;
        NativeMethods.GetWindowRect(hwnd, out var rect);
        return rect;
    }

    /// <summary>
    /// Returns the nearest monitor in the given direction relative to <paramref name="currentMonIdx"/>.
    /// Uses center-to-center distance with a directional filter.
    /// Returns null when no monitor exists in that direction.
    /// </summary>
    private MonitorInfo? GetAdjacentMonitor(int currentMonIdx, int dx, int dy)
    {
        var currentMon = _monitorManager.GetByIndex(currentMonIdx);
        if (currentMon == null) return null;

        int cx = currentMon.Bounds.CenterX;
        int cy = currentMon.Bounds.CenterY;

        MonitorInfo? best = null;
        double bestScore = double.MaxValue;

        foreach (var mon in _monitorManager.Monitors)
        {
            if (mon.Index == currentMonIdx) continue;

            int relX = mon.Bounds.CenterX - cx;
            int relY = mon.Bounds.CenterY - cy;

            bool inDir = dx switch { -1 => relX < 0, 1 => relX > 0, _ => true }
                      && dy switch { -1 => relY < 0, 1 => relY > 0, _ => true };

            if (!inDir) continue;

            double score = Math.Sqrt(relX * relX + relY * relY);
            if (score < bestScore) { bestScore = score; best = mon; }
        }

        return best;
    }

    private Workspace? ResolveActiveWorkspaceForDesktopAction()
    {
        var fg = NativeMethods.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            var fgWs = _workspaceManager.FindWorkspaceForWindow(fg);
            if (fgWs != null) return fgWs;
        }

        if (_lastMinimizeAllWorkspace is { } last)
        {
            var lastWs = _workspaceManager.GetWorkspace(last.MonitorIndex, last.WorkspaceId);
            if (lastWs != null) return lastWs;
        }

        int monIdx = _workspaceManager.GetFocusedMonitorIndex();
        return _workspaceManager.GetActiveWorkspace(monIdx);
    }

    private static IntPtr ResolveCloseTarget(IntPtr foreground)
    {
        if (foreground == IntPtr.Zero || !NativeMethods.IsWindow(foreground))
            return IntPtr.Zero;

        // If the focused window is already a dialog/popup, close it directly.
        if (WindowTracker.IsPopupOrDialog(foreground))
            return foreground;

        IntPtr ownedPopup = IntPtr.Zero;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == foreground) return true;
            if (NativeMethods.GetOwner(hwnd) != foreground) return true;
            if (!NativeMethods.IsWindow(hwnd) || !NativeMethods.IsWindowVisible(hwnd)) return true;

            ownedPopup = hwnd;
            // Prefer standard dialogs if one exists.
            return NativeMethods.GetWindowClassName(hwnd) != "#32770";
        }, IntPtr.Zero);

        return ownedPopup != IntPtr.Zero ? ownedPopup : foreground;
    }

    private static bool ShouldAllowForceKillFallback(IntPtr hwnd, uint pid)
    {
        if (pid == 0) return false;
        if (NativeMethods.GetOwner(hwnd) != IntPtr.Zero) return false;
        if (NativeMethods.GetWindowClassName(hwnd) == "#32770") return false;

        try
        {
            var procName = NativeMethods.GetProcessName(pid);
            if (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        catch
        {
            return false;
        }

        return true;
    }

    private int RestoreWindowBatch(Workspace ws, IEnumerable<IntPtr> handles)
    {
        int restored = 0;
        foreach (var hwnd in handles)
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) continue; // gone, or in the tray

            var tracked = ws.Windows.FirstOrDefault(w => w.Handle == hwnd);
            if (tracked == null) continue;
            if (!tracked.IsMinimized && !NativeMethods.IsIconic(hwnd)) continue;

            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            tracked.IsMinimized = false;
            restored++;
        }

        if (restored > 0)
        {
            _tilingEngine.SyncTree(ws);
            _tilingEngine.TileWorkspace(ws, animate: false);
        }

        return restored;
    }
}
