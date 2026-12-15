using CosmicWin.Core.Interop;

namespace CosmicWin.Core;

/// <summary>
/// Represents a single virtual workspace on a monitor.
/// </summary>
public class Workspace
{
    public int Id { get; init; }
    public int MonitorIndex { get; init; }
    public List<ManagedWindow> Windows { get; } = new();
    public ManagedWindow? FocusedWindow { get; set; }

    /// <summary>The tiling tree of this workspace.</summary>
    public CosmicWin.Layout.LayoutTree Layout { get; } = new();

    /// <summary>
    /// Auto-tiling switch for this workspace (COSMIC Super+Y). When off, windows float
    /// freely and nothing on this workspace is moved by the tiling engine.
    /// </summary>
    public bool TilingEnabled { get; set; } = true;

    /// <summary>The layout text last written to the log, so only changes are logged.</summary>
    internal string? LastLoggedLayout { get; set; }

    /// <summary>True if this is a special overlay scratchpad workspace.</summary>
    public bool IsSpecial { get; init; } = false;
}

/// <summary>
/// Manages virtual workspaces per monitor. Each monitor has N independent workspaces.
/// Handles workspace switching, window assignment, and cross-workspace/monitor moves.
/// </summary>
public sealed class WorkspaceManager
{
    private readonly MonitorManager _monitorManager;
    private readonly WindowTracker _windowTracker;
    private readonly Dictionary<int, Workspace[]> _monitorWorkspaces = new(); // monitorIndex -> Workspace[]
    private readonly Dictionary<int, int> _activeWorkspaceIndex = new(); // monitorIndex -> active ws index
    private readonly Dictionary<int, Workspace> _specialWorkspaces = new(); // monitorIndex -> Special Workspace
    private readonly Dictionary<int, bool> _specialWorkspaceVisible = new(); // monitorIndex -> is special ws visible
    private int _workspaceCount;

    /// <summary>Fired when the active workspace changes on any monitor.</summary>
    public event Action<int, int>? WorkspaceSwitched; // monitorIndex, newWorkspaceId

    /// <summary>Fired when windows need to be retiled on a workspace.</summary>
    public event Action<Workspace>? RetileRequested;

    public WorkspaceManager(MonitorManager monitorManager, WindowTracker windowTracker)
    {
        _monitorManager = monitorManager;
        _windowTracker = windowTracker;
    }

    /// <summary>
    /// Initialize workspaces for all monitors.
    /// </summary>
    public void Initialize(int workspaceCount = 3)
    {
        _workspaceCount = workspaceCount;
        _monitorWorkspaces.Clear();
        _activeWorkspaceIndex.Clear();

        foreach (var mon in _monitorManager.Monitors)
        {
            var workspaces = new Workspace[workspaceCount];
            for (int i = 0; i < workspaceCount; i++)
            {
                workspaces[i] = new Workspace
                {
                    Id = i,
                    MonitorIndex = mon.Index,
                };
            }
            _monitorWorkspaces[mon.Index] = workspaces;
            _activeWorkspaceIndex[mon.Index] = 0;
        }

        Logger.Instance.Info($"Initialized {workspaceCount} workspaces per monitor ({_monitorManager.Count} monitors)");
    }

