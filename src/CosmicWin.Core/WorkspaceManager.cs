using CosmicWin.Core.Interop;

namespace CosmicWin.Core;

/// <summary>
/// One tiling layout: the windows of one monitor on one Windows virtual desktop
/// (or a monitor's scratchpad).
/// </summary>
public class Workspace
{
    /// <summary>A small number for logs and lookups; desktops are numbered as CosmicWin meets them.</summary>
    public int Id { get; init; }
    public int MonitorIndex { get; init; }

    /// <summary>The Windows virtual desktop this layout belongs to (empty when Windows does not say).</summary>
    public Guid DesktopId { get; init; }

    public List<ManagedWindow> Windows { get; } = new();

    private ManagedWindow? _focusedWindow;

    public ManagedWindow? FocusedWindow
    {
        get => _focusedWindow;
        set
        {
            _focusedWindow = value;
            if (value == null) return;
            FocusHistory.Remove(value);
            FocusHistory.Insert(0, value);
        }
    }

    /// <summary>Windows that had the focus, most recent first. A new window opens beside the first one that is tiled.</summary>
    internal List<ManagedWindow> FocusHistory { get; } = new();

    /// <summary>The tiling tree of this workspace.</summary>
    public CosmicWin.Layout.LayoutTree Layout { get; } = new();

    /// <summary>
    /// Auto-tiling switch for this workspace (COSMIC Super+Y). When off, windows float
    /// freely and nothing on this workspace is moved by the tiling engine.
    /// </summary>
    public bool TilingEnabled { get; set; } = true;

    /// <summary>
    /// A layout waiting to be used: from before tiling was switched off here, or from the
    /// previous run. The tiling engine loads it with the next retile.
    /// </summary>
    internal string? SavedLayout { get; set; }

    /// <summary>The layout text last written to the log, so only changes are logged.</summary>
    internal string? LastLoggedLayout { get; set; }

    /// <summary>True if this is a special overlay scratchpad workspace.</summary>
    public bool IsSpecial { get; init; } = false;
}

/// <summary>
/// Keeps one <see cref="Workspace"/> per (Windows virtual desktop, monitor). Windows owns
/// the desktops: it switches between them and shows and hides their windows. This class
/// only follows along, so the layout in view is always the one of the desktop in view.
/// The scratchpad is the one thing CosmicWin still parks itself.
/// </summary>
public sealed class WorkspaceManager
{
    private readonly MonitorManager _monitorManager;
    private readonly WindowTracker _windowTracker;
    private readonly Dictionary<(Guid Desktop, int Monitor), Workspace> _workspaces = new();
    private readonly Dictionary<Guid, int> _desktopNumbers = new(); // desktop -> Workspace.Id
    private readonly Dictionary<int, Workspace> _specialWorkspaces = new(); // monitorIndex -> Special Workspace
    private readonly Dictionary<int, bool> _specialWorkspaceVisible = new(); // monitorIndex -> is special ws visible
    private Guid _current;

    /// <summary>Fired after Windows switched to another virtual desktop.</summary>
    public event Action? DesktopChanged;

    /// <summary>Fired when windows need to be retiled on a workspace.</summary>
    public event Action<Workspace>? RetileRequested;

    public WorkspaceManager(MonitorManager monitorManager, WindowTracker windowTracker)
    {
        _monitorManager = monitorManager;
        _windowTracker = windowTracker;
    }

    /// <summary>
    /// Whether workspaces tile unless switched individually. Setting it applies to all of
    /// them, also to ones switched the other way before.
    /// </summary>
    public bool AutoTiling
    {
        get => _autoTiling;
        set
        {
            _autoTiling = value;
            foreach (var ws in _workspaces.Values) ws.TilingEnabled = value;
        }
    }
    private bool _autoTiling = true;

    /// <summary>The Windows virtual desktop in view (empty when Windows does not say).</summary>
    public Guid CurrentDesktop => _current;

    /// <summary>Forget every layout and find out which desktop is in view.</summary>
    public void Initialize()
    {
        _workspaces.Clear();
        _desktopNumbers.Clear();
        _current = DetectCurrentDesktop() ?? Guid.Empty;
        Logger.Instance.Info($"Workspaces follow Windows virtual desktops ({_monitorManager.Count} monitors, " +
                             $"{Math.Max(1, VirtualDesktops.Order().Count)} desktop(s))");
    }

    /// <summary>
    /// The desktop in view. A tracked window that Windows says is on the current desktop
    /// is the best witness; on an empty desktop Explorer's own record is used.
    /// </summary>
    private Guid? DetectCurrentDesktop()
    {
        var order = VirtualDesktops.Order();
        foreach (var w in _windowTracker.Windows)
        {
            if (VirtualDesktops.IsOnCurrent(w.Handle) != true) continue;
            if (VirtualDesktops.DesktopOf(w.Handle) is not { } id) continue;
            // A window shown on all desktops reports an id that is no desktop's.
            if (order.Count > 0 && !order.Contains(id)) continue;
            return id;
        }
        return VirtualDesktops.CurrentFromRegistry();
    }

