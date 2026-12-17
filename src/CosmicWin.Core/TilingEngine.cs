using CosmicWin.Core.Interop;
using CosmicWin.Layout;

namespace CosmicWin.Core;

/// <summary>
/// Applies a workspace's <see cref="LayoutTree"/> to real windows. All tree logic and
/// geometry lives in CosmicWin.Layout (unit-tested); this class adds the Win32 side: which
/// windows are tileable right now, DWM border compensation, and SetWindowPos.
/// </summary>
public sealed class TilingEngine
{
    private readonly MonitorManager _monitorManager;
    private readonly AnimationEngine _animationEngine;
    private int _gapsInner;
    private int _gapsOuter;
    private int _stackTabHeight = 28;

    /// <summary>
    /// Raised after a workspace's layout changed or was applied, so overlays that follow
    /// the layout (stack tab strips) can refresh.
    /// </summary>
    public event Action<Workspace>? LayoutChanged;

    public TilingEngine(MonitorManager monitorManager, AnimationEngine animationEngine)
    {
        _monitorManager = monitorManager;
        _animationEngine = animationEngine;
    }

    public void UpdateLayout(int gapsInner, int gapsOuter, int stackTabHeight)
    {
        _gapsInner = gapsInner;
        _gapsOuter = gapsOuter;
        _stackTabHeight = Math.Clamp(stackTabHeight, 16, 64);
    }

    // ──────────────── Tree maintenance ────────────────

    /// <summary>Area of a workspace's monitor that tiles may occupy (work area minus outer gaps).</summary>
    private Rect TilingArea(Workspace workspace)
    {
        var mon = _monitorManager.GetByIndex(workspace.MonitorIndex);
        NativeMethods.RECT work = mon?.EffectiveWorkArea ?? new NativeMethods.RECT(0, 0, 1920, 1080);
        return ((Rect)work).Inset(_gapsOuter);
    }

    /// <summary>Make the tree's rectangles current for this workspace's monitor.</summary>
    private void Measure(Workspace workspace)
    {
        double scale = _monitorManager.GetByIndex(workspace.MonitorIndex)?.ScaleFactor ?? 1;
        workspace.Layout.Calculate(TilingArea(workspace), _gapsInner, (int)(_stackTabHeight * scale));
    }

    /// <summary>
    /// The tiled window that had the focus last: the one a new window opens beside. The new
    /// window itself already counts as focused by then, but it is not in the tree yet.
    /// </summary>
    private static nint FocusedHandle(Workspace workspace) =>
        workspace.FocusHistory.FirstOrDefault(w => workspace.Layout.Contains(w.Handle))?.Handle ?? IntPtr.Zero;

    /// <summary>Add a window: where it was before (unfloated), or else next to the focused one.</summary>
    public void AddWindow(Workspace workspace, IntPtr hwnd)
    {
        if (!workspace.TilingEnabled) return;
        Measure(workspace);
        if (!workspace.Layout.Restore(hwnd)) workspace.Layout.Insert(hwnd, FocusedHandle(workspace));
    }

    /// <summary>Remove a window; its neighbours take over the space until it comes back.</summary>
    public void RemoveWindow(Workspace workspace, IntPtr hwnd) => workspace.Layout.SetAside(hwnd);

    /// <summary>
    /// Bring the tree in line with the workspace's windows: stale ones are removed, new
    /// ones split the focused tile, existing structure and sizes are kept. With tiling
    /// switched off for the workspace the tree is emptied and windows are left alone.
    /// </summary>
    public void SyncTree(Workspace workspace)
    {
        if (!workspace.TilingEnabled)
        {
            PutAway(workspace);
            return;
        }
        Measure(workspace);
        BringBack(workspace);
        workspace.Layout.Sync(CollectTileableHandles(workspace), FocusedHandle(workspace));
    }

    /// <summary>Tiling was switched off: keep the layout for when it is switched on again.</summary>
    private static void PutAway(Workspace workspace)
    {
        if (workspace.Layout.IsEmpty) return;
        workspace.SavedLayout = workspace.Layout.Save();
        workspace.Layout.Clear();
    }

