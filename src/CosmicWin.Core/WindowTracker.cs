using System.Runtime.InteropServices;
using CosmicWin.Core.Interop;

namespace CosmicWin.Core;

/// <summary>Why a window is, or is not, managed. Written to the log by its name.</summary>
public enum WindowVerdict
{
    Manage, NotAWindow, Invisible, NoTitle, Child, Disabled, Elevated, ToolWindow, NoActivate,
    Cloaked, OffScreen, TooSmall, SystemWindow, PopupOrDialog, OwnProcess, ExcludedClass,
    ExcludedProcess, PictureInPicture,
}

/// <summary>
/// Represents a window being managed by CosmicWin.
/// </summary>
public class ManagedWindow
{
    public IntPtr Handle { get; init; }
    public string Title { get; set; } = "";
    public string ClassName { get; init; } = "";
    public string ProcessName { get; init; } = "";
    public NativeMethods.RECT Bounds { get; set; }
    public int WorkspaceId { get; set; }
    public int MonitorIndex { get; set; }
    public bool IsFloating { get; set; }
    public bool IsFullscreen { get; set; }

    /// <summary>The window was always on top by its own choice before CosmicWin made it fullscreen.</summary>
    public bool WasTopmost { get; set; }
    public bool IsMinimized { get; set; }

    /// <summary>The window was hidden and has not been seen visible since (closed to the tray).</summary>
    internal bool IsHidden { get; set; }

    /// <summary>CosmicWin hid the window itself, for a moment, and has to show it again.</summary>
    internal bool HiddenByCosmicWin { get; set; }

    /// <summary>
    /// Saved bounds before going fullscreen or being tiled, for restoration.
    /// </summary>
    public NativeMethods.RECT? SavedBounds { get; set; }

    /// <summary>
    /// Original bounds captured when the window is first managed, for restore-on-exit.
    /// </summary>
    public NativeMethods.RECT OriginalBounds { get; init; }

    /// <summary>
    /// Original WINDOWPLACEMENT captured for proper restore (maximized state, etc.).
    /// </summary>
    public NativeMethods.WINDOWPLACEMENT OriginalPlacement { get; init; }

    public void RefreshBounds()
    {
        if (NativeMethods.GetWindowRect(Handle, out var rect))
            Bounds = rect;
    }

    public void RefreshTitle()
    {
        Title = NativeMethods.GetWindowTitle(Handle);
    }

    // Used in log lines. Deliberately the process name, not the title: captions can hold
    // document names, mail subjects or browser tabs, and logs get shared for bug reports.
    public override string ToString() => $"[{Handle}] {ProcessName} class={ClassName} WS={WorkspaceId} Mon={MonitorIndex}{(IsFloating ? " floating" : "")}{(IsMinimized ? " minimized" : "")}";
}

/// <summary>
/// Tracks all managed windows using Win32 event hooks.
/// Provides window discovery and lifecycle event forwarding.
/// </summary>
public sealed class WindowTracker : IDisposable
{
    private readonly Dictionary<IntPtr, ManagedWindow> _windows = new();
    private readonly object _lock = new();
    private IntPtr _eventHookCreate;
    private IntPtr _eventHookForeground;
    private IntPtr _eventHookDestroy;
    private IntPtr _eventHookMoveSizeEnd;
    private IntPtr _eventHookMinimizeEnd;
    private IntPtr _eventHookMinimizeStart;
    private IntPtr _eventHookCloak;
    private IntPtr _eventHookVisibility;
    private NativeMethods.WinEventDelegate? _visibilityCallback;
    private NativeMethods.WinEventDelegate? _cloakCallback;
    private NativeMethods.WinEventDelegate? _createCallback;
    private NativeMethods.WinEventDelegate? _foregroundCallback;
    private NativeMethods.WinEventDelegate? _destroyCallback;
    private NativeMethods.WinEventDelegate? _moveSizeEndCallback;
    private NativeMethods.WinEventDelegate? _minimizeEndCallback;
    private NativeMethods.WinEventDelegate? _minimizeStartCallback;
    private bool _disposed;

    private IntPtr _activeWindowHandle;

    // Exclusion lists
    private HashSet<string> _excludedProcessNames = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _excludedClassNames = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _allowPopupProcessNames = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _allowPopupClassNames = new(StringComparer.OrdinalIgnoreCase);

    // Our own process ID — never manage our own windows
    private readonly uint _ownPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

    public IntPtr ActiveWindowHandle => _activeWindowHandle;

    /// <summary>Fired when a new manageable window is detected.</summary>
    public event Action<ManagedWindow>? WindowAdded;