    private Workspace GetOrCreate(Guid desktop, int monitorIndex)
    {
        if (_workspaces.TryGetValue((desktop, monitorIndex), out var ws)) return ws;

        if (!_desktopNumbers.TryGetValue(desktop, out int number))
        {
            number = _desktopNumbers.Count;
            _desktopNumbers[desktop] = number;
        }
        ws = new Workspace { Id = number, MonitorIndex = monitorIndex, DesktopId = desktop, TilingEnabled = AutoTiling };
        _workspaces[(desktop, monitorIndex)] = ws;
        return ws;
    }

    /// <summary>True if this workspace is the one showing on its monitor right now.</summary>
    public bool IsActive(Workspace ws) =>
        ws.IsSpecial ? IsSpecialWorkspaceVisible(ws.MonitorIndex) : ws.DesktopId == _current;

    private void Detach(Workspace ws, ManagedWindow w)
    {
        ws.Windows.Remove(w);
        ws.FocusHistory.Remove(w);
        if (ws.FocusedWindow == w) ws.FocusedWindow = ws.FocusHistory.FirstOrDefault() ?? ws.Windows.LastOrDefault();
    }

    /// <summary>
    /// Bring the workspaces in line with the monitors that are connected now (docking,
    /// undocking, a projector). The windows of a monitor that went away move to a remaining
    /// one on the same desktop, so nothing is left on a screen that no longer exists.
    /// </summary>
    public void ReconcileMonitors()
    {
        var live = _monitorManager.Monitors.Select(m => m.Index).ToHashSet();
        if (live.Count == 0) return;
        int fallback = live.Min();

        foreach (var from in _workspaces.Values.Where(ws => !live.Contains(ws.MonitorIndex)).ToList())
        {
            var to = GetOrCreate(from.DesktopId, fallback);
            foreach (var w in from.Windows)
            {
                w.MonitorIndex = fallback;
                to.Windows.Add(w);
            }
            if (from.Windows.Count > 0)
                Logger.Instance.Info($"Monitor {from.MonitorIndex} disconnected: {from.Windows.Count} window(s) moved to monitor {fallback}");
            _workspaces.Remove((from.DesktopId, from.MonitorIndex));
        }

        foreach (int gone in _specialWorkspaces.Keys.Where(k => !live.Contains(k)).ToList())
        {
            _specialWorkspaces.Remove(gone, out var special);
            _specialWorkspaceVisible.Remove(gone);
            if (special == null || special.Windows.Count == 0) continue;
            var target = GetSpecialWorkspace(fallback);
            foreach (var w in special.Windows)
            {
                w.MonitorIndex = fallback;
                target.Windows.Add(w);
            }
        }

        // Windows rearranges visible windows itself when the monitor layout changes, and
        // monitor numbers can shift. Visible windows follow the monitor they are on now.
        foreach (var active in _workspaces.Values.Where(ws => ws.DesktopId == _current).ToList())
        {
            foreach (var w in active.Windows.ToList())
            {
                if (!NativeMethods.IsWindow(w.Handle)) continue;
                var mon = _monitorManager.GetMonitorForWindow(w.Handle);
                if (mon == null || mon.Index == active.MonitorIndex) continue;

                var target = GetOrCreate(_current, mon.Index);
                Detach(active, w);
                w.MonitorIndex = mon.Index;
                w.WorkspaceId = target.Id;
                target.Windows.Add(w);
            }
        }
    }

    /// <summary>Put the windows found at startup on the workspace of their monitor and desktop.</summary>
    public void AssignExistingWindows()
    {
        if (DetectCurrentDesktop() is { } now) _current = now;

        foreach (var w in _windowTracker.Windows)
        {
            var mon = _monitorManager.GetMonitorForWindow(w.Handle);
            int monIdx = mon?.Index ?? 0;
            var ws = GetOrCreate(VirtualDesktops.DesktopOf(w.Handle) ?? _current, monIdx);
            w.MonitorIndex = monIdx;
            w.WorkspaceId = ws.Id;
            if (!ws.Windows.Contains(w)) ws.Windows.Add(w);
        }

        Logger.Instance.Info("Assigned existing windows to workspaces");
    }

