using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CosmicWin.Core.Interop;
using CosmicWin.Layout;

namespace CosmicWin.Core;

/// <summary>
/// Low-level mouse hook for Hyprland-style interactive window management:
/// • SUPER + Left Click (Drag): Move/swap window interactively with cursor
/// • SUPER + Right Click (Drag): Dynamically resize window/BSP split with cursor
/// </summary>
public sealed class MouseHook : IDisposable
{
    private readonly WindowTracker _windowTracker;
    private readonly WorkspaceManager _workspaceManager;
    private readonly TilingEngine _tilingEngine;
    private readonly MonitorManager _monitorManager;
    private readonly DragTileController _dragTile;

    private IntPtr _hookId = IntPtr.Zero;
    private NativeMethods.LowLevelMouseProc? _hookProc;
    private bool _disposed;

    private enum MouseAction { None, Dragging, Resizing }
    private MouseAction _currentAction = MouseAction.None;
    private IntPtr _draggedHwnd = IntPtr.Zero;
    private NativeMethods.POINT _startMousePos;
    private NativeMethods.RECT _startWindowBounds;
    private ManagedWindow? _draggedWindow;
    private Workspace? _draggedWorkspace;

    // Super+right-drag on a tile: the edges that follow the pointer and where they started.
    private readonly List<(Direction Edge, int Start)> _resizeEdges = new();
    private NativeMethods.POINT _resizePoint;
    private bool _resizeQueued;

    public MouseHook(
        WindowTracker windowTracker,
        WorkspaceManager workspaceManager,
        TilingEngine tilingEngine,
        MonitorManager monitorManager,
        DragTileController dragTile)
    {
        _dragTile = dragTile;
        _windowTracker = windowTracker;
        _workspaceManager = workspaceManager;
        _tilingEngine = tilingEngine;
        _monitorManager = monitorManager;
    }

    public void Install()
    {
        if (_hookId != IntPtr.Zero) return;

        _hookProc = HookCallback;
        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        var hMod = NativeMethods.GetModuleHandle(curMod?.ModuleName);

        _hookId = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_MOUSE_LL,
            _hookProc,
            hMod,
            0);