    /// <summary>
    /// Assign existing tracked windows to workspace 0 of their respective monitors.
    /// </summary>
    /// <summary>
    /// Bring the workspaces in line with the monitors that are connected now (docking,
    /// undocking, a projector). A new monitor gets its own set of workspaces. The windows
    /// of a monitor that went away move to the same-numbered workspace of a remaining one,
    /// so nothing is left on a screen that no longer exists.
    /// </summary>
    public void ReconcileMonitors()
    {
        var live = _monitorManager.Monitors.Select(m => m.Index).ToHashSet();
        if (live.Count == 0 || _workspaceCount == 0) return;

        foreach (int index in live)
        {
            if (_monitorWorkspaces.ContainsKey(index)) continue;
            var workspaces = new Workspace[_workspaceCount];
            for (int i = 0; i < _workspaceCount; i++)
                workspaces[i] = new Workspace { Id = i, MonitorIndex = index };
            _monitorWorkspaces[index] = workspaces;
            _activeWorkspaceIndex[index] = 0;
            Logger.Instance.Info($"Monitor {index} connected: workspaces created");
        }

        int fallback = live.Min();
        foreach (int gone in _monitorWorkspaces.Keys.Where(k => !live.Contains(k)).ToList())
        {
            var from = _monitorWorkspaces[gone];
            var to = _monitorWorkspaces[fallback];
            int moved = 0;
            for (int i = 0; i < from.Length && i < to.Length; i++)
            {
                foreach (var w in from[i].Windows)
                {
                    w.MonitorIndex = fallback;
                    to[i].Windows.Add(w);
                    moved++;
                }
                from[i].Windows.Clear();
                from[i].Layout.Clear();
            }

            if (_specialWorkspaces.Remove(gone, out var special) && special.Windows.Count > 0)
            {
                var target = GetSpecialWorkspace(fallback);
                foreach (var w in special.Windows)
                {
                    w.MonitorIndex = fallback;
                    target.Windows.Add(w);
                    moved++;
                }
            }

            _monitorWorkspaces.Remove(gone);
            _activeWorkspaceIndex.Remove(gone);
            _specialWorkspaceVisible.Remove(gone);
            Logger.Instance.Info($"Monitor {gone} disconnected: {moved} window(s) moved to monitor {fallback}");
        }

        // Windows rearranges visible windows itself when the monitor layout changes, and
        // monitor numbers can shift. Visible windows follow the monitor they are on now.
        foreach (var (monIdx, workspaces) in _monitorWorkspaces.ToList())
        {
            var active = workspaces[GetActiveWorkspaceIndex(monIdx)];
            foreach (var w in active.Windows.ToList())
            {
                if (!NativeMethods.IsWindow(w.Handle)) continue;
                var mon = _monitorManager.GetMonitorForWindow(w.Handle);
                if (mon == null || mon.Index == monIdx) continue;
                var target = GetActiveWorkspace(mon.Index);
                if (target == null) continue;

                active.Windows.Remove(w);
                if (active.FocusedWindow == w) active.FocusedWindow = active.Windows.LastOrDefault();
                w.MonitorIndex = mon.Index;
                w.WorkspaceId = target.Id;
                target.Windows.Add(w);
            }
        }
    }

    public void AssignExistingWindows()
    {
        foreach (var w in _windowTracker.Windows)
        {
            var mon = _monitorManager.GetMonitorForWindow(w.Handle);
            int monIdx = mon?.Index ?? 0;
            w.MonitorIndex = monIdx;
            w.WorkspaceId = 0;

            var ws = GetWorkspace(monIdx, 0);
            if (ws != null && !ws.Windows.Contains(w))
            {
                ws.Windows.Add(w);
            }
        }

        Logger.Instance.Info("Assigned existing windows to workspaces");
    }

    /// <summary>
    /// Get the workspace object for a given monitor and workspace index.
    /// </summary>
    public Workspace? GetWorkspace(int monitorIndex, int workspaceIndex)
    {
        if (_monitorWorkspaces.TryGetValue(monitorIndex, out var workspaces) &&
            workspaceIndex >= 0 && workspaceIndex < workspaces.Length)
            return workspaces[workspaceIndex];
        return null;
    }

    /// <summary>
    /// Get the active workspace for a given monitor.
    /// </summary>
    public Workspace? GetActiveWorkspace(int monitorIndex)
    {
        if (_activeWorkspaceIndex.TryGetValue(monitorIndex, out var wsIndex))
            return GetWorkspace(monitorIndex, wsIndex);
        return null;
    }

    /// <summary>
    /// Get the active workspace index for a monitor.
    /// </summary>
    public int GetActiveWorkspaceIndex(int monitorIndex)
    {
        return _activeWorkspaceIndex.TryGetValue(monitorIndex, out var idx) ? idx : 0;
    }