    /// <summary>All layouts as they are now, to save them.</summary>
    public SavedLayouts CaptureLayouts()
    {
        var saved = new SavedLayouts { AutoTiling = AutoTiling };
        foreach (var ws in _workspaces.Values.Where(ws => ws.Windows.Count > 0))
        {
            if (_monitorManager.GetByIndex(ws.MonitorIndex) is not { } monitor) continue;
            saved.Workspaces.Add(new(ws.DesktopId, monitor.DeviceName, ws.TilingEnabled,
                ws.SavedLayout ?? ws.Layout.Save(),
                ws.Windows.Select(w => new SavedLayouts.SavedWindow(w.Handle, ProcessIdOf(w.Handle), w.ProcessName,
                    // Fullscreen counts as floating only while it lasts.
                    w.IsFloating && !w.IsFullscreen && !WindowTracker.IsFullscreenWindow(w.Handle))).ToList()));
        }
        return saved;
    }

    /// <summary>
    /// Put the windows found at startup back into the layouts of the previous run. Windows
    /// that closed since are left out, and new ones are added by the next retile as usual.
    /// </summary>
    public void RestoreLayouts(SavedLayouts saved)
    {
        int restored = 0;
        foreach (var from in saved.Workspaces)
        {
            if (_monitorManager.Monitors.FirstOrDefault(m => m.DeviceName == from.Monitor) is not { } monitor) continue;

            var ws = GetOrCreate(from.Desktop, monitor.Index);
            var layout = new CosmicWin.Layout.LayoutTree();
            if (from.Layout.Length > 0 && !layout.Load(from.Layout))
                Logger.Instance.Warn($"Saved layout not usable: {from.Layout}");

            var back = new HashSet<nint>();
            foreach (var known in from.Windows)
            {
                // Windows reuses handles: it is only the same window if the program matches too.
                var w = _windowTracker.GetWindow((nint)known.Handle);
                if (w == null || w.ProcessName != known.ProcessName || ProcessIdOf(w.Handle) != known.ProcessId) continue;
                if (VirtualDesktops.DesktopOf(w.Handle) is { } now && now != from.Desktop) continue;

                // Quitting put it where it was before tiling, which may be another monitor.
                if (FindWorkspaceForWindow(w.Handle) is { } current && current != ws)
                {
                    Detach(current, w);
                    w.MonitorIndex = ws.MonitorIndex;
                    w.WorkspaceId = ws.Id;
                    ws.Windows.Add(w);
                }
                w.IsFloating |= known.Floating;
                back.Add(w.Handle);
            }

            foreach (var gone in layout.Windows.Where(h => !back.Contains(h)).ToList()) layout.Remove(gone);
            if (!layout.IsEmpty) ws.SavedLayout = layout.Save();
            // Unless the setting for all workspaces was changed in the meantime.
            if (back.Count > 0 && saved.AutoTiling == AutoTiling) ws.TilingEnabled = from.Tiling;
            restored += back.Count;
        }
        Logger.Instance.Info($"Layouts of the previous run: {restored} of {saved.Workspaces.Sum(ws => ws.Windows.Count)} window(s) put back, " +
                             $"on {saved.Workspaces.Select(ws => ws.Desktop).Distinct().Count()} desktop(s)");
    }