    /// <summary>Fired when a managed window is destroyed.</summary>
    public event Action<IntPtr>? WindowRemoved;

    /// <summary>Fired when the foreground (focused) window changes.</summary>
    public event Action<IntPtr>? FocusChanged;

    /// <summary>Fired when a managed window finishes being moved/resized by the user.</summary>
    public event Action<IntPtr>? WindowMoveSizeEnd;

    /// <summary>Fired when the user starts dragging or resizing a managed window.</summary>
    public event Action<IntPtr>? WindowMoveSizeStart;

    /// <summary>Fired when a window is restored from minimized state.</summary>
    public event Action<IntPtr>? WindowRestored;

    /// <summary>Fires on the UI thread when a tracked window is minimized.</summary>
    public event Action<IntPtr>? WindowMinimized;

    /// <summary>Fires on the UI thread when a tracked window is hidden (closed to the tray) or shown again.</summary>
    public event Action<IntPtr>? WindowVisibilityChanged;

    /// <summary>
    /// Windows showed or hid a window without the program asking for it, which is what a
    /// virtual desktop switch (or a move in Task View) looks like from outside.
    /// </summary>
    public event Action? DesktopVisibilityChanged;

    public IReadOnlyList<ManagedWindow> Windows
    {
        get { lock (_lock) return _windows.Values.ToList().AsReadOnly(); }
    }

    public ManagedWindow? GetWindow(IntPtr hwnd)
    {
        lock (_lock)
            return _windows.TryGetValue(hwnd, out var w) ? w : null;
    }

    public ManagedWindow? ActiveWindow
    {
        get
        {
            lock (_lock)
                return _windows.TryGetValue(_activeWindowHandle, out var w) ? w : null;
        }
    }

    /// <summary>
    /// Update the exclusion lists (process names and class names to ignore).
    /// </summary>
    public void SetExclusions(
        IEnumerable<string> processNames,
        IEnumerable<string> classNames,
        IEnumerable<string>? allowPopupProcessNames = null,
        IEnumerable<string>? allowPopupClassNames = null)
    {
        _excludedProcessNames = new HashSet<string>(processNames, StringComparer.OrdinalIgnoreCase);
        _excludedClassNames = new HashSet<string>(classNames, StringComparer.OrdinalIgnoreCase);
        _allowPopupProcessNames = new HashSet<string>(
            allowPopupProcessNames ?? Enumerable.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);
        _allowPopupClassNames = new HashSet<string>(
            allowPopupClassNames ?? Enumerable.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);
        Logger.Instance.Info($"Exclusions updated: {_excludedProcessNames.Count} processes, {_excludedClassNames.Count} classes");
    }