    /// <summary>
    /// Switch to a different workspace on a monitor (virtual mode).
    /// Moves old workspace windows off-screen and restores new workspace windows.
    /// Does NOT use SW_HIDE to avoid apps misbehaving/closing.
    /// </summary>
    public void SwitchWorkspace(int monitorIndex, int workspaceIndex)
    {
        if (workspaceIndex < 0 || workspaceIndex >= _workspaceCount) return;
        if (!_activeWorkspaceIndex.TryGetValue(monitorIndex, out var currentIdx)) return;
        if (currentIdx == workspaceIndex) return; // Already on this workspace

        var oldWs = GetWorkspace(monitorIndex, currentIdx);
        var newWs = GetWorkspace(monitorIndex, workspaceIndex);
        if (oldWs == null || newWs == null) return;

        // Move old workspace windows off-screen (preserves window state, no close risk)
        foreach (var w in oldWs.Windows)
        {
            if (!w.IsMinimized && NativeMethods.IsWindow(w.Handle))
            {
                // Save current bounds before moving off-screen
                NativeMethods.GetWindowRect(w.Handle, out var rect);
                w.Bounds = rect;
                NativeMethods.SetWindowPosChecked(w.Handle, IntPtr.Zero,
                    -32000, -32000, rect.Width, rect.Height,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING, "park workspace");
            }
        }

        _activeWorkspaceIndex[monitorIndex] = workspaceIndex;

        // Restore any windows that were hidden via SW_HIDE (e.g. by MoveWindowToWorkspace).
        // Off-screen windows (-32000) are already visible and will be repositioned by TileWorkspace.
        // Windows hidden via SW_HIDE must be explicitly shown first, otherwise TileWorkspace
        // positions them correctly but they remain invisible.
        foreach (var w in newWs.Windows)
        {
            if (!w.IsMinimized && NativeMethods.IsWindow(w.Handle)
                && !NativeMethods.IsWindowVisible(w.Handle))
            {
                NativeMethods.ShowWindow(w.Handle, NativeMethods.SW_SHOWNOACTIVATE);
            }
        }

        // Retile the new workspace (positions all windows on-screen via SWP_SHOWWINDOW)
        RetileRequested?.Invoke(newWs);

        // Focus the last focused window on the new workspace
        if (newWs.FocusedWindow != null && NativeMethods.IsWindow(newWs.FocusedWindow.Handle))
        {
            NativeMethods.ForceForegroundWindow(newWs.FocusedWindow.Handle);
        }
        else if (newWs.Windows.Count > 0)
        {
            NativeMethods.ForceForegroundWindow(newWs.Windows[0].Handle);
        }

        Logger.Instance.Info($"Switched monitor {monitorIndex} to workspace {workspaceIndex}");
        WorkspaceSwitched?.Invoke(monitorIndex, workspaceIndex);
    }

    /// <summary>
    /// Add a window to the active workspace of its monitor.
    /// </summary>
    public void AddWindowToActiveWorkspace(ManagedWindow window)
    {
        var mon = _monitorManager.GetMonitorForWindow(window.Handle);
        int monIdx = mon?.Index ?? 0;
        int wsIdx = GetActiveWorkspaceIndex(monIdx);

        window.MonitorIndex = monIdx;
        window.WorkspaceId = wsIdx;

        var ws = GetWorkspace(monIdx, wsIdx);
        if (ws != null && !ws.Windows.Contains(window))
        {
            ws.Windows.Add(window);
            ws.FocusedWindow = window;
            RetileRequested?.Invoke(ws);
        }
    }

    /// <summary>
    /// Remove a window from its workspace.
    /// </summary>
    public void RemoveWindow(IntPtr hwnd)
    {
        foreach (var (monIdx, workspaces) in _monitorWorkspaces)
        {
            foreach (var ws in workspaces)
            {
                var w = ws.Windows.FirstOrDefault(w => w.Handle == hwnd);
                if (w != null)
                {
                    ws.Windows.Remove(w);
                    if (ws.FocusedWindow?.Handle == hwnd)
                        ws.FocusedWindow = ws.Windows.LastOrDefault();

                    // Only retile if this is the active workspace
                    if (GetActiveWorkspaceIndex(monIdx) == ws.Id)
                        RetileRequested?.Invoke(ws);

                    return;
                }
            }
        }

        foreach (var (monIdx, specialWs) in _specialWorkspaces)
        {
            var w = specialWs.Windows.FirstOrDefault(w => w.Handle == hwnd);
            if (w != null)
            {
                specialWs.Windows.Remove(w);
                if (specialWs.FocusedWindow?.Handle == hwnd)
                    specialWs.FocusedWindow = specialWs.Windows.LastOrDefault();

                if (IsSpecialWorkspaceVisible(monIdx))
                    RetileRequested?.Invoke(specialWs);

                return;
            }
        }
    }

    /// <summary>
    /// Returns the workspace (on any monitor) that currently contains <paramref name="hwnd"/>,
    /// or <c>null</c> if the window is not tracked.
    /// </summary>
    public Workspace? FindWorkspaceForWindow(IntPtr hwnd)
    {
        foreach (var (_, workspaces) in _monitorWorkspaces)
        {
            foreach (var ws in workspaces)
            {
                if (ws.Windows.Any(w => w.Handle == hwnd))
                    return ws;
            }
        }

        foreach (var specialWs in _specialWorkspaces.Values)
        {
            if (specialWs.Windows.Any(w => w.Handle == hwnd))
                return specialWs;
        }

        return null;
    }

