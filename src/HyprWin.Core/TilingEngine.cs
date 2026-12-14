using HyprWin.Core.Interop;
using HyprWin.Layout;

namespace HyprWin.Core;

/// <summary>
/// BSP (Binary Space Partitioning) tiling engine.
/// Manages BSP trees per workspace and applies tiled window positions.
/// All tree and geometry maths lives in <see cref="BspTree"/> (HyprWin.Layout, unit-tested);
/// this class only adds the Win32 side: window state checks, DWM borders, SetWindowPos.
/// </summary>
public sealed class TilingEngine
{
    private readonly MonitorManager _monitorManager;
    private readonly AnimationEngine _animationEngine;
    private int _gapsInner;
    private int _gapsOuter;

    public TilingEngine(MonitorManager monitorManager, AnimationEngine animationEngine)
    {
        _monitorManager = monitorManager;
        _animationEngine = animationEngine;
    }

    public void UpdateLayout(int gapsInner, int gapsOuter)
    {
        _gapsInner = gapsInner;
        _gapsOuter = gapsOuter;
    }

    /// <summary>
    /// Add a window to a workspace's BSP tree, splitting the focused leaf
    /// (or the largest one when nothing is focused).
    /// </summary>
    public void AddWindow(Workspace workspace, IntPtr hwnd)
    {
        workspace.LayoutRoot = BspTree.Insert(
            workspace.LayoutRoot, hwnd, workspace.FocusedWindow?.Handle ?? IntPtr.Zero);
    }

    /// <summary>
    /// Remove a window from a workspace's BSP tree.
    /// The sibling takes over the parent's space.
    /// </summary>
    public void RemoveWindow(Workspace workspace, IntPtr hwnd)
    {
        workspace.LayoutRoot = BspTree.Remove(workspace.LayoutRoot, hwnd);
    }

    /// <summary>
    /// Calculate the layout rectangles for all windows in a workspace,
    /// then apply them via SetWindowPos (with optional animation).
    /// </summary>
    public void TileWorkspace(Workspace workspace, bool animate = true)
    {
        if (workspace.LayoutRoot == null) return;

        var mon = _monitorManager.GetByIndex(workspace.MonitorIndex);
        if (mon == null) return;

        // ── Validate tree consistency ────────────────────────────────────────
        // If any leaf references a window that should no longer be tiled
        // (gone, minimized, fullscreen, floating), sync the tree incrementally
        // (Hyprland dwindle: preserve split ratios/directions).
        // Build a lookup dictionary once instead of O(N*M) FirstOrDefault per leaf.
        Dictionary<IntPtr, ManagedWindow>? windowLookup = null;
        bool needSync = false;
        foreach (var leaf in workspace.LayoutRoot.GetLeaves())
        {
            windowLookup ??= BuildWindowLookup(workspace);
            windowLookup.TryGetValue(leaf.WindowHandle, out var w);
            if (w == null || w.IsFloating || w.IsFullscreen
                || !NativeMethods.IsWindow(w.Handle)
                || w.IsMinimized
                || NativeMethods.IsIconic(w.Handle))
            {
                needSync = true;
                break;
            }
        }
        if (needSync)
        {
            SyncTree(workspace);
            if (workspace.LayoutRoot == null) return; // nothing to tile
        }

        var workArea    = mon.EffectiveWorkArea;
        var monBounds   = mon.Bounds;   // physical monitor bounds — used for clamping

        // Apply outer gaps
        Rect tilingArea = ((Rect)workArea).Inset(_gapsOuter);

        // Calculate layout
        if (workspace.LayoutMode == "master")
        {
            BspTree.CalculateMaster(workspace.LayoutRoot, tilingArea, _gapsInner, workspace.MasterRatio);
        }
        else
        {
            BspTree.Calculate(workspace.LayoutRoot, tilingArea, _gapsInner);
        }

        // Build lookup once for O(1) hit per leaf
        windowLookup ??= BuildWindowLookup(workspace);

        // Collect windows to position, then apply as a batch via DeferWindowPos
        // to reduce DWM recomposition passes (significant perf win with many windows).
        var leaves = workspace.LayoutRoot.GetLeaves().ToList();
        var pendingMoves = new List<(IntPtr hwnd, NativeMethods.RECT target, NativeMethods.RECT adjusted)>();

        foreach (var leaf in leaves)
        {
            windowLookup.TryGetValue(leaf.WindowHandle, out var window);
            if (window == null || window.IsFloating || window.IsFullscreen) continue;
            if (window.IsMinimized) continue;

            NativeMethods.RECT targetRect = leaf.ComputedRect;

            if (NativeMethods.IsZoomed(window.Handle))
                NativeMethods.ShowWindow(window.Handle, NativeMethods.SW_RESTORE);

            var adjustedRect = ClampToMonitor(
                AdjustForDwmBorders(window.Handle, targetRect), monBounds);

            if (animate && _animationEngine.IsEnabled)
            {
                NativeMethods.GetWindowRect(window.Handle, out var currentRect);
                _animationEngine.AnimateMove(window.Handle, currentRect, adjustedRect);
            }
            else
            {
                pendingMoves.Add((window.Handle, targetRect, adjustedRect));
            }

            window.Bounds = targetRect;
        }

        // Batch all non-animated moves into a single DeferWindowPos call
        if (pendingMoves.Count > 0)
        {
            var hdwp = NativeMethods.BeginDeferWindowPos(pendingMoves.Count);
            if (hdwp != IntPtr.Zero)
            {
                foreach (var (hwnd, _, adj) in pendingMoves)
                {
                    hdwp = NativeMethods.DeferWindowPos(hdwp, hwnd, IntPtr.Zero,
                        adj.Left, adj.Top, adj.Width, adj.Height,
                        NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE
                        | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOCOPYBITS
                        | NativeMethods.SWP_FRAMECHANGED | NativeMethods.SWP_NOSENDCHANGING);
                    if (hdwp == IntPtr.Zero) break;
                }
                if (hdwp != IntPtr.Zero)
                    NativeMethods.EndDeferWindowPos(hdwp);
                else
                {
                    foreach (var (hwnd, _, adj) in pendingMoves)
                        ApplyWindowPosition(hwnd, adj);
                }
            }
            else
            {
                foreach (var (hwnd, _, adj) in pendingMoves)
                    ApplyWindowPosition(hwnd, adj);
            }
        }
    }