    /// <summary>
    /// Restore all managed windows to their original position and placement.
    /// Called during application shutdown.
    /// </summary>
    public void RestoreAllWindows()
    {
        List<ManagedWindow> windows;
        lock (_lock)
            windows = _windows.Values.ToList();

        int restored = 0;
        foreach (var w in windows)
        {
            try
            {
                if (!NativeMethods.IsWindow(w.Handle)) continue;

                // Nobody would take it off the top once CosmicWin is gone
                if (w.IsFullscreen && !w.WasTopmost)
                    NativeMethods.SetWindowPos(w.Handle, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

                // Closed to the tray by its app: give it its place back, but do not open it
                bool keepHidden = !NativeMethods.IsWindowVisible(w.Handle) && !w.HiddenByCosmicWin;

                // Restore original placement (handles maximized state, etc.)
                var placement = w.OriginalPlacement;
                if (placement.length > 0)
                {
                    if (keepHidden) placement.showCmd = NativeMethods.SW_HIDE;
                    NativeMethods.SetWindowPlacement(w.Handle, ref placement);
                    restored++;
                }
                else if (!keepHidden)
                {
                    // Fallback: restore original bounds directly
                    var r = w.OriginalBounds;
                    if (r.Width > 0 && r.Height > 0)
                    {
                        NativeMethods.ShowWindow(w.Handle, NativeMethods.SW_RESTORE);
                        NativeMethods.SetWindowPos(w.Handle, IntPtr.Zero,
                            r.Left, r.Top, r.Width, r.Height,
                            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                        restored++;
                    }
                }

                // Make sure windows CosmicWin hid are shown
                if (!keepHidden && !NativeMethods.IsWindowVisible(w.Handle))
                    NativeMethods.ShowWindow(w.Handle, NativeMethods.SW_SHOW);

                // A window adopted while it was parked off-screen (left there by an earlier
                // instance that was killed) has no sensible original position: bring it
                // back onto the primary screen instead of restoring it out of sight.
                if (!NativeMethods.IsIconic(w.Handle)
                    && NativeMethods.GetWindowRect(w.Handle, out var now)
                    && (now.Left <= -30000 || now.Top <= -30000))
                {
                    NativeMethods.SetWindowPos(w.Handle, IntPtr.Zero,
                        80, 80, Math.Max(now.Width, 400), Math.Max(now.Height, 300),
                        NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                }
            }
            catch (Exception ex)
            {
                Logger.Instance.Error($"Failed to restore window {w.Handle}: {ex.Message}");
            }
        }

        Logger.Instance.Info($"Restored {restored} window(s) to original positions");
    }

    /// <summary>
    /// Get the process name for a window handle (lightweight, zero managed Process allocations).
    /// </summary>
    private static string GetProcessNameForWindow(IntPtr hwnd)
    {
        try
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            return NativeMethods.GetProcessName(pid);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogOnce(Logger.Level.DEBUG, "procname|" + ex.GetType().Name,
                $"Could not read the process name of [{hwnd}]: {ex.GetType().Name}: {ex.Message}");
            return string.Empty;
        }
    }

    /// <summary>
    /// Start tracking windows: install event hooks and enumerate existing windows.
    /// Must be called from a thread with a message pump.
    /// </summary>
    public void Start(MonitorManager monitorManager)
    {
        // Keep delegate references alive to prevent GC
        _createCallback = OnWinEventCreate;
        _foregroundCallback = OnWinEventForeground;
        _destroyCallback = OnWinEventDestroy;
        _moveSizeEndCallback = OnWinEventMoveSizeEnd;
        _minimizeEndCallback = OnWinEventMinimizeEnd;
        _minimizeStartCallback = OnWinEventMinimizeStart;
        _cloakCallback = OnWinEventCloak;
        _visibilityCallback = OnWinEventVisibility;

        _eventHookCreate = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_CREATE, NativeMethods.EVENT_OBJECT_SHOW,
            IntPtr.Zero, _createCallback,
            0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        _eventHookDestroy = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_DESTROY, NativeMethods.EVENT_OBJECT_DESTROY,
            IntPtr.Zero, _destroyCallback,
            0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        _eventHookForeground = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _foregroundCallback,
            0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        _eventHookMoveSizeEnd = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MOVESIZESTART, NativeMethods.EVENT_SYSTEM_MOVESIZEEND,
            IntPtr.Zero, _moveSizeEndCallback,
            0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        // MinimizeStart fires when a window is being minimized → update cached flag & retile.
        _eventHookMinimizeStart = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZESTART,
            IntPtr.Zero, _minimizeStartCallback,
            0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        // MinimizeEnd fires when a window is restored from minimized state.
        // We use this to trigger a retile so the window fills its BSP slot again.
        _eventHookMinimizeEnd = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MINIMIZEEND, NativeMethods.EVENT_SYSTEM_MINIMIZEEND,
            IntPtr.Zero, _minimizeEndCallback,
            0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        // Cloaked / uncloaked: Windows hides and shows windows this way when the user
        // switches virtual desktops.
        _eventHookCloak = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_CLOAKED, NativeMethods.EVENT_OBJECT_UNCLOAKED,
            IntPtr.Zero, _cloakCallback,
            0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        // Shown / hidden by the program itself: closing to the tray only hides the window.
        _eventHookVisibility = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_SHOW, NativeMethods.EVENT_OBJECT_HIDE,
            IntPtr.Zero, _visibilityCallback,
            0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        var hooks = new (string name, IntPtr handle)[]
        {
            ("create", _eventHookCreate), ("destroy", _eventHookDestroy), ("foreground", _eventHookForeground),
            ("move/size end", _eventHookMoveSizeEnd), ("minimize start", _eventHookMinimizeStart),
            ("minimize end", _eventHookMinimizeEnd), ("cloak", _eventHookCloak),
            ("show/hide", _eventHookVisibility),
        };
        var missing = hooks.Where(h => h.handle == IntPtr.Zero).Select(h => h.name).ToList();
        if (missing.Count == 0)
            Logger.Instance.Info("Window event hooks installed");
        else
            Logger.Instance.Error($"Window event hooks NOT installed: {string.Join(", ", missing)}. " +
                                  "CosmicWin will not notice those window events.");

        // Enumerate existing windows
        EnumerateExistingWindows(monitorManager);
        KnownWindows = new HashSet<IntPtr>(); // handles are reused: only good for the start

        // Track current foreground
        _activeWindowHandle = NativeMethods.GetForegroundWindow();
    }

    /// <summary>
    /// Discover all currently visible, manageable windows.
    /// </summary>
    private void EnumerateExistingWindows(MonitorManager monitorManager)
    {
        var discovered = new List<ManagedWindow>();

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (IsManageableWindow(hwnd))
            {
                var mon = monitorManager.GetMonitorForWindow(hwnd);
                NativeMethods.GetWindowRect(hwnd, out var rect);

                var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
                NativeMethods.GetWindowPlacement(hwnd, ref placement);

                var mw = new ManagedWindow
                {
                    Handle = hwnd,
                    Title = NativeMethods.GetWindowTitle(hwnd),
                    ClassName = NativeMethods.GetWindowClassName(hwnd),
                    ProcessName = GetProcessNameForWindow(hwnd),
                    Bounds = rect,
                    OriginalBounds = rect,
                    OriginalPlacement = placement,
                    MonitorIndex = mon?.Index ?? 0,
                    WorkspaceId = 0, // Default to workspace 0
                    IsMinimized = NativeMethods.IsIconic(hwnd),
                    IsFloating = IsPopupOrDialog(hwnd), // dialogs/owned windows auto-float
                };

                lock (_lock)
                    _windows[hwnd] = mw;

                discovered.Add(mw);
            }
            return true;
        }, IntPtr.Zero);

        Logger.Instance.Info($"Discovered {discovered.Count} existing window(s)");
        foreach (var w in discovered)
            Logger.Instance.Debug($"  {w}");
    }