    private static uint ProcessIdOf(IntPtr hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    /// <summary>
    /// The workspace on a monitor with the given number (see <see cref="Workspace.Id"/>).
    /// </summary>
    public Workspace? GetWorkspace(int monitorIndex, int workspaceId) =>
        _workspaces.Values.FirstOrDefault(ws => ws.MonitorIndex == monitorIndex && ws.Id == workspaceId);

    /// <summary>
    /// The workspace showing on a monitor: the one of the desktop in view.
    /// </summary>
    public Workspace? GetActiveWorkspace(int monitorIndex) =>
        _monitorManager.GetByIndex(monitorIndex) == null ? null : GetOrCreate(_current, monitorIndex);

    /// <summary>
    /// Add a new window to the workspace of its monitor, on the desktop Windows put it on.
    /// </summary>
    public void AddWindowToActiveWorkspace(ManagedWindow window)
    {
        var mon = _monitorManager.GetMonitorForWindow(window.Handle);
        int monIdx = mon?.Index ?? 0;

        var desktop = VirtualDesktops.DesktopOf(window.Handle);
        // A window Windows says is in view, on a desktop we did not think we were on:
        // the switch happened without a sign (both desktops were empty). Catch up.
        if (desktop is { } id && id != _current && VirtualDesktops.IsOnCurrent(window.Handle) == true)
        {
            var order = VirtualDesktops.Order();
            if (order.Count == 0 || order.Contains(id)) _current = id;
        }

        var ws = GetOrCreate(desktop ?? _current, monIdx);
        window.MonitorIndex = monIdx;
        window.WorkspaceId = ws.Id;

        if (!ws.Windows.Contains(window))
        {
            ws.Windows.Add(window);
            ws.FocusedWindow = window;
            if (IsActive(ws)) RetileRequested?.Invoke(ws);
        }
    }

    /// <summary>
    /// Remove a window from its workspace.
    /// </summary>
    public void RemoveWindow(IntPtr hwnd)
    {
        var ws = FindWorkspaceForWindow(hwnd);
        var w = ws?.Windows.FirstOrDefault(w => w.Handle == hwnd);
        if (ws == null || w == null) return;

        Detach(ws, w);
        if (IsActive(ws)) RetileRequested?.Invoke(ws);
    }

    /// <summary>
    /// Returns the workspace (on any monitor and desktop) that currently contains
    /// <paramref name="hwnd"/>, or <c>null</c> if the window is not tracked.
    /// </summary>
    public Workspace? FindWorkspaceForWindow(IntPtr hwnd)
    {
        foreach (var ws in _workspaces.Values)
            if (ws.Windows.Any(w => w.Handle == hwnd)) return ws;

        foreach (var specialWs in _specialWorkspaces.Values)
            if (specialWs.Windows.Any(w => w.Handle == hwnd)) return specialWs;

        return null;
    }

    /// <summary>
    /// Catch up with Windows after something about virtual desktops may have changed (a
    /// window was shown or hidden by a desktop switch, or moved in Task View). Windows that
    /// are now on another desktop move to that desktop's layout, and if the desktop in view
    /// changed, its layouts become the active ones.
    /// </summary>
    public void SyncDesktops()
    {
        var dirty = new HashSet<Workspace>();

        foreach (var ws in _workspaces.Values.ToList())
        {
            foreach (var w in ws.Windows.ToList())
            {
                if (!NativeMethods.IsWindow(w.Handle)) continue;
                if (VirtualDesktops.DesktopOf(w.Handle) is not { } id || id == ws.DesktopId) continue;

                var target = GetOrCreate(id, ws.MonitorIndex);
                Detach(ws, w);
                w.WorkspaceId = target.Id;
                target.Windows.Add(w);
                dirty.Add(ws);
                dirty.Add(target);
                Logger.Instance.Debug($"Window {w.Handle} ({w.ProcessName}) is now on desktop {target.Id + 1}");
            }
        }

        bool switched = DetectCurrentDesktop() is { } now && now != _current && Adopt(now);

        // Layouts of desktops that were removed (Windows moved their windows already).
        var order = VirtualDesktops.Order();
        if (order.Count > 0)
        {
            foreach (var ws in _workspaces.Values.Where(ws =>
                         ws.DesktopId != _current && ws.Windows.Count == 0 && !order.Contains(ws.DesktopId)).ToList())
                _workspaces.Remove((ws.DesktopId, ws.MonitorIndex));
        }

        foreach (var ws in switched ? _workspaces.Values.Where(IsActive).ToList() : dirty.Where(IsActive).ToList())
            RetileRequested?.Invoke(ws);

        if (switched) DesktopChanged?.Invoke();
    }

    private bool Adopt(Guid desktop)
    {
        _current = desktop;
        int number = GetOrCreate(desktop, _monitorManager.Monitors.FirstOrDefault()?.Index ?? 0).Id;
        Logger.Instance.Info($"Windows switched to virtual desktop {number + 1}");
        return true;
    }

    /// <summary>
    /// Move a window to a different monitor's active workspace.
    /// </summary>
    public void MoveWindowToMonitor(IntPtr hwnd, int targetMonitorIndex, bool fireRetile = true)
    {
        if (_monitorManager.GetByIndex(targetMonitorIndex) == null) return;

        var sourceWs = _workspaces.Values.FirstOrDefault(ws => ws.Windows.Any(w => w.Handle == hwnd));
        var window = sourceWs?.Windows.FirstOrDefault(w => w.Handle == hwnd);
        if (window == null || sourceWs == null) return;
        if (window.MonitorIndex == targetMonitorIndex) return;

        var targetWs = GetOrCreate(sourceWs.DesktopId, targetMonitorIndex);

        Detach(sourceWs, window);
        window.MonitorIndex = targetMonitorIndex;
        window.WorkspaceId = targetWs.Id;
        targetWs.Windows.Add(window);
        targetWs.FocusedWindow = window;

        if (fireRetile)
        {
            if (IsActive(sourceWs)) RetileRequested?.Invoke(sourceWs);
            RetileRequested?.Invoke(targetWs);
        }

        Logger.Instance.Info($"Moved window {hwnd} to monitor {targetMonitorIndex}");
    }

    /// <summary>
    /// Update the focused window of the workspace that holds it.
    /// </summary>
    public void UpdateFocus(IntPtr hwnd)
    {
        var ws = FindWorkspaceForWindow(hwnd);
        var w = ws?.Windows.FirstOrDefault(w => w.Handle == hwnd);
        if (ws != null && w != null) ws.FocusedWindow = w;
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