    private static void BringBack(Workspace workspace)
    {
        if (workspace.SavedLayout is not { } saved) return;
        workspace.SavedLayout = null;
        if (!workspace.Layout.Load(saved)) Logger.Instance.Warn($"Saved layout not usable: {saved}");
    }

    /// <summary>Kept for callers that used to rebuild from scratch: now the same as <see cref="SyncTree"/>.</summary>
    public void RebuildTree(Workspace workspace) => SyncTree(workspace);

    /// <summary>
    /// Handles of windows that should currently occupy a tile.
    /// IsMinimized is only ever promoted to true here: EVENT_SYSTEM_MINIMIZESTART fires before
    /// the window is iconic, so resetting it from IsIconic() would race the minimize animation
    /// and leave a blank tile. The MinimizeEnd hook clears it, or the window being shown again.
    /// </summary>
    private static List<IntPtr> CollectTileableHandles(Workspace workspace)
    {
        var handles = new List<IntPtr>(workspace.Windows.Count);
        foreach (var w in workspace.Windows)
        {
            if (NativeMethods.IsIconic(w.Handle))
                w.IsMinimized = true;

            if (TakesTile(w, NativeMethods.IsWindowVisible(w.Handle)) && NativeMethods.IsWindow(w.Handle))
                handles.Add(w.Handle);
        }
        return handles;
    }

    /// <summary>
    /// Should this window occupy a tile? Not while its app has hidden it, which is what closing
    /// to the tray does. Windows on other virtual desktops still count as visible.
    /// </summary>
    public static bool TakesTile(ManagedWindow w, bool visible) =>
        visible && !w.IsFloating && !w.IsFullscreen && !w.IsMinimized;

    // ──────────────── Applying the layout ────────────────

    /// <summary>
    /// Position every tiled window of a workspace (optionally animated). Windows sharing a
    /// stack all get the stack's rectangle; the active one is kept in front of the others.
    /// <paramref name="except"/> is left where it is: the window the user is resizing by hand.
    /// </summary>
    public void TileWorkspace(Workspace workspace, bool animate = true, IntPtr except = default)
    {
        var mon = _monitorManager.GetByIndex(workspace.MonitorIndex);
        if (mon == null) return;

        if (!workspace.TilingEnabled)
        {
            PutAway(workspace);
            LayoutChanged?.Invoke(workspace);
            return;
        }

        // Drop windows that stopped being tileable since the last pass (closed, minimized,
        // floated, fullscreen) and pick up any that became tileable.
        var tileable = CollectTileableHandles(workspace);
        var tree = workspace.Layout;
        Measure(workspace);
        BringBack(workspace);
        if (tileable.Count != tree.Windows.Count() || tileable.Any(h => !tree.Contains(h)))
            tree.Sync(tileable, FocusedHandle(workspace));

        if (tree.IsEmpty)
        {
            LayoutChanged?.Invoke(workspace);
            return;
        }

        var monBounds = mon.Bounds;
        var lookup = new Dictionary<IntPtr, ManagedWindow>(workspace.Windows.Count);
        foreach (var w in workspace.Windows) lookup[w.Handle] = w;

        var pendingMoves = new List<(IntPtr hwnd, NativeMethods.RECT adjusted)>();
        var stacks = new List<TileNode>();

        foreach (var tile in tree.Tiles)
        {
            if (tile.Windows.Count > 1) stacks.Add(tile);
            NativeMethods.RECT targetRect = tile.WindowRect;

            foreach (var hwnd in tile.Windows)
            {
                if (hwnd == except || !lookup.TryGetValue(hwnd, out var window)) continue;

                if (NativeMethods.IsZoomed(hwnd))
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

                var adjusted = ClampToMonitor(AddInvisibleFrame(hwnd, targetRect), monBounds);

                if (animate && _animationEngine.IsEnabled)
                {
                    NativeMethods.GetWindowRect(hwnd, out var current);
                    _animationEngine.AnimateMove(hwnd, current, adjusted);
                }
                else
                {
                    pendingMoves.Add((hwnd, adjusted));
                }
                window.Bounds = targetRect;
            }
        }

        ApplyBatch(pendingMoves);

        // Stack order: tuck the inactive tabs directly behind the active window. This
        // never raises anything, so floating windows above the stack stay above it.
        foreach (var stack in stacks)
        {
            bool activeOnTop = NativeMethods.IsTopmost(stack.Active);
            foreach (var hwnd in stack.Windows)
            {
                if (hwnd == stack.Active) continue;
                // Already behind it, and placing it there could make it always on top as well.
                if (activeOnTop && !NativeMethods.IsTopmost(hwnd)) continue;
                NativeMethods.SetWindowPosChecked(hwnd, stack.Active, 0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE
                    | NativeMethods.SWP_ASYNCWINDOWPOS, "stack order");
            }
        }

        LogLayout(workspace);
        LayoutChanged?.Invoke(workspace);
    }