    /// <summary>
    /// Toggle between "dwindle" (BSP) and "master" (Master/Stack) layout modes.
    /// </summary>
    public void ToggleLayout(Workspace workspace)
    {
        workspace.LayoutMode = workspace.LayoutMode == "master" ? "dwindle" : "master";
        Logger.Instance.Info($"Workspace {workspace.Id} layout toggled to {workspace.LayoutMode}");
        TileWorkspace(workspace, animate: true);
    }

    /// <summary>
    /// Apply a window position directly (no animation).
    /// Uses SWP_ASYNCWINDOWPOS (Komorebi pattern) to avoid blocking when
    /// the target window's thread is not responding.
    /// Uses SWP_FRAMECHANGED so the frame is recalculated after style changes.
    /// </summary>
    public static void ApplyWindowPosition(IntPtr hwnd, NativeMethods.RECT rect)
    {
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero,
            rect.Left, rect.Top, rect.Width, rect.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE
            | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_ASYNCWINDOWPOS
            | NativeMethods.SWP_NOCOPYBITS | NativeMethods.SWP_FRAMECHANGED
            | NativeMethods.SWP_NOSENDCHANGING);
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

    /// <summary>
    /// Adjust target rect to compensate for DWM invisible borders (~7px on each side).
    /// </summary>
    private static NativeMethods.RECT AdjustForDwmBorders(IntPtr hwnd, NativeMethods.RECT target)
    {
        try
        {
            if (!NativeMethods.GetWindowRect(hwnd, out var windowRect)) return target;
            var extendedRect = NativeMethods.GetExtendedFrameBounds(hwnd);

            // If DWM returns same rect, no adjustment needed
            if (extendedRect.Width == 0 && extendedRect.Height == 0)
                return target;

            int borderLeft = extendedRect.Left - windowRect.Left;
            int borderTop = extendedRect.Top - windowRect.Top;
            int borderRight = windowRect.Right - extendedRect.Right;
            int borderBottom = windowRect.Bottom - extendedRect.Bottom;

            return new NativeMethods.RECT(
                target.Left - borderLeft,
                target.Top - borderTop,
                target.Right + borderRight,
                target.Bottom + borderBottom);
        }
        catch
        {
            return target;
        }
    }