    /// <summary>
    /// Move a window to a different workspace.
    /// </summary>
    public void MoveWindowToWorkspace(IntPtr hwnd, int targetWorkspaceIndex)
    {
        if (targetWorkspaceIndex < 0 || targetWorkspaceIndex >= _workspaceCount) return;

        ManagedWindow? window = null;
        Workspace? sourceWs = null;
        int sourceMonitor = 0;

        // Find the window
        foreach (var (monIdx, workspaces) in _monitorWorkspaces)
        {
            foreach (var ws in workspaces)
            {
                var w = ws.Windows.FirstOrDefault(w => w.Handle == hwnd);
                if (w != null)
                {
                    window = w;
                    sourceWs = ws;
                    sourceMonitor = monIdx;
                    break;
                }
            }
            if (window != null) break;
        }

        if (window == null || sourceWs == null) return;

        var targetWs = GetWorkspace(sourceMonitor, targetWorkspaceIndex);
        if (targetWs == null || targetWs == sourceWs) return;

        // Move window
        sourceWs.Windows.Remove(window);
        if (sourceWs.FocusedWindow?.Handle == hwnd)
            sourceWs.FocusedWindow = sourceWs.Windows.LastOrDefault();

        window.WorkspaceId = targetWorkspaceIndex;
        targetWs.Windows.Add(window);

        // If moving to a non-active workspace, move off-screen (same as SwitchWorkspace).
        // SW_HIDE is intentionally avoided — some apps misbehave when hidden
        // (lose focus state, drop cached resources, etc.).
        // The window is restored to the correct position when the workspace is switched to.
        if (GetActiveWorkspaceIndex(sourceMonitor) != targetWorkspaceIndex)
        {
            NativeMethods.GetWindowRect(hwnd, out var offRect);
            NativeMethods.SetWindowPosChecked(hwnd, IntPtr.Zero,
                -32000, -32000, offRect.Width, offRect.Height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING, "park moved window");
        }

        // Retile both workspaces if they're active
        if (GetActiveWorkspaceIndex(sourceMonitor) == sourceWs.Id)
            RetileRequested?.Invoke(sourceWs);
        if (GetActiveWorkspaceIndex(sourceMonitor) == targetWs.Id)
            RetileRequested?.Invoke(targetWs);

        Logger.Instance.Info($"Moved window {hwnd} to workspace {targetWorkspaceIndex}");
    }

    /// <summary>
    /// Move a window to a different monitor's active workspace.
    /// </summary>
    public void MoveWindowToMonitor(IntPtr hwnd, int targetMonitorIndex, bool fireRetile = true)
    {
        var targetMon = _monitorManager.GetByIndex(targetMonitorIndex);
        if (targetMon == null) return;

        ManagedWindow? window = null;
        Workspace? sourceWs = null;

        // Find the window
        foreach (var (monIdx, workspaces) in _monitorWorkspaces)
        {
            foreach (var ws in workspaces)
            {
                var w = ws.Windows.FirstOrDefault(w => w.Handle == hwnd);
                if (w != null)
                {
                    window = w;
                    sourceWs = ws;
                    break;
                }
            }
            if (window != null) break;
        }

        if (window == null || sourceWs == null) return;
        if (window.MonitorIndex == targetMonitorIndex) return;

        int targetWsIdx = GetActiveWorkspaceIndex(targetMonitorIndex);
        var targetWs = GetWorkspace(targetMonitorIndex, targetWsIdx);
        if (targetWs == null) return;

        // Remove from source
        sourceWs.Windows.Remove(window);
        if (sourceWs.FocusedWindow?.Handle == hwnd)
            sourceWs.FocusedWindow = sourceWs.Windows.LastOrDefault();

        // Add to target
        window.MonitorIndex = targetMonitorIndex;
        window.WorkspaceId = targetWsIdx;
        targetWs.Windows.Add(window);
        targetWs.FocusedWindow = window;

        // Retile both
        int sourceMonIdx = sourceWs.MonitorIndex;
        if (fireRetile)
        {
            if (GetActiveWorkspaceIndex(sourceMonIdx) == sourceWs.Id)
                RetileRequested?.Invoke(sourceWs);
            RetileRequested?.Invoke(targetWs);
        }

        Logger.Instance.Info($"Moved window {hwnd} to monitor {targetMonitorIndex}");
    }

    /// <summary>
    /// Update the focused window for the active workspace of the appropriate monitor.
    /// </summary>
    public void UpdateFocus(IntPtr hwnd)
    {
        foreach (var (monIdx, workspaces) in _monitorWorkspaces)
        {
            var activeWs = GetActiveWorkspace(monIdx);
            if (activeWs == null) continue;

            var w = activeWs.Windows.FirstOrDefault(w => w.Handle == hwnd);
            if (w != null)
            {
                activeWs.FocusedWindow = w;
                return;
            }
        }

        foreach (var specialWs in _specialWorkspaces.Values)
        {
            var w = specialWs.Windows.FirstOrDefault(w => w.Handle == hwnd);
            if (w != null)
            {
                specialWs.FocusedWindow = w;
                return;
            }
        }
    }