    /// <summary>Write a workspace's layout to the log whenever it differs from the last one written.</summary>
    private static void LogLayout(Workspace workspace)
    {
        string text = LayoutRenderer.ToText(workspace.Layout);
        if (text == workspace.LastLoggedLayout) return;
        workspace.LastLoggedLayout = text;
        Logger.Instance.Debug($"Layout mon={workspace.MonitorIndex} ws={workspace.Id + 1} " +
                              $"tiling={(workspace.TilingEnabled ? "on" : "off")}: {text}");
    }

    /// <summary>Move several windows in one DeferWindowPos batch (one screen update).</summary>
    private static void ApplyBatch(List<(IntPtr hwnd, NativeMethods.RECT adjusted)> moves)
    {
        if (moves.Count == 0) return;

        var hdwp = NativeMethods.BeginDeferWindowPos(moves.Count);
        if (hdwp != IntPtr.Zero)
        {
            foreach (var (hwnd, adj) in moves)
            {
                hdwp = NativeMethods.DeferWindowPos(hdwp, hwnd, IntPtr.Zero,
                    adj.Left, adj.Top, adj.Width, adj.Height,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE
                    | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOCOPYBITS
                    | NativeMethods.SWP_FRAMECHANGED | NativeMethods.SWP_NOSENDCHANGING);
                if (hdwp == IntPtr.Zero) break;
            }
            if (hdwp != IntPtr.Zero)
            {
                if (NativeMethods.EndDeferWindowPos(hdwp)) return;
                Logger.Instance.Win32($"EndDeferWindowPos ({moves.Count} windows); placing them one by one");
            }
            else
            {
                Logger.Instance.Win32($"DeferWindowPos ({moves.Count} windows); placing them one by one");
            }
        }
        else
        {
            Logger.Instance.Win32("BeginDeferWindowPos");
        }

        // Batch failed (e.g. a window died mid-batch): fall back to one call per window.
        foreach (var (hwnd, adj) in moves)
            ApplyWindowPosition(hwnd, adj);
    }

    /// <summary>
    /// Apply a window position directly (no animation).
    /// Uses SWP_ASYNCWINDOWPOS (Komorebi pattern) to avoid blocking when
    /// the target window's thread is not responding.
    /// Uses SWP_FRAMECHANGED so the frame is recalculated after style changes.
    /// </summary>
    public static void ApplyWindowPosition(IntPtr hwnd, NativeMethods.RECT rect)
    {
        NativeMethods.SetWindowPosChecked(hwnd, IntPtr.Zero,
            rect.Left, rect.Top, rect.Width, rect.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE
            | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_ASYNCWINDOWPOS
            | NativeMethods.SWP_NOCOPYBITS | NativeMethods.SWP_FRAMECHANGED
            | NativeMethods.SWP_NOSENDCHANGING, "place tile");
    }