    /// <summary>Swap two windows in the BSP tree (for move operations).</summary>
    public void SwapWindows(Workspace workspace, IntPtr hwnd1, IntPtr hwnd2)
        => BspTree.Swap(workspace.LayoutRoot, hwnd1, hwnd2);

    /// <summary>
    /// Set the split direction of the focused window's immediate parent BSP node.
    /// All other splits in the workspace remain untouched.
    /// </summary>
    public bool RotateSplitToDirection(Workspace workspace, IntPtr hwnd, BspNode.SplitDirection direction)
        => BspTree.SetParentDirection(workspace.LayoutRoot, hwnd, direction);

    /// <summary>Reverse the top-bottom order of all windows.</summary>
    public void MirrorHorizontal(Workspace workspace)
        => BspTree.Mirror(workspace.LayoutRoot, BspNode.SplitDirection.Vertical);

    /// <summary>Reverse the left-right order of all windows.</summary>
    public void MirrorVertical(Workspace workspace)
        => BspTree.Mirror(workspace.LayoutRoot, BspNode.SplitDirection.Horizontal);

    /// <summary>
    /// Resize the focused window by moving the nearest ancestor split on the key's axis
    /// in the pressed direction (RIGHT/DOWN = +, LEFT/UP = -).
    /// </summary>
    public bool ResizeInDirection(Workspace workspace, IntPtr hwnd, int dx, int dy, double step = 0.035)
        => BspTree.Resize(workspace.LayoutRoot, hwnd, dx, dy, step);

    /// <summary>
    /// Build a handle→window dictionary for O(1) lookups during tiling.
    /// </summary>
    private static Dictionary<IntPtr, ManagedWindow> BuildWindowLookup(Workspace workspace)
    {
        var dict = new Dictionary<IntPtr, ManagedWindow>(workspace.Windows.Count);
        foreach (var w in workspace.Windows)
            dict[w.Handle] = w;
        return dict;
    }

    /// <summary>
    /// Sync the BSP tree incrementally with the workspace's current window list
    /// (Hyprland "dwindle"): stale windows are removed, new ones split the focused leaf,
    /// and existing split directions and ratios are preserved.
    /// </summary>
    public void SyncTree(Workspace workspace)
    {
        var tiled = CollectTileableHandles(workspace);
        var tilingArea = ((Rect)GetMonitorArea(workspace.MonitorIndex)).Inset(_gapsOuter);
        workspace.LayoutRoot = BspTree.Sync(
            workspace.LayoutRoot, tiled, workspace.FocusedWindow?.Handle ?? IntPtr.Zero,
            tilingArea, _gapsInner);
    }

    /// <summary>
    /// Build a fresh, balanced (near-grid) BSP tree from the workspace's window list.
    /// Startup only; normal operation uses <see cref="SyncTree"/>, which preserves the tree.
    /// </summary>
    public void RebuildTree(Workspace workspace)
    {
        workspace.LayoutRoot = BspTree.BuildBalanced(
            CollectTileableHandles(workspace), GetMonitorArea(workspace.MonitorIndex));
    }

    /// <summary>
    /// Handles of windows that should currently occupy a tile.
    /// IsMinimized is only ever promoted to true here: EVENT_SYSTEM_MINIMIZESTART fires before
    /// the window is iconic, so resetting it from IsIconic() would race the minimize animation
    /// and leave a blank tile. Only the MinimizeEnd hook clears it.
    /// </summary>
    private static List<IntPtr> CollectTileableHandles(Workspace workspace)
    {
        var handles = new List<IntPtr>(workspace.Windows.Count);
        foreach (var w in workspace.Windows)
        {
            if (NativeMethods.IsIconic(w.Handle))
                w.IsMinimized = true;

            if (!w.IsFloating && !w.IsFullscreen && !w.IsMinimized
                && NativeMethods.IsWindow(w.Handle))
                handles.Add(w.Handle);
        }
        return handles;
    }

    private NativeMethods.RECT GetMonitorArea(int monitorIndex)
    {
        var mon = _monitorManager.GetByIndex(monitorIndex);
        return mon?.EffectiveWorkArea ?? new NativeMethods.RECT(0, 0, 1920, 1080);
    }
}