    /// <summary>
    /// Add a window to tracking manually (used during initial tiling).
    /// </summary>
    public void TrackWindow(ManagedWindow window)
    {
        lock (_lock)
            _windows[window.Handle] = window;
    }

    /// <summary>
    /// Remove a window from tracking.
    /// </summary>
    public bool UntrackWindow(IntPtr hwnd)
    {
        lock (_lock)
            return _windows.Remove(hwnd);
    }

    /// <summary>
    /// Determine if a window should be managed by CosmicWin.
    /// Uses a filter pipeline inspired by Komorebi's should_manage():
    ///   1. Basic validity (IsWindow, IsWindowVisible, has title)
    ///   2. Style checks (child, disabled, tool, noactivate, noredirectionbitmap)
    ///   3. Cloaked / phantom / offscreen / tiny checks
    ///   4. System window class blocklist
    ///   5. Own-process exclusion
    ///   6. User-configured exclusion lists
    /// </summary>
    public bool IsManageableWindow(IntPtr hwnd)
    {
        var verdict = Classify(hwnd);
        NoteVerdict(hwnd, verdict);
        return verdict == WindowVerdict.Manage;
    }

    private readonly HashSet<(IntPtr, WindowVerdict)> _notedVerdicts = new();

    /// <summary>
    /// Write down, once per window and reason, why a real-looking window is left alone.
    /// "Why doesn't program X tile?" is answered by this line. No title is logged.
    /// </summary>
    private void NoteVerdict(IntPtr hwnd, WindowVerdict verdict)
    {
        // Invisible, untitled and child windows come by the thousand and are never a surprise.
        if (verdict is WindowVerdict.Manage or WindowVerdict.NotAWindow or WindowVerdict.Invisible
            or WindowVerdict.NoTitle or WindowVerdict.Child or WindowVerdict.OwnProcess)
            return;

        lock (_notedVerdicts)
        {
            if (_notedVerdicts.Count > 4000) _notedVerdicts.Clear();
            if (!_notedVerdicts.Add((hwnd, verdict))) return;
        }

        uint style = (uint)NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_STYLE);
        uint exStyle = (uint)NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        Logger.Instance.Debug($"Window left alone: [{hwnd}] {GetProcessNameForWindow(hwnd)} " +
                              $"class={NativeMethods.GetWindowClassName(hwnd)} style=0x{style:X8} ex=0x{exStyle:X8} " +
                              $"reason={verdict}");
    }

    /// <summary>
    /// Windows managed in the previous run. Windows cloaks everything on the desktops that are
    /// not in view, which looks the same as a phantom window; these are known to be real ones,
    /// so they are taken in at startup instead of when their desktop comes into view. Set
    /// before <see cref="Start"/>.
    /// </summary>
    public IReadOnlySet<IntPtr> KnownWindows { get; set; } = new HashSet<IntPtr>();

    // A known window that is cloaked on this desktop was closed to the background by its app.
    private bool IsKnownOnOtherDesktop(IntPtr hwnd) =>
        KnownWindows.Contains(hwnd) && VirtualDesktops.IsOnCurrent(hwnd) == false;

    /// <summary>Decide whether a window is managed, and if not, why not.</summary>
    public WindowVerdict Classify(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return WindowVerdict.NotAWindow;
        if (!NativeMethods.IsWindow(hwnd)) return WindowVerdict.NotAWindow;
        if (!NativeMethods.IsWindowVisible(hwnd)) return WindowVerdict.Invisible;

        // Skip windows with no title
        int titleLen = NativeMethods.GetWindowTextLength(hwnd);
        if (titleLen == 0) return WindowVerdict.NoTitle;

        // ── Style checks (Komorebi pattern) ──
        uint style = (uint)NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_STYLE);
        uint exStyle = (uint)NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);

        // Must not be a child window
        if ((style & NativeMethods.WS_CHILD) != 0) return WindowVerdict.Child;

        // Skip disabled windows (WS_DISABLED) — Komorebi filters these out
        if ((style & NativeMethods.WS_DISABLED) != 0) return WindowVerdict.Disabled;

        // Skip elevated windows (Task Manager, admin consoles): CosmicWin runs unelevated
        // and Windows will not let it move them.
        if (NativeMethods.IsWindowOutOfReach(hwnd)) return WindowVerdict.Elevated;

        // Skip tool windows (unless they also have APPWINDOW)
        if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0 &&
            (exStyle & NativeMethods.WS_EX_APPWINDOW) == 0)
            return WindowVerdict.ToolWindow;

        // Skip NOACTIVATE windows
        if ((exStyle & NativeMethods.WS_EX_NOACTIVATE) != 0) return WindowVerdict.NoActivate;

        // NOTE: We intentionally do NOT filter WS_EX_NOREDIRECTIONBITMAP here.
        // Many modern apps (Edge, Chrome, VS Code, Electron apps) use DirectComposition
        // rendering and set this flag on their main window. Filtering by this style
        // would exclude legitimate application windows. The IsSystemWindow() class-name
        // check below already covers actual XAML/Composition host windows.

        // Skip cloaked windows (UWP/XAML Islands phantom windows)
        if (NativeMethods.IsWindowCloaked(hwnd) && !IsKnownOnOtherDesktop(hwnd)) return WindowVerdict.Cloaked;

        // Skip windows with no meaningful size (tiny/offscreen utility windows).
        if (NativeMethods.GetWindowRect(hwnd, out var initRect))
        {
            if (initRect.Left <= -10000 || initRect.Top <= -10000) return WindowVerdict.OffScreen;
            if (initRect.Width < 50 || initRect.Height < 50) return WindowVerdict.TooSmall;
        }

        // Skip known system windows
        string className = NativeMethods.GetWindowClassName(hwnd);
        if (IsSystemWindow(className)) return WindowVerdict.SystemWindow;

        // Popup-/Dialog-/Unterfenster werden standardmäßig nicht getrackt/getiled.
        // Optional können bestimmte Prozesse/Klassen explizit freigegeben werden.
        bool isPopupOrDialog = IsPopupOrDialog(hwnd);
        if (isPopupOrDialog)
        {
            bool popupClassAllowed = _allowPopupClassNames.Count > 0 && _allowPopupClassNames.Contains(className);
            bool popupProcessAllowed = false;

            if (!popupClassAllowed && _allowPopupProcessNames.Count > 0)
            {
                string popupProc = GetProcessNameForWindow(hwnd);
                popupProcessAllowed = _allowPopupProcessNames.Contains(popupProc);
            }

            if (!popupClassAllowed && !popupProcessAllowed)
                return WindowVerdict.PopupOrDialog;
        }

        // Skip our own process's windows (border, topbar, etc.)
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _ownPid) return WindowVerdict.OwnProcess;

        // Skip excluded class names
        if (_excludedClassNames.Count > 0 && _excludedClassNames.Contains(className))
            return WindowVerdict.ExcludedClass;

        // Skip excluded process names
        if (_excludedProcessNames.Count > 0)
        {
            string procName = GetProcessNameForWindow(hwnd);
            if (_excludedProcessNames.Contains(procName))
                return WindowVerdict.ExcludedProcess;
        }

        // Skip Picture-in-Picture windows (browser PiP, media PiP, etc.)
        if (IsPictureInPictureWindow(hwnd, exStyle))
            return WindowVerdict.PictureInPicture;

        return WindowVerdict.Manage;
    }

    /// <summary>
    /// Returns true if the window is a popup, dialog, or owned window that should
    /// not be tiled. Criteria (matches Hyprland behaviour):
    ///   • Has an owner window (e.g. file-save dialog owned by the app)
    ///   • Class is #32770 (standard Win32 dialog)
    ///   • WS_EX_DLGMODALFRAME — modal dialog frame style
    ///   • WS_POPUP without WS_THICKFRAME — popup with no resize handle (splash/tooltip-style)
    /// </summary>
    public static bool IsPopupOrDialog(IntPtr hwnd)
    {
        // Owned window → always a subordinate popup/dialog
        if (NativeMethods.GetOwner(hwnd) != IntPtr.Zero)
            return true;

        string className = NativeMethods.GetWindowClassName(hwnd);
        if (className == "#32770") // Standard Win32 dialog
            return true;

        uint style   = (uint)NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_STYLE);
        uint exStyle = (uint)NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);

        // Modal dialog frame
        if ((exStyle & NativeMethods.WS_EX_DLGMODALFRAME) != 0)
            return true;

        // Popup without resize border (e.g. splash screens, non-resizable dialogs)
        bool isPopup   = (style & NativeMethods.WS_POPUP)      != 0;
        bool hasResize = (style & NativeMethods.WS_THICKFRAME)  != 0;
        if (isPopup && !hasResize)
            return true;

        return false;
    }

    /// <summary>
    /// Detects if a window is in fullscreen (borderless/exclusive) mode by checking
    /// whether it covers the entire monitor. Used to auto-float game windows and
    /// hide the border overlay.
    /// </summary>
    public static bool IsFullscreenWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;

        if (!NativeMethods.GetWindowRect(hwnd, out var wndRect)) return false;

        var hMon = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return false;

        var mi = new NativeMethods.MONITORINFOEX { cbSize = 104 };
        if (!NativeMethods.GetMonitorInfo(hMon, ref mi)) return false;

        var screen = mi.rcMonitor;
        // Window covers entire monitor (±2px tolerance for DPI rounding)
        return wndRect.Left <= screen.Left + 2 && wndRect.Top <= screen.Top + 2 &&
               wndRect.Right >= screen.Right - 2 && wndRect.Bottom >= screen.Bottom - 2;
    }

    /// <summary>
    /// Detects Picture-in-Picture windows by title pattern.
    /// Browsers and media players use titles like "Picture in Picture" or "Picture-in-Picture".
    /// </summary>
    private static bool IsPictureInPictureWindow(IntPtr hwnd, uint exStyle)
    {
        string title = NativeMethods.GetWindowTitle(hwnd);
        if (string.IsNullOrEmpty(title)) return false;

        // Match common PiP title patterns (Chrome, Edge, Firefox, etc.)
        if (title.Contains("Picture in Picture", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Picture-in-Picture", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Bild-im-Bild", StringComparison.OrdinalIgnoreCase))
        {
            Logger.Instance.Debug($"PiP window excluded: [{hwnd}]");
            return true;
        }

        return false;
    }

    private static bool IsSystemWindow(string className)
    {
        return className switch
        {
            // Standard shell chrome
            "Shell_TrayWnd"                            => true,
            "Shell_SecondaryTrayWnd"                   => true,
            "Progman"                                  => true,
            "WorkerW"                                  => true,
            // UWP host windows whose actual content lives in a separate CoreWindow
            "Windows.UI.Core.CoreWindow"               => true,
            "ApplicationFrameInputSinkWindow"          => true,
            // Windows 11 XAML Islands / Composition content hosts
            "Windows.UI.Composition.DesktopWindowContentBridge" => true,
            "Windows.UI.Input.InputSite.WindowClass"   => true,
            // Input Method Editor phantom windows
            "MSCTFIME UI"                              => true,
            "Default IME"                              => true,
            "IME"                                      => true,
            // Komorebi's permaignore classes
            "ForegroundStaging"                        => true,
            "SysShadow"                                => true,
            "XamlExplorerHostIslandWindow"             => true,
            "EdgeUiInputTopWndClass"                   => true,
            "MultitaskingViewFrame"                    => true,
            "Xaml_WindowedPopupClass"                  => true,
            // Windows Search / Cortana
            "Windows.UI.Core.CoreComponentInputSource" => true,            // Additional XAML / Composition host windows (WS_EX_NOREDIRECTIONBITMAP)
            "Microsoft.UI.Content.DesktopChildSiteBridge" => true,
            "DRAG_BAR_WINDOW_CLASS"                    => true,            _ => false,
        };
    }

    // ──────────────── WinEvent Callbacks ────────────────

    private void OnWinEventCreate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF)
            return;

        // Delay window management slightly. Many applications (Electron, UWP, etc.)
        // create intermediate windows that aren't ready to be tiled yet.
        // Komorebi calls this "slow application compensation".
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            try
            {
                if (!IsManageableWindow(hwnd)) return;

                lock (_lock)
                {
                    if (_windows.ContainsKey(hwnd)) return; // Already tracked
                }

                NativeMethods.GetWindowRect(hwnd, out var rect);
                var placement = new NativeMethods.WINDOWPLACEMENT { length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
                NativeMethods.GetWindowPlacement(hwnd, ref placement);

                var mw = new ManagedWindow
                {
                    Handle = hwnd,
                    Title = NativeMethods.GetWindowTitle(hwnd),
                    ClassName = NativeMethods.GetWindowClassName(hwnd),
                    ProcessName = GetProcessNameForWindow(hwnd),
                    Bounds = rect,
                    OriginalBounds = rect,
                    OriginalPlacement = placement,
                    IsFloating = IsPopupOrDialog(hwnd), // dialogs/owned windows auto-float
                };

                lock (_lock)
                    _windows[hwnd] = mw;

                Logger.Instance.Debug($"Window created: {mw}");
                WindowAdded?.Invoke(mw);
            }
            catch (Exception ex)
            {
                Logger.Instance.Error("Error handling window create event", ex);
            }
        });
    }

    private void OnWinEventDestroy(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        try
        {
            if (idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF)
                return;

            bool wasTracked;
            lock (_lock)
                wasTracked = _windows.Remove(hwnd);

            if (wasTracked)
            {
                Logger.Instance.Debug($"Window destroyed: {hwnd}");
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    try { WindowRemoved?.Invoke(hwnd); }
                    catch (Exception ex) { Logger.Instance.Error("Error in WindowRemoved handler", ex); }
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in OnWinEventDestroy callback", ex);
        }
    }

    private void OnWinEventForeground(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        try
        {
            _activeWindowHandle = hwnd;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    // Late discovery: if a window was missed during creation (e.g. because
                    // it was briefly cloaked or had incomplete styles), pick it up now
                    // when it gains foreground focus.
                    bool alreadyTracked;
                    lock (_lock)
                        alreadyTracked = _windows.ContainsKey(hwnd);

                    if (!alreadyTracked && IsManageableWindow(hwnd))
                    {
                        NativeMethods.GetWindowRect(hwnd, out var rect);
                        var placement = new NativeMethods.WINDOWPLACEMENT
                        {
                            length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>()
                        };
                        NativeMethods.GetWindowPlacement(hwnd, ref placement);

                        var mw = new ManagedWindow
                        {
                            Handle = hwnd,
                            Title = NativeMethods.GetWindowTitle(hwnd),
                            ClassName = NativeMethods.GetWindowClassName(hwnd),
                            ProcessName = GetProcessNameForWindow(hwnd),
                            Bounds = rect,
                            OriginalBounds = rect,
                            OriginalPlacement = placement,
                            IsFloating = IsPopupOrDialog(hwnd), // dialogs/owned windows auto-float
                        };

                        lock (_lock)
                            _windows[hwnd] = mw;

                        Logger.Instance.Debug($"Late-discovered window on focus: {mw}");
                        WindowAdded?.Invoke(mw);
                    }

                    FocusChanged?.Invoke(hwnd);
                }
                catch (Exception ex)
                {
                    Logger.Instance.Error("Error in OnWinEventForeground dispatcher", ex);
                }
            });
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in OnWinEventForeground callback", ex);
        }
    }

    private void OnWinEventCloak(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF)
            return;

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            try
            {
                bool tracked;
                lock (_lock)
                    tracked = _windows.ContainsKey(hwnd);

                // A window that was on another desktop when CosmicWin started is first
                // seen when its desktop comes into view.
                if (!tracked && eventType == NativeMethods.EVENT_OBJECT_UNCLOAKED && IsManageableWindow(hwnd))
                {
                    NativeMethods.GetWindowRect(hwnd, out var rect);
                    var placement = new NativeMethods.WINDOWPLACEMENT
                    {
                        length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>()
                    };
                    NativeMethods.GetWindowPlacement(hwnd, ref placement);

                    var mw = new ManagedWindow
                    {
                        Handle = hwnd,
                        Title = NativeMethods.GetWindowTitle(hwnd),
                        ClassName = NativeMethods.GetWindowClassName(hwnd),
                        ProcessName = GetProcessNameForWindow(hwnd),
                        Bounds = rect,
                        OriginalBounds = rect,
                        OriginalPlacement = placement,
                        IsFloating = IsPopupOrDialog(hwnd),
                    };

                    lock (_lock)
                        _windows[hwnd] = mw;

                    Logger.Instance.Debug($"Window came into view with its desktop: {mw}");
                    WindowAdded?.Invoke(mw);
                    tracked = true;
                }

                if (tracked) DesktopVisibilityChanged?.Invoke();
            }
            catch (Exception ex)
            {
                Logger.Instance.Error("Error in OnWinEventCloak dispatcher", ex);
            }
        });
    }

    /// <summary>
    /// A tracked window was hidden or shown by its app. New windows are left to
    /// <see cref="OnWinEventCreate"/>.
    /// </summary>
    private void OnWinEventVisibility(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (idObject != NativeMethods.OBJID_WINDOW || idChild != NativeMethods.CHILDID_SELF)
            return;

        lock (_lock)
        {
            if (!_windows.TryGetValue(hwnd, out var w)) return;
            // At once: a retile before the dispatcher gets to it may already take the tile away.
            if (eventType == NativeMethods.EVENT_OBJECT_HIDE) w.IsHidden = true;
        }

        // Afterwards, and going by what the window is then: some apps hide and show in one go.
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            try
            {
                if (GetWindow(hwnd) is not { } w || !NativeMethods.IsWindow(hwnd)) return;

                bool visible = NativeMethods.IsWindowVisible(hwnd);
                if (visible && !w.IsHidden) return; // it was not away
                w.IsHidden = !visible;
                // Minimized, then hidden: it can come back without a minimize-end event.
                if (visible) w.IsMinimized = NativeMethods.IsIconic(hwnd);

                Logger.Instance.Debug($"Window {(visible ? "shown again" : "hidden by its app")}: {w}");
                WindowVisibilityChanged?.Invoke(hwnd);
            }
            catch (Exception ex)
            {
                Logger.Instance.Error("Error in OnWinEventVisibility dispatcher", ex);
            }
        });
    }

    private void OnWinEventMoveSizeEnd(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        try
        {
            bool managed;
            lock (_lock)
            {
                managed = _windows.TryGetValue(hwnd, out var w);
                if (managed) w!.RefreshBounds();
            }
            if (!managed) return;

            if (eventType == NativeMethods.EVENT_SYSTEM_MOVESIZESTART)
            {
                // At once, so the window is measured before it moves.
                WindowMoveSizeStart?.Invoke(hwnd);
                return;
            }

            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                try { WindowMoveSizeEnd?.Invoke(hwnd); }
                catch (Exception ex) { Logger.Instance.Error("Error in WindowMoveSizeEnd handler", ex); }
            });
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in OnWinEventMoveSizeEnd callback", ex);
        }
    }

    private void OnWinEventMinimizeStart(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        try
        {
            bool tracked;
            lock (_lock)
            {
                tracked = _windows.TryGetValue(hwnd, out var w);
                if (w != null) w.IsMinimized = true;
            }

            if (!tracked) return;

            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                try { WindowMinimized?.Invoke(hwnd); }
                catch (Exception ex) { Logger.Instance.Error("Error in WindowMinimized handler", ex); }
            });
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in OnWinEventMinimizeStart callback", ex);
        }
    }

    private void OnWinEventMinimizeEnd(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        try
        {
            // Update cached flag immediately
            lock (_lock)
            {
                if (_windows.TryGetValue(hwnd, out var w))
                    w.IsMinimized = false;
            }

            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                try { WindowRestored?.Invoke(hwnd); }
                catch (Exception ex) { Logger.Instance.Error("Error in WindowRestored handler", ex); }
            });
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in OnWinEventMinimizeEnd callback", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_eventHookCreate != IntPtr.Zero) NativeMethods.UnhookWinEvent(_eventHookCreate);
        if (_eventHookDestroy != IntPtr.Zero) NativeMethods.UnhookWinEvent(_eventHookDestroy);
        if (_eventHookForeground != IntPtr.Zero) NativeMethods.UnhookWinEvent(_eventHookForeground);
        if (_eventHookMoveSizeEnd != IntPtr.Zero) NativeMethods.UnhookWinEvent(_eventHookMoveSizeEnd);
        if (_eventHookMinimizeStart != IntPtr.Zero) NativeMethods.UnhookWinEvent(_eventHookMinimizeStart);
        if (_eventHookMinimizeEnd != IntPtr.Zero) NativeMethods.UnhookWinEvent(_eventHookMinimizeEnd);
        if (_eventHookCloak != IntPtr.Zero) NativeMethods.UnhookWinEvent(_eventHookCloak);
        if (_eventHookVisibility != IntPtr.Zero) NativeMethods.UnhookWinEvent(_eventHookVisibility);

        Logger.Instance.Info("Window event hooks removed");
    }
}
