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

    private enum MouseAction { Drag, Resize }

    /// <summary>One press-move-release. Each has its own state, so a quick next press cannot disturb the last one.</summary>
    private sealed class Gesture
    {
        public required MouseAction Action;
        public required ManagedWindow Window;
        public required Workspace? Workspace;
        public required NativeMethods.POINT StartPoint;
        public required NativeMethods.RECT StartBounds;
        /// <summary>When resizing a tile: the edges that follow the pointer and where they started.</summary>
        public List<(Direction Edge, int Start)> Edges = new();
        public bool Moved;
    }

    /// <summary>A click with a slightly unsteady hand is not a drag.</summary>
    private const int ClickTolerance = 4;

    private Gesture? _gesture;

    /// <summary>
    /// Set while a window is dragged by its title bar: runs after each pointer move. Timers
    /// will not do for that, since Windows and WPF hold them back while a moving window
    /// floods this thread with events.
    /// </summary>
    public Action? PointerFollower { get; set; }

    private NativeMethods.POINT _latestPoint;
    private bool _moveQueued;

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
            Abandon();
            Logger.Instance.Info("Mouse hook uninstalled");
        }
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

            if (msg == NativeMethods.WM_MOUSEMOVE && _gesture == null && PointerFollower != null)
                QueueMove(mouseInfo.pt);

            // Fast path: if no action is in progress and SUPER is not down, pass immediately
            if (_gesture == null && !IsSuperDown())
            {
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            switch (msg)
            {
                case NativeMethods.WM_LBUTTONDOWN:
                case NativeMethods.WM_RBUTTONDOWN:
                    var wanted = msg == NativeMethods.WM_LBUTTONDOWN ? MouseAction.Drag : MouseAction.Resize;
                    // The same button again: its release was lost (lock screen, UAC prompt).
                    if (_gesture?.Action == wanted) Abandon();
                    if (_gesture == null && IsSuperDown() && Start(wanted, mouseInfo.pt))
                    {
                        KeyboardHook.NoteSuperUsed(); // releasing Win must not open the Start menu
                        return (IntPtr)1; // swallow click
                    }
                    break;

                case NativeMethods.WM_MOUSEMOVE:
                    if (_gesture != null) QueueMove(mouseInfo.pt);
                    break; // never swallow a move: that would hold the pointer in place

                case NativeMethods.WM_LBUTTONUP when _gesture?.Action == MouseAction.Drag:
                case NativeMethods.WM_RBUTTONUP when _gesture?.Action == MouseAction.Resize:
                    Finish(mouseInfo.pt);
                    return (IntPtr)1; // the press was swallowed, so the release must be too
            }
        }

        return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    /// <summary>
    /// Run something right after the hook has answered. Windows waits about 300 ms for a
    /// hook and then hands the click to the program anyway; swallowing only the release
    /// after that leaves the program with a button that is held for ever. So the callback
    /// itself never focuses, moves or tiles a window.
    /// </summary>
    private static void AfterHook(Action action) =>
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            try { action(); }
            catch (Exception ex) { Logger.Instance.Error("Error in Win+mouse action", ex); }
        });

    private IntPtr GetTargetWindow(NativeMethods.POINT pt)
    {
        var rawHwnd = NativeMethods.WindowFromPoint(pt);
        if (rawHwnd == IntPtr.Zero) return IntPtr.Zero;

        var rootHwnd = NativeMethods.GetAncestor(rawHwnd, NativeMethods.GA_ROOT);
        if (rootHwnd == IntPtr.Zero) rootHwnd = rawHwnd;

        var mw = _windowTracker.GetWindow(rootHwnd);
        return mw != null ? rootHwnd : IntPtr.Zero;
    }

    private bool Start(MouseAction action, NativeMethods.POINT pt)
    {
        var hwnd = GetTargetWindow(pt);
        if (hwnd == IntPtr.Zero || _windowTracker.GetWindow(hwnd) is not { } window) return false;

        NativeMethods.GetWindowRect(hwnd, out var bounds);
        var gesture = new Gesture
        {
            Action = action,
            Window = window,
            Workspace = _workspaceManager.FindWorkspaceForWindow(hwnd),
            StartPoint = pt,
            StartBounds = bounds,
        };
        if (action == MouseAction.Resize) PickResizeEdges(gesture);
        _gesture = gesture;

        AfterHook(() =>
        {
            NativeMethods.ForceForegroundWindow(hwnd);
            _workspaceManager.UpdateFocus(hwnd);
            Logger.Instance.Debug($"Started mouse {action} for window {hwnd}");
        });
        return true;
    }

    /// <summary>Note where the pointer is; the window follows once, with the latest position.</summary>
    private void QueueMove(NativeMethods.POINT pt)
    {
        _latestPoint = pt;
        if (_moveQueued) return;
        _moveQueued = true;
        AfterHook(() =>
        {
            _moveQueued = false;
            if (_gesture is { } gesture) Follow(gesture, _latestPoint);
            else PointerFollower?.Invoke();
        });
    }

    /// <summary>The button was released: carry out what the gesture asked for.</summary>
    private void Finish(NativeMethods.POINT pt)
    {
        if (_gesture is not { } gesture) return;
        _gesture = null;
        AfterHook(() =>
        {
            Follow(gesture, pt);
            if (gesture is { Action: MouseAction.Drag, Moved: true, Window.IsFloating: false })
                _dragTile.Commit(gesture.Window.Handle, pt.X, pt.Y);
        });
    }

    private void Abandon()
    {
        _gesture = null;
        _dragTile.Cancel();
    }

    private void Follow(Gesture g, NativeMethods.POINT pt)
    {
        int dx = pt.X - g.StartPoint.X;
        int dy = pt.Y - g.StartPoint.Y;
        if (!g.Moved && Math.Abs(dx) <= ClickTolerance && Math.Abs(dy) <= ClickTolerance) return;
        g.Moved = true;

        var hwnd = g.Window.Handle;
        var start = g.StartBounds;
        if (g.Window.IsFloating)
        {
            var (x, y, w, h) = g.Action == MouseAction.Drag
                ? (start.Left + dx, start.Top + dy, start.Width, start.Height)
                : (start.Left, start.Top, Math.Max(200, start.Width + dx), Math.Max(150, start.Height + dy));
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE
                | NativeMethods.SWP_DEFERERASE | NativeMethods.SWP_ASYNCWINDOWPOS);
        }
        else if (g.Action == MouseAction.Drag)
        {
            // Tiled window: it stays put while a translucent preview shows where it would land.
            _dragTile.Preview(hwnd, pt.X, pt.Y);
        }
        else if (g.Workspace is { } ws)
        {
            bool changed = false;
            foreach (var (edge, from) in g.Edges)
                changed |= _tilingEngine.MoveEdgeTo(ws, hwnd, edge, from + (edge.Axis() == Orientation.Horizontal ? dx : dy));
            if (changed) _tilingEngine.TileWorkspace(ws, animate: false);
        }
    }

    /// <summary>
    /// Per axis, the tile edge nearest the pointer follows it; when that one lies on the
    /// edge of the screen, the opposite one does.
    /// </summary>
    private void PickResizeEdges(Gesture g)
    {
        if (g.Workspace is not { } ws || g.Window.IsFloating) return;

        var hwnd = g.Window.Handle;
        bool right = g.StartPoint.X >= (g.StartBounds.Left + g.StartBounds.Right) / 2;
        bool down = g.StartPoint.Y >= (g.StartBounds.Top + g.StartBounds.Bottom) / 2;
        Pick(right ? Direction.Right : Direction.Left);
        Pick(down ? Direction.Down : Direction.Up);

        void Pick(Direction nearest)
        {
            var edge = ws.Layout.CanMoveEdge(hwnd, nearest) ? nearest : nearest.Opposite();
            if (ws.Layout.CanMoveEdge(hwnd, edge) && _tilingEngine.EdgePosition(ws, hwnd, edge) is { } start)
                g.Edges.Add((edge, start));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Uninstall();
    }
}