    /// <summary>
    /// Clamp a rect so it does not exceed the physical monitor bounds.
    /// This prevents DWM-border-adjusted windows from bleeding onto adjacent monitors.
    /// A 1px inset from the hard boundary is allowed to avoid hairline artefacts.
    /// </summary>
    private static NativeMethods.RECT ClampToMonitor(
        NativeMethods.RECT rect, NativeMethods.RECT monBounds)
    {
        return new NativeMethods.RECT(
            Math.Max(rect.Left,   monBounds.Left   - 8),
            Math.Max(rect.Top,    monBounds.Top    - 8),
            Math.Min(rect.Right,  monBounds.Right  + 8),
            Math.Min(rect.Bottom, monBounds.Bottom + 8));
    }

    /// <summary>Width of the invisible frame on each side of a window, as last measured at rest.</summary>
    private readonly Dictionary<IntPtr, NativeMethods.RECT> _frames = new();

    /// <summary>
    /// Enlarge a target rectangle by the invisible frame Windows keeps around a window (about
    /// 7 pixels on three sides), so that its visible part fills the tile.
    /// The frame is the difference between two rectangles that Windows does not update at the
    /// same moment. Measured while the window moves it would include that movement, so then
    /// the last good measurement is used.
    /// </summary>
    private NativeMethods.RECT AddInvisibleFrame(IntPtr hwnd, NativeMethods.RECT target)
    {
        if (!_animationEngine.IsAnimating(hwnd) && NativeMethods.GetWindowRect(hwnd, out var outer))
        {
            var visible = NativeMethods.GetExtendedFrameBounds(hwnd);
            var measured = new NativeMethods.RECT(
                visible.Left - outer.Left, visible.Top - outer.Top,
                outer.Right - visible.Right, outer.Bottom - visible.Bottom);
            if (visible.Width > 0 && visible.Height > 0
                && Plausible(measured.Left) && Plausible(measured.Top)
                && Plausible(measured.Right) && Plausible(measured.Bottom))
            {
                if (_frames.Count > 500) _frames.Clear(); // windows long closed
                _frames[hwnd] = measured;
            }
        }

        if (!_frames.TryGetValue(hwnd, out var frame)) return target;
        return new NativeMethods.RECT(
            target.Left - frame.Left, target.Top - frame.Top,
            target.Right + frame.Right, target.Bottom + frame.Bottom);

        static bool Plausible(int pixels) => pixels is >= -2 and <= 40;
    }

    // ──────────────── Tree operations (thin wrappers) ────────────────

    /// <summary>Exchange the positions of two windows.</summary>
    public bool SwapWindows(Workspace workspace, IntPtr hwnd1, IntPtr hwnd2)
        => workspace.Layout.Swap(hwnd1, hwnd2);

    /// <summary>Window to focus when moving from <paramref name="hwnd"/> in a direction (0 = none).</summary>
    public IntPtr FocusTarget(Workspace workspace, IntPtr hwnd, Direction direction)
    {
        Measure(workspace);
        var target = workspace.Layout.FocusTarget(hwnd, direction);
        // Walking through a stack already makes the next tab the front one.
        if (target != IntPtr.Zero && workspace.Layout.FindTile(target) is { IsStack: true })
            LayoutChanged?.Invoke(workspace);
        return target;
    }

    /// <summary>
    /// Move a window through the tree. False means it is at the edge of this workspace's
    /// tree (or not tiled), so the caller may send it to the next monitor.
    /// </summary>
    public bool MoveWindow(Workspace workspace, IntPtr hwnd, Direction direction)
    {
        Measure(workspace);
        return workspace.Layout.Move(hwnd, direction);
    }

    /// <summary>
    /// Place a window that just moved here from a neighbouring monitor, travelling in
    /// <paramref name="direction"/>: it lands on the side it comes from.
    /// </summary>
    public void EnterWorkspace(Workspace workspace, IntPtr hwnd, Direction direction)
    {
        if (!workspace.TilingEnabled) return;
        Measure(workspace);
        workspace.Layout.InsertFromOutside(hwnd, direction);
    }

    public bool ToggleOrientation(Workspace workspace, IntPtr hwnd)
    {
        Measure(workspace);
        return workspace.Layout.ToggleOrientation(hwnd);
    }