    /// <summary>
    /// Get the monitor index that the focused/active window is on.
    /// </summary>
    public int GetFocusedMonitorIndex()
    {
        var fgHwnd = NativeMethods.GetForegroundWindow();
        var mon = _monitorManager.GetMonitorForWindow(fgHwnd);
        return mon?.Index ?? 0;
    }

    public Workspace GetSpecialWorkspace(int monitorIndex)
    {
        if (!_specialWorkspaces.TryGetValue(monitorIndex, out var ws))
        {
            ws = new Workspace
            {
                Id = -1,
                MonitorIndex = monitorIndex,
                IsSpecial = true,
            };
            _specialWorkspaces[monitorIndex] = ws;
            _specialWorkspaceVisible[monitorIndex] = false;
        }
        return ws;
    }

    public bool IsSpecialWorkspaceVisible(int monitorIndex)
    {
        return _specialWorkspaceVisible.TryGetValue(monitorIndex, out var v) && v;
    }

    public void ToggleSpecialWorkspace(int monitorIndex)
    {
        var specialWs = GetSpecialWorkspace(monitorIndex);
        bool isVisible = IsSpecialWorkspaceVisible(monitorIndex);

        if (isVisible)
        {
            // Hide special workspace windows off-screen
            foreach (var w in specialWs.Windows)
            {
                if (!w.IsMinimized && NativeMethods.IsWindow(w.Handle))
                {
                    NativeMethods.GetWindowRect(w.Handle, out var rect);
                    w.Bounds = rect;
                    NativeMethods.SetWindowPosChecked(w.Handle, IntPtr.Zero,
                        -32000, -32000, rect.Width, rect.Height,
                        NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING, "show workspace");
                }
            }
            _specialWorkspaceVisible[monitorIndex] = false;

            // Re-focus current workspace window
            var currentWs = GetActiveWorkspace(monitorIndex);
            if (currentWs?.FocusedWindow != null && NativeMethods.IsWindow(currentWs.FocusedWindow.Handle))
            {
                NativeMethods.ForceForegroundWindow(currentWs.FocusedWindow.Handle);
            }
            Logger.Instance.Info($"Special workspace on monitor {monitorIndex} hidden");
        }
        else
        {
            // Show special workspace windows
            _specialWorkspaceVisible[monitorIndex] = true;
            foreach (var w in specialWs.Windows)
            {
                if (!w.IsMinimized && NativeMethods.IsWindow(w.Handle) && !NativeMethods.IsWindowVisible(w.Handle))
                {
                    NativeMethods.ShowWindow(w.Handle, NativeMethods.SW_SHOWNOACTIVATE);
                }
            }

            RetileRequested?.Invoke(specialWs);

            if (specialWs.FocusedWindow != null && NativeMethods.IsWindow(specialWs.FocusedWindow.Handle))
            {
                NativeMethods.ForceForegroundWindow(specialWs.FocusedWindow.Handle);
            }
            else if (specialWs.Windows.Count > 0)
            {
                NativeMethods.ForceForegroundWindow(specialWs.Windows[0].Handle);
            }
            Logger.Instance.Info($"Special workspace on monitor {monitorIndex} shown");
        }
    }

    public void MoveWindowToSpecialWorkspace(IntPtr hwnd)
    {
        var window = _windowTracker.GetWindow(hwnd);
        if (window == null) return;

        var currentWs = FindWorkspaceForWindow(hwnd);
        if (currentWs == null) return;

        int monIdx = window.MonitorIndex;
        var specialWs = GetSpecialWorkspace(monIdx);
        if (currentWs == specialWs) return;

        currentWs.Windows.Remove(window);
        if (currentWs.FocusedWindow == window)
            currentWs.FocusedWindow = currentWs.Windows.FirstOrDefault();

        specialWs.Windows.Add(window);
        window.WorkspaceId = -1;
        specialWs.FocusedWindow = window;

        RetileRequested?.Invoke(currentWs);

        if (IsSpecialWorkspaceVisible(monIdx))
        {
            RetileRequested?.Invoke(specialWs);
        }
        else
        {
            NativeMethods.GetWindowRect(window.Handle, out var rect);
            window.Bounds = rect;
            NativeMethods.SetWindowPosChecked(window.Handle, IntPtr.Zero,
                -32000, -32000, rect.Width, rect.Height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING, "park window");
        }

        Logger.Instance.Info($"Moved window {window.Handle} ({window.ProcessName}) to special workspace on monitor {monIdx}");
    }
}