        if (_hookId != IntPtr.Zero)
            Logger.Instance.Info("Mouse hook installed (SUPER+LMB drag, SUPER+RMB resize)");
        else
        {
            int code = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            Logger.Instance.Error($"Mouse hook NOT installed: Win32 error {code}, {Logger.DescribeWin32(code)}. " +
                                  "Drag-to-tile and Win+drag will not work.");
        }
    }

    public void Uninstall()
    {
        if (_hookId != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
            Logger.Instance.Info("Mouse hook uninstalled");
        }
    }

    /// <summary>A Super+mouse action started: releasing Win must not open the Start menu.</summary>
    private static bool NoteSuper()
    {
        KeyboardHook.NoteSuperUsed();
        return true;
    }

    private static bool IsSuperDown()
    {
        return KeyboardHook.IsSuperHeld ||
               (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LWIN) & 0x8000) != 0 ||
               (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RWIN) & 0x8000) != 0;
    }

    /// <summary>
    /// Windows silently removes a low-level hook whose callback is too slow, after which
    /// shortcuts simply stop working. A slow callback is the only warning there is.
    /// </summary>
    private const int SlowHookMs = 200;

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { return HookCallbackCore(nCode, wParam, lParam); }
        finally
        {
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (ms >= SlowHookMs)
                Logger.Instance.WarnOnce("slow-mouse-hook", $"The mouse hook took {ms:0} ms to answer (message 0x{wParam.ToInt64():X}). " +
                    "Windows drops hooks that answer slowly; if shortcuts stop working, this is why.");
        }
    }

    private IntPtr HookCallbackCore(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            var mouseInfo = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);

            // Fast path: if no action is in progress and SUPER is not down, pass immediately
            if (_currentAction == MouseAction.None && !IsSuperDown())
            {
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            switch (msg)
            {
                case NativeMethods.WM_LBUTTONDOWN:
                    if (IsSuperDown() && StartDrag(mouseInfo.pt) && NoteSuper())
                        return (IntPtr)1; // swallow click
                    break;

                case NativeMethods.WM_RBUTTONDOWN:
                    if (IsSuperDown() && StartResize(mouseInfo.pt) && NoteSuper())
                        return (IntPtr)1; // swallow click
                    break;

                case NativeMethods.WM_MOUSEMOVE:
                    if (_currentAction == MouseAction.Dragging)
                    {
                        OnMouseMoveDrag(mouseInfo.pt);
                    }
                    else if (_currentAction == MouseAction.Resizing)
                    {
                        OnMouseMoveResize(mouseInfo.pt);
                    }
                    break; // never swallow a move: that would hold the pointer in place

                case NativeMethods.WM_LBUTTONUP:
                    if (_currentAction == MouseAction.Dragging)
                    {
                        EndDrag(mouseInfo.pt);
                        return (IntPtr)1;
                    }
                    break;

                case NativeMethods.WM_RBUTTONUP:
                    if (_currentAction == MouseAction.Resizing)
                    {
                        EndResize(mouseInfo.pt);
                        return (IntPtr)1;
                    }
                    break;
            }
        }

        return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private IntPtr GetTargetWindow(NativeMethods.POINT pt)
    {
        var rawHwnd = NativeMethods.WindowFromPoint(pt);
        if (rawHwnd == IntPtr.Zero) return IntPtr.Zero;

        var rootHwnd = NativeMethods.GetAncestor(rawHwnd, NativeMethods.GA_ROOT);
        if (rootHwnd == IntPtr.Zero) rootHwnd = rawHwnd;

        var mw = _windowTracker.GetWindow(rootHwnd);
        return mw != null ? rootHwnd : IntPtr.Zero;
    }

    private bool StartDrag(NativeMethods.POINT pt)
    {
        var hwnd = GetTargetWindow(pt);
        if (hwnd == IntPtr.Zero) return false;

        _draggedHwnd = hwnd;
        _draggedWindow = _windowTracker.GetWindow(hwnd);
        _draggedWorkspace = _workspaceManager.FindWorkspaceForWindow(hwnd);
        _startMousePos = pt;

        NativeMethods.GetWindowRect(hwnd, out _startWindowBounds);
        _currentAction = MouseAction.Dragging;

        NativeMethods.ForceForegroundWindow(hwnd);
        _workspaceManager.UpdateFocus(hwnd);

        Logger.Instance.Debug($"Started mouse drag for window {hwnd}");
        return true;
    }

    private void OnMouseMoveDrag(NativeMethods.POINT pt)
    {
        if (_draggedHwnd == IntPtr.Zero || _draggedWindow == null) return;

        int dx = pt.X - _startMousePos.X;
        int dy = pt.Y - _startMousePos.Y;

        if (_draggedWindow.IsFloating)
        {
            int newX = _startWindowBounds.Left + dx;
            int newY = _startWindowBounds.Top + dy;
            NativeMethods.SetWindowPos(_draggedHwnd, IntPtr.Zero,
                newX, newY, _startWindowBounds.Width, _startWindowBounds.Height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_DEFERERASE);
        }
        else
        {
            // Tiled window: it stays put while a translucent preview shows where it would land.
            _dragTile.Preview(_draggedHwnd, pt.X, pt.Y);
        }
    }

    private void EndDrag(NativeMethods.POINT pt)
    {
        if (_draggedHwnd == IntPtr.Zero)
        {
            _currentAction = MouseAction.None;
            return;
        }

        try
        {
            if (_draggedWindow != null && !_draggedWindow.IsFloating)
                _dragTile.Commit(_draggedHwnd, pt.X, pt.Y);
            else
                _dragTile.Cancel();
        }
        finally
        {
            _currentAction = MouseAction.None;
            _draggedHwnd = IntPtr.Zero;
            _draggedWindow = null;
            _draggedWorkspace = null;
        }
    }

    private bool StartResize(NativeMethods.POINT pt)
    {
        var hwnd = GetTargetWindow(pt);
        if (hwnd == IntPtr.Zero) return false;

        _draggedHwnd = hwnd;
        _draggedWindow = _windowTracker.GetWindow(hwnd);
        _draggedWorkspace = _workspaceManager.FindWorkspaceForWindow(hwnd);
        _startMousePos = pt;

        NativeMethods.GetWindowRect(hwnd, out _startWindowBounds);
        _currentAction = MouseAction.Resizing;
        PickResizeEdges(pt);

        NativeMethods.ForceForegroundWindow(hwnd);
        _workspaceManager.UpdateFocus(hwnd);

        Logger.Instance.Debug($"Started mouse resize for window {hwnd}");
        return true;
    }

    private void OnMouseMoveResize(NativeMethods.POINT pt)
    {
        if (_draggedHwnd == IntPtr.Zero || _draggedWindow == null) return;

        int dx = pt.X - _startMousePos.X;
        int dy = pt.Y - _startMousePos.Y;

        if (_draggedWindow.IsFloating)
        {
            int newW = Math.Max(200, _startWindowBounds.Width + dx);
            int newH = Math.Max(150, _startWindowBounds.Height + dy);
            NativeMethods.SetWindowPos(_draggedHwnd, IntPtr.Zero,
                _startWindowBounds.Left, _startWindowBounds.Top, newW, newH,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_DEFERERASE);
        }
        else
        {
            // Placing windows takes too long for a hook callback that runs on every mouse
            // move: do it once, afterwards, with the latest position.
            _resizePoint = pt;
            if (_resizeQueued) return;
            _resizeQueued = true;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                _resizeQueued = false;
                if (_currentAction == MouseAction.Resizing) FollowPointer(_resizePoint);
            });
        }
    }

    /// <summary>
    /// Per axis, the tile edge nearest the pointer follows it; when that one lies on the
    /// edge of the screen, the opposite one does.
    /// </summary>
    private void PickResizeEdges(NativeMethods.POINT pt)
    {
        _resizeEdges.Clear();
        if (_draggedWorkspace is not { } ws || _draggedWindow is not { IsFloating: false }) return;

        bool right = pt.X >= (_startWindowBounds.Left + _startWindowBounds.Right) / 2;
        bool down = pt.Y >= (_startWindowBounds.Top + _startWindowBounds.Bottom) / 2;
        Pick(right ? Direction.Right : Direction.Left, right ? Direction.Left : Direction.Right);
        Pick(down ? Direction.Down : Direction.Up, down ? Direction.Up : Direction.Down);

        void Pick(Direction nearest, Direction opposite)
        {
            var edge = ws.Layout.CanMoveEdge(_draggedHwnd, nearest) ? nearest : opposite;
            if (ws.Layout.CanMoveEdge(_draggedHwnd, edge) && _tilingEngine.EdgePosition(ws, _draggedHwnd, edge) is { } start)
                _resizeEdges.Add((edge, start));
        }
    }

    private void FollowPointer(NativeMethods.POINT pt)
    {
        if (_draggedWorkspace is not { } ws) return;
        bool changed = false;
        foreach (var (edge, start) in _resizeEdges)
        {
            int moved = edge.Axis() == Orientation.Horizontal ? pt.X - _startMousePos.X : pt.Y - _startMousePos.Y;
            changed |= _tilingEngine.MoveEdgeTo(ws, _draggedHwnd, edge, start + moved);
        }
        if (changed) _tilingEngine.TileWorkspace(ws, animate: false);
    }

    private void EndResize(NativeMethods.POINT pt)
    {
        try
        {
            if (_draggedWorkspace != null && _draggedWindow is { IsFloating: false })
            {
                FollowPointer(pt);
                _tilingEngine.TileWorkspace(_draggedWorkspace, animate: false);
            }
        }
        finally
        {
            _currentAction = MouseAction.None;
            _draggedHwnd = IntPtr.Zero;
            _draggedWindow = null;
            _draggedWorkspace = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Uninstall();
    }
}