    public bool ToggleStack(Workspace workspace, IntPtr hwnd)
    {
        Measure(workspace);
        return workspace.Layout.ToggleStack(hwnd);
    }

    /// <summary>Move the named edge of a window's tile: outward grows the window on that side, inward shrinks it.</summary>
    public bool ResizeEdge(Workspace workspace, IntPtr hwnd, Direction edge, bool outward, double step = 0.035)
    {
        Measure(workspace);
        return workspace.Layout.ResizeEdge(hwnd, edge, outward, step);
    }

    /// <summary>Screen position of one edge of a tiled window's slot, or null when it is not tiled.</summary>
    public int? EdgePosition(Workspace workspace, IntPtr hwnd, Direction edge)
    {
        Measure(workspace);
        if (workspace.Layout.FindTile(hwnd)?.WindowRect is not { } r) return null;
        return edge switch
        {
            Direction.Left => r.Left,
            Direction.Right => r.Right,
            Direction.Up => r.Top,
            _ => r.Bottom,
        };
    }

    /// <summary>Move one edge of a tiled window's slot to a screen position, as far as it can go.</summary>
    public bool MoveEdgeTo(Workspace workspace, IntPtr hwnd, Direction edge, int position) =>
        EdgePosition(workspace, hwnd, edge) is { } now
        && workspace.Layout.MoveEdge(hwnd, edge, position - now);

    /// <summary>
    /// The user resized a tiled window by its border: move the same edges of its slot to
    /// where the window's edges are now. False when nothing in the layout changed.
    /// </summary>
    public bool FitToWindow(Workspace workspace, IntPtr hwnd, DragGesture resized)
    {
        var r = WindowDispatcher.GetVisualRect(hwnd);
        bool changed = false;
        if (resized.Left) changed |= MoveEdgeTo(workspace, hwnd, Direction.Left, r.Left);
        if (resized.Right) changed |= MoveEdgeTo(workspace, hwnd, Direction.Right, r.Right);
        if (resized.Top) changed |= MoveEdgeTo(workspace, hwnd, Direction.Up, r.Top);
        if (resized.Bottom) changed |= MoveEdgeTo(workspace, hwnd, Direction.Down, r.Bottom);
        return changed;
    }

    /// <summary>Where a window dragged to a screen point would land in this workspace.</summary>
    public DropTarget? HitTest(Workspace workspace, int x, int y, IntPtr dragged)
    {
        if (!workspace.TilingEnabled) return null;
        Measure(workspace);
        return workspace.Layout.HitTest(x, y, dragged);
    }

    /// <summary>
    /// The area to highlight while a window is dragged over this workspace: where it would
    /// land, its own tile when it would go back there, or the whole screen when that is
    /// still empty. Null when letting go here gives no particular place.
    /// </summary>
    public (Rect Area, bool Stacks)? PreviewDrop(Workspace workspace, int x, int y, IntPtr dragged)
    {
        if (!workspace.TilingEnabled) return null;
        if (HitTest(workspace, x, y, dragged) is { } hit) return (hit.Preview, hit.Zone == DropZone.Center);
        if (workspace.Layout.FindTile(dragged) is { } own) return (own.Rect, false);
        return workspace.Layout.IsEmpty ? (TilingArea(workspace), false) : null;
    }

    public bool Drop(Workspace workspace, IntPtr dragged, DropTarget target)
        => workspace.Layout.Drop(dragged, target.Window, target.Zone, target.Levels);

    /// <summary>Move a tab to another position in its stack.</summary>
    public void MoveTab(Workspace workspace, IntPtr hwnd, int index)
    {
        if (workspace.Layout.MoveTab(hwnd, index)) LayoutChanged?.Invoke(workspace);
    }

    /// <summary>Record which window of a stack is in front (called on focus changes).</summary>
    public void NoteFocus(Workspace workspace, IntPtr hwnd)
    {
        var tile = workspace.Layout.FindTile(hwnd);
        if (tile == null || tile.Active == hwnd) return;
        workspace.Layout.Activate(hwnd);
        LayoutChanged?.Invoke(workspace);
    }
}
