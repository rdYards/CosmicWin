using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CosmicWin.Core;
using CosmicWin.Core.Configuration;
using CosmicWin.Core.Interop;
using CosmicWin.Layout;

namespace CosmicWin.App;

/// <summary>
/// Application entry point and composition root. Runs as a tray-only WPF application
/// (no main window) and wires the subsystems together: config, hooks, window tracking,
/// workspaces and tiling.
/// </summary>
public partial class App : Application
{
    private ConfigManager _configManager = null!;
    private KeyboardHook _keyboardHook = null!;
    private MouseHook _mouseHook = null!;
    private MonitorManager _monitorManager = null!;
    private WindowTracker _windowTracker = null!;
    private WorkspaceManager _workspaceManager = null!;
    private TilingEngine _tilingEngine = null!;
    private WindowDispatcher _dispatcher = null!;
    private AnimationEngine _animationEngine = null!;
    private BorderRenderer _borderRenderer = null!;
    private DropPreviewOverlay _dropPreview = null!;
    private ResizeArrowsOverlay _resizeArrows = null!;
    private StackTabRenderer _stackTabs = null!;
    private DragTileController _dragTile = null!;
    private DispatcherTimer? _dragTimer;
    private DispatcherTimer? _tabTitleTimer;
    private IntPtr _nativeDragHwnd;
    private NativeMethods.RECT _nativeDragStart;
    private DragGesture _nativeDragGesture;
    private NativeMethods.POINT? _nativeDragPointer;
    private int _nativeDragPreviews;
    private long _lastNativePreviewTick;
    private bool _dragSnappingOff;
    private bool _tabRefreshQueued;
    private WindowRuleEngine _windowRuleEngine = null!;
    private IpcServer _ipcServer = null!;
    private IpcCommandHandler _ipcHandler = null!;
    private HwndSource? _messageHookSource;
    private Mutex? _instanceMutex;
    /// <summary>Windows' ForegroundLockTimeout before CosmicWin set it to 0; put back on exit.</summary>
    private uint? _savedForegroundLockTimeout;
    /// <summary>What the administrator has switched off (Software\Policies\CosmicWin).</summary>
    private static Policy AdminPolicy => Policy.Current;

    // Set as soon as shutdown begins: guards queued BeginInvoke handlers.
    private volatile bool _shuttingDown;

    // "Pause tiling": hooks are off and windows are left where the user puts them.
    private bool _paused;

    // Unhandled-exception circuit breaker (see OnDispatcherException).
    private const int MaxErrorsInWindow = 3;
    private static readonly TimeSpan ErrorWindow = TimeSpan.FromSeconds(10);
    private readonly Queue<DateTime> _recentErrors = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += OnFatalException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Instance.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        try
        {
            Logger.Initialize();
            Logger.Instance.Info("═══════════════════════════════════════");
            Logger.Instance.Info($"CosmicWin {AppVersion} starting (process {Environment.ProcessId})...");

            // CLI client mode: "dispatch ...", "get ...", "reload", "version" are sent to
            // the running instance over the named pipe.
            var cmdArgs = Environment.GetCommandLineArgs();
            if (cmdArgs.Length > 1 && IpcCommandHandler.IsCliVerb(cmdArgs[1]))
            {
                IpcCommandHandler.RunCliClient(cmdArgs.Skip(1));
                Shutdown(0);
                return;
            }

            // "--export-diagnostics": write the bug-report zip and leave. Works whether or
            // not CosmicWin is running, for when it will not start at all.
            if (cmdArgs.Skip(1).Any(a => a.Equals("--export-diagnostics", StringComparison.OrdinalIgnoreCase)))
            {
                ExportDiagnosticsStandalone(showResult: true);
                Shutdown(0);
                return;
            }

            // One instance per session: two sets of hooks would fight over every window.
            // (A dev instance started with COSMICWIN_INSTANCE has its own name.)
            _instanceMutex = new Mutex(initiallyOwned: true, $@"Local\CosmicWin-{IpcServer.PipeName}", out bool firstInstance);
            if (!firstInstance)
            {
                _instanceMutex.Dispose();
                _instanceMutex = null;
                Logger.Instance.Info("Another instance is already running, exiting.");
                MessageBox.Show(
                    "CosmicWin is already running.\n\n" +
                    "Look for its icon in the notification area next to the clock " +
                    "(it may be behind the ^ arrow).",
                    "CosmicWin", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(0);
                return;
            }

            _sessionMarkerPath = MarkerPath;
            _previousUncleanSession = SessionMarker.Begin(_sessionMarkerPath, DateTime.Now);
            if (_previousUncleanSession != null)
                Logger.Instance.Warn($"The previous session ({_previousUncleanSession}) did not exit cleanly: " +
                                     "it crashed, was killed, or Windows shut down before it could finish.");

            // Hooks and tiling would act on the wrong desktop inside a remote session.
            if (SessionHelper.IsRemoteSession())
            {
                Logger.Instance.Info("Remote Desktop session detected, not starting.");
                MessageBox.Show(
                    "CosmicWin does not run inside Remote Desktop (RDP) sessions.\n" +
                    "Please start it directly on the local machine.",
                    "CosmicWin", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(0);
                return;
            }

            // Windows blocks SetForegroundWindow from background processes after a timeout.
            // Setting it to 0 while CosmicWin runs makes keyboard focus switching reliable;
            // the previous value is put back on exit.
            try { _savedForegroundLockTimeout = NativeMethods.DisableForegroundLockTimeout(); }
            catch (Exception ex) { Logger.Instance.Warn($"Could not disable ForegroundLockTimeout: {ex.Message}"); }

            // Configuration (optional: --config <path>)
            string? configPath = null;
            for (int i = 1; i < cmdArgs.Length - 1; i++)
            {
                if (cmdArgs[i].Equals("--config", StringComparison.OrdinalIgnoreCase))
                {
                    configPath = cmdArgs[i + 1];
                    break;
                }
            }
            if (configPath != null && AdminPolicy.DisableConfigOverride)
            {
                Logger.Instance.Info("Policy DisableConfigOverride: --config ignored");
                configPath = null;
            }
            _configManager = new ConfigManager(configPath);
            var config = _configManager.Load();
            Logger.Instance.Info($"Config loaded from: {_configManager.ConfigPath}");

            _animationEngine = new AnimationEngine();
            _animationEngine.UpdateFromConfig(config.Animations);
            RegisterBeziers(config);

            _windowRuleEngine = new WindowRuleEngine();
            LoadWindowRules(config);

            _monitorManager = new MonitorManager();
            _monitorManager.Enumerate();

            _windowTracker = new WindowTracker();
            _windowTracker.SetExclusions(
                config.Exclude.ProcessNames,
                config.Exclude.ClassNames,
                config.Exclude.AllowPopupProcessNames,
                config.Exclude.AllowPopupClassNames);

            _workspaceManager = new WorkspaceManager(_monitorManager, _windowTracker);
            _workspaceManager.AutoTiling = config.Layout.AutoTiling;
            _workspaceManager.Initialize();

            _tilingEngine = new TilingEngine(_monitorManager, _animationEngine);
            _tilingEngine.UpdateLayout(config.Layout.GapsInner, config.Layout.GapsOuter, config.Layout.StackTabHeight);
            _tilingEngine.LayoutChanged += _ => QueueStackTabRefresh();
            _tilingEngine.LayoutChanged += _ => _resizeArrows?.Refresh();
            // A window sent to another monitor keeps the focus, so no focus change tells
            _tilingEngine.LayoutChanged += _ => _dispatcher?.UpdateFullscreenLayers(NativeMethods.GetForegroundWindow());

            // Overlays: drop preview for drag-to-tile, tab strips above stacks
            _dropPreview = new DropPreviewOverlay();
            _dropPreview.Start();
            _dragTile = new DragTileController(_workspaceManager, _tilingEngine, _monitorManager, _dropPreview);
            _stackTabs = new StackTabRenderer(NativeMethods.GetWindowTitle, BringTabToFront,
                close: hwnd => NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero),
                _dragTile);

            _dispatcher = new WindowDispatcher(_windowTracker, _workspaceManager, _tilingEngine, _monitorManager);
            _dispatcher.SetTerminalCommand(config.General.TerminalCommand);
            _dispatcher.SetWorkspaceMode(config.General.WorkspaceMode);
            _dispatcher.SwapMarkChanged += OnSwapMarkChanged;
            _dispatcher.UserNotice += message => Notify(message);
            _dispatcher.RequestDesktopSync = QueueDesktopSync;
            _dispatcher.TilingToggled += ws => Notify(ws.TilingEnabled
                ? "Tiling on for this workspace"
                : "Tiling off for this workspace: windows float");

            _resizeArrows = new ResizeArrowsOverlay(_dispatcher.ResizeTarget);

            // Keyboard hook (must be installed on the UI thread)
            _keyboardHook = new KeyboardHook();
            KeybindRegistrar.Register(_keyboardHook, _dispatcher, _resizeArrows, config, Panic, AdminPolicy);
            _keyboardHook.Install();

            // Start tracking and adopt the windows that already exist
            string layoutsPath = SavedLayouts.PathFor(Logger.GetDefaultLogPath(), IpcServer.PipeName);
            var savedLayouts = SavedLayouts.Read(layoutsPath);
            if (savedLayouts != null) _windowTracker.KnownWindows = savedLayouts.WindowsStillOpen();
            _windowTracker.Start(_monitorManager);
            _workspaceManager.AssignExistingWindows();
            if (savedLayouts != null) _workspaceManager.RestoreLayouts(savedLayouts);
            _layoutsPath = layoutsPath; // from here on the file may be replaced

            _workspaceManager.RetileRequested += Retile;
            _workspaceManager.DesktopChanged += OnDesktopChanged;

            _windowTracker.WindowAdded += OnWindowAdded;
            _windowTracker.WindowRemoved += OnWindowRemoved;
            _windowTracker.FocusChanged += OnFocusChanged;
            _windowTracker.DesktopVisibilityChanged += QueueDesktopSync;
            _windowTracker.WindowRestored += hwnd => RetileWorkspaceOf(hwnd);
            _windowTracker.WindowMinimized += hwnd => RetileWorkspaceOf(hwnd);
            _windowTracker.WindowVisibilityChanged += OnWindowVisibilityChanged;
            _windowTracker.WindowMoveSizeStart += OnWindowDragStart;
            _windowTracker.WindowMoveSizeEnd += OnWindowDragEnd;

            // Window captions change (browser tabs, documents): keep stack tabs current.
            _tabTitleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _tabTitleTimer.Tick += (_, _) => RefreshStackTabs();
            _tabTitleTimer.Tick += (_, _) => SaveLayouts(); // in case of a crash
            _tabTitleTimer.Start();

            RetileAll();

            _borderRenderer = new BorderRenderer();
            ApplyTheme(config);
            _borderRenderer.Start();
            _borderRenderer.TrackedWindowMoved += OnTrackedWindowMoved;

            // Mouse hook (Super + left drag = drag-to-tile, Super + right drag = resize)
            _mouseHook = new MouseHook(_windowTracker, _workspaceManager, _tilingEngine, _monitorManager, _dragTile);
            _mouseHook.Install();
            SuspendDragSnapping(true);

            _ipcHandler = new IpcCommandHandler(_dispatcher, _windowTracker, ReloadConfig);
            if (AdminPolicy.DisableIpc)
            {
                Logger.Instance.Info("Policy DisableIpc: command pipe not opened");
            }
            else
            {
                _ipcServer = new IpcServer(HandleIpcCommandAsync);
                _ipcServer.Start();
            }

            CreateTrayIcon();

            // A dev instance must not point the logon entry at a debug build.
            if (AdminPolicy.DisableAutostart)
            {
                if (AutostartManager.IsEnabled())
                {
                    Logger.Instance.Info("Policy DisableAutostart: removing the logon entry");
                    AutostartManager.Disable();
                }
            }
            else if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("COSMICWIN_INSTANCE")))
                AutostartManager.SyncAtStartup(config.General.Autostart);

            if (_configManager.LoadError != null)
                NotifyConfigProblem(_configManager.LoadError);
            else if (_configManager.CreatedDefault)
                Notify("CosmicWin is running. Win+arrows moves focus, Win+Shift+arrows moves windows. " +
                       $"Right-click this icon for the settings file. {KeybindRegistrar.PanicShortcut} quits and puts every window back.");

            _monitorManager.MonitorChanged += OnMonitorsChanged;
            SetupDisplayChangeHook();

            _configManager.ConfigChanged += OnConfigChanged;
            _configManager.ConfigError += error => Dispatcher.BeginInvoke(() => NotifyConfigProblem(error));
            _configManager.StartWatching();

            LogSessionHeader("startup");
            Logger.Instance.Info("CosmicWin started successfully");
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Fatal error during startup", ex);
            LogSessionHeader("startup failed");
            var answer = MessageBox.Show(
                $"CosmicWin failed to start:\n{ex.GetType().Name}: {ex.Message}\n\n" +
                $"Details are in the log:\n{Logger.GetDefaultLogPath()}\n\n" +
                "Save a diagnostics file to your Desktop now, to attach to a bug report?",
                "CosmicWin", MessageBoxButton.YesNo, MessageBoxImage.Error);
            if (answer == MessageBoxResult.Yes) ExportDiagnosticsStandalone(showResult: false);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shuttingDown = true;
        Logger.Instance.Info("CosmicWin shutting down...");

        try
        {
            SaveLayouts(); // before the windows go back to where they were
            _ipcServer?.Dispose();
            _messageHookSource?.Dispose();
            _instanceMutex?.Dispose();

            // Release hooks first so no shortcut fires during teardown
            _mouseHook?.Dispose();
            _keyboardHook?.Dispose();
            _borderRenderer?.Dispose();
            _dragTimer?.Stop();
            _tabTitleTimer?.Stop();
            _stackTabs?.Dispose();
            _dropPreview?.Dispose();
            _resizeArrows?.Dispose();

            // Put every managed window back where it was before CosmicWin started
            _windowTracker?.RestoreAllWindows();
            RestoreForegroundLockTimeout();
            SuspendDragSnapping(false);

            _windowTracker?.Dispose();
            _animationEngine?.Dispose();
            _configManager?.Dispose();
            _trayIcon?.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error during shutdown", ex);
        }

        // Only a session that got as far as writing its marker removes it: a second launch
        // or a CLI call must not hide the crash of the instance that is (or was) running.
        if (_sessionMarkerPath != null) SessionMarker.End(_sessionMarkerPath);

        Logger.Instance.Info($"CosmicWin stopped (exit code {e.ApplicationExitCode})");
        Logger.Instance.Dispose();

        base.OnExit(e);

        // Make sure no background thread keeps the process alive.
        Environment.Exit(e.ApplicationExitCode);
    }

    // ──────────────── Failure handling ────────────────

    /// <summary>
    /// An exception escaped a UI-thread handler. One-off errors are logged and survived,
    /// because losing the window manager mid-work is worse than one failed action. A burst
    /// of them means state is corrupt: exit cleanly, which restores every window.
    /// </summary>
    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        Logger.Instance.Error("Unhandled exception on the UI thread", args.Exception);
        args.Handled = true;
        if (_shuttingDown) return;

        var now = DateTime.UtcNow;
        _recentErrors.Enqueue(now);
        while (_recentErrors.Count > 0 && now - _recentErrors.Peek() > ErrorWindow)
            _recentErrors.Dequeue();

        if (_recentErrors.Count >= MaxErrorsInWindow)
        {
            Logger.Instance.Error($"{_recentErrors.Count} unhandled exceptions within {ErrorWindow.TotalSeconds:0}s, shutting down and restoring windows");
            Shutdown(1);
        }
        else
        {
            Notify("Something went wrong (see log). Tiling continues.", H.NotifyIcon.Core.NotificationIcon.Warning);
        }
    }

    /// <summary>The process is about to die: at least give the user their windows back.</summary>
    private void OnFatalException(object sender, UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is Exception ex)
            Logger.Instance.Error($"Fatal unhandled exception (terminating={args.IsTerminating})", ex);
        if (!args.IsTerminating || _shuttingDown) return;
        try { _windowTracker?.RestoreAllWindows(); } catch { /* nothing left to do */ }
        try { RestoreForegroundLockTimeout(); } catch { /* nothing left to do */ }
        try { SuspendDragSnapping(false); } catch { /* nothing left to do */ }
    }

    /// <summary>Undo the one system setting CosmicWin changes while it runs.</summary>
    /// <summary>
    /// Windows' own snapping to the edges of the screen shows its preview over CosmicWin's and
    /// then resizes the window just dropped. Off while CosmicWin tiles, back on afterwards.
    /// </summary>
    private void SuspendDragSnapping(bool suspend)
    {
        if (suspend == _dragSnappingOff) return;
        // What the user chose is in the registry. The live value may still be off from a
        // CosmicWin that was killed.
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", writable: false);
        if (suspend && key?.GetValue("DockMoving") is "0") return;

        _dragSnappingOff = suspend;
        if (!NativeMethods.SetDragSnapping(!suspend))
            Logger.Instance.Warn($"Could not switch Windows' snapping while dragging {(suspend ? "off" : "back on")}");
        else
            Logger.Instance.Debug($"Windows' snapping while dragging is {(suspend ? "off while tiling" : "back on")}");
    }

    private void RestoreForegroundLockTimeout()
    {
        if (_savedForegroundLockTimeout is not uint saved) return;
        _savedForegroundLockTimeout = null;
        if (!NativeMethods.RestoreForegroundLockTimeout(saved))
            Logger.Instance.Warn($"Could not restore ForegroundLockTimeout to {saved} ms; it stays 0 until you sign out.");
    }

    private void Panic()
    {
        Logger.Instance.Warn($"Panic shortcut {KeybindRegistrar.PanicShortcut} pressed, shutting down");
        Shutdown();
    }

    // ──────────────── Pause ────────────────

    private string? _layoutsPath;
    private string _savedLayouts = "";

    /// <summary>Write the layouts to disk if they changed, for the next start.</summary>
    private void SaveLayouts()
    {
        if (_layoutsPath == null) return;
        string json = _workspaceManager.CaptureLayouts().ToJson();
        if (json == _savedLayouts) return;
        _savedLayouts = json;
        SavedLayouts.Write(_layoutsPath, json);
    }

    private void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        _keyboardHook.Enabled = !paused;

        if (paused)
        {
            _mouseHook.Uninstall();
            _borderRenderer.Hide();
            StopFollowingDrag();
            SuspendDragSnapping(false);
            _dropPreview.Hide();
            _stackTabs.HideAll();
        }
        else
        {
            _mouseHook.Install();
            SuspendDragSnapping(true);
            RetileAll();
            _borderRenderer.TrackWindow(NativeMethods.GetForegroundWindow());
        }

        if (_pauseItem != null) _pauseItem.IsChecked = paused;
        Logger.Instance.Info(paused ? "Tiling paused" : "Tiling resumed");
    }

    // ──────────────── Tiling ────────────────

    private void Retile(Workspace ws) => Retile(ws, animate: true);

    private void Retile(Workspace ws, bool animate)
    {
        if (_paused || _shuttingDown) return;
        // Sync (not rebuild) so split ratios and structure survive window adds/removes.
        _tilingEngine.SyncTree(ws);
        _tilingEngine.TileWorkspace(ws, animate);
    }

    private void RetileAll()
    {
        foreach (var mon in _monitorManager.Monitors)
        {
            var ws = _workspaceManager.GetActiveWorkspace(mon.Index);
            if (ws != null) Retile(ws, animate: false);
        }
    }

    private void RetileWorkspaceOf(IntPtr hwnd)
    {
        var ws = _workspaceManager.FindWorkspaceForWindow(hwnd);
        if (ws != null) Retile(ws, animate: false);
    }

    // ──────────────── Stacks and drag-to-tile ────────────────

    private void BringTabToFront(IntPtr hwnd)
    {
        // The strip first: the window may take a moment to come to the front.
        if (_workspaceManager.FindWorkspaceForWindow(hwnd) is { } ws) _tilingEngine.NoteFocus(ws, hwnd);
        NativeMethods.ForceForegroundWindow(hwnd);
    }

    /// <summary>
    /// Layout changes can arrive in bursts and from inside hook callbacks: redraw the tab
    /// strips once, afterwards, on the dispatcher.
    /// </summary>
    private void QueueStackTabRefresh()
    {
        if (_tabRefreshQueued || _shuttingDown) return;
        _tabRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _tabRefreshQueued = false;
            RefreshStackTabs();
        });
    }

    private void RefreshStackTabs()
    {
        if (_shuttingDown || _stackTabs == null) return;
        if (_paused)
        {
            _stackTabs.HideAll();
            return;
        }

        var visible = new List<Workspace>();
        foreach (var mon in _monitorManager.Monitors)
        {
            var ws = _workspaceManager.GetActiveWorkspace(mon.Index);
            if (ws != null) visible.Add(ws);
        }
        _stackTabs.Refresh(visible);
    }

    /// <summary>Show the swap mark (Super+X) as a tint over the marked window.</summary>
    private void OnSwapMarkChanged(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
            _dropPreview.Show(NativeMethods.GetExtendedFrameBounds(hwnd), PreviewKind.Swap);
        else
            _dropPreview.Hide();
    }

    /// <summary>The user grabbed a window by its title bar or border.</summary>
    private void OnWindowDragStart(IntPtr hwnd)
    {
        if (_paused || _shuttingDown) return;
        var ws = _workspaceManager.FindWorkspaceForWindow(hwnd);
        if (ws == null || !ws.Layout.Contains(hwnd)) return;

        _nativeDragHwnd = hwnd;
        _nativeDragGesture = default;
        NativeMethods.GetWindowRect(hwnd, out _nativeDragStart);

        _nativeDragPointer = NativeMethods.GetCursorPos(out var grabbedAt) && !IsOnBorder(hwnd, grabbedAt) ? grabbedAt : null;
        _nativeDragPreviews = 0;
        Logger.Instance.Debug($"Window {hwnd} grabbed");
        _mouseHook.PointerFollower = PreviewNativeDrag;
        _dragTimer ??= CreateDragTimer();
        _dragTimer.Start();
    }

    private DispatcherTimer CreateDragTimer()
    {
        // Not the default priority: that one waits while window events are coming in.
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(40) };
        timer.Tick += (_, _) =>
        {
            if (_nativeDragHwnd == IntPtr.Zero) { timer.Stop(); return; }
            var gesture = ReadDragGesture();
            if (gesture.Kind == DragKind.Resize)
                FollowBorderDrag(_nativeDragHwnd, gesture, finished: false);
            else
                PreviewNativeDrag(); // for touch and pen, which the mouse hook does not see
        };
        return timer;
    }

    /// <summary>Show where the window being dragged by its title bar would land.</summary>
    private void PreviewNativeDrag()
    {
        if (_nativeDragHwnd == IntPtr.Zero || !NativeMethods.GetCursorPos(out var pt)) return;
        var kind = ReadDragGesture().Kind;
        if (kind == DragKind.Resize || (kind == DragKind.None && !PointerDragsWindow(pt))) return;
        _lastNativePreviewTick = Environment.TickCount64;
        _dragTile.Preview(_nativeDragHwnd, pt.X, pt.Y);
        _nativeDragPreviews++;
    }

    /// <summary>
    /// The window has not moved, but is it being dragged? With "Show window contents while
    /// dragging" switched off in Windows it stays put until the user lets go, so the pointer
    /// has to tell. Only for the preview: what happens on release goes by the window itself.
    /// </summary>
    private bool PointerDragsWindow(NativeMethods.POINT now)
    {
        const int clickTolerance = 4;
        return _nativeDragPointer is { } start
            && (Math.Abs(now.X - start.X) > clickTolerance || Math.Abs(now.Y - start.Y) > clickTolerance)
            && !NativeMethods.IsResizeCursor();
    }

    /// <summary>Windows are grabbed for resizing just outside their visible edge.</summary>
    private static bool IsOnBorder(IntPtr hwnd, NativeMethods.POINT pt)
    {
        var r = NativeMethods.GetExtendedFrameBounds(hwnd);
        return r.Width > 0 && (pt.X <= r.Left || pt.X >= r.Right - 1 || pt.Y < r.Top || pt.Y >= r.Bottom - 1);
    }

    /// <summary>
    /// Keep the preview up with the moving window, at most once per screen refresh.
    /// </summary>
    private void OnTrackedWindowMoved(IntPtr hwnd)
    {
        if (hwnd == _nativeDragHwnd && Environment.TickCount64 - _lastNativePreviewTick >= 16)
            PreviewNativeDrag();
    }

    private void StopFollowingDrag()
    {
        _dragTimer?.Stop();
        if (_mouseHook != null) _mouseHook.PointerFollower = null;
        _nativeDragHwnd = IntPtr.Zero;
    }

    /// <summary>
    /// Is the grabbed window being moved or resized? The first clear answer stands for the
    /// rest of the drag, whatever Windows does to the window later (Snap, other scaling);
    /// a resize only collects more edges.
    /// </summary>
    private DragGesture ReadDragGesture()
    {
        if (_nativeDragGesture.Kind == DragKind.Move
            || !NativeMethods.GetWindowRect(_nativeDragHwnd, out var now)) return _nativeDragGesture;

        var seen = DragGesture.Classify(_nativeDragStart, now);
        var before = _nativeDragGesture;
        if (before.Kind == DragKind.None)
            _nativeDragGesture = seen;
        else if (seen.Kind == DragKind.Resize)
            _nativeDragGesture = new DragGesture(DragKind.Resize,
                before.Left || seen.Left, before.Top || seen.Top, before.Right || seen.Right, before.Bottom || seen.Bottom);
        return _nativeDragGesture;
    }

    /// <summary>A tile is resized by its border: its neighbours give or take the space.</summary>
    private void FollowBorderDrag(IntPtr hwnd, DragGesture gesture, bool finished)
    {
        var ws = _workspaceManager.FindWorkspaceForWindow(hwnd);
        if (ws == null) return;
        bool changed = _tilingEngine.FitToWindow(ws, hwnd, gesture);
        // Once let go, the window itself is placed too: it snaps back from a screen edge or
        // from beyond the smallest size of its neighbour.
        if (finished) _tilingEngine.TileWorkspace(ws, animate: false);
        else if (changed) _tilingEngine.TileWorkspace(ws, animate: false, except: hwnd);
    }

    /// <summary>The user let go: keep the new size, or tile the window where it was dropped.</summary>
    private void OnWindowDragEnd(IntPtr hwnd)
    {
        bool tracked = _nativeDragHwnd == hwnd && hwnd != IntPtr.Zero;
        var gesture = tracked ? ReadDragGesture() : default;
        StopFollowingDrag();
        _dispatcher.UpdateFullscreenLayers(NativeMethods.GetForegroundWindow()); // maybe on another monitor now
        if (tracked) Logger.Instance.Debug($"Window {hwnd} let go: {gesture.Kind}, preview updated {_nativeDragPreviews} times");
        if (!tracked || _paused || _shuttingDown)
        {
            _dropPreview.Hide();
            return;
        }

        if (gesture.Kind == DragKind.Resize)
            FollowBorderDrag(hwnd, gesture, finished: true);
        else if (gesture.Kind == DragKind.Move && NativeMethods.GetCursorPos(out var pt))
            _dragTile.Commit(hwnd, pt.X, pt.Y);
        else
            RetileWorkspaceOf(hwnd);
    }

    // ──────────────── Event handlers ────────────────

    private DispatcherTimer? _desktopSyncTimer;

    /// <summary>
    /// Something suggests Windows changed virtual desktops (windows were shown or hidden
    /// by Windows, focus moved, or CosmicWin pressed a desktop shortcut for the user).
    /// A switch arrives as a burst of such signs and takes a moment to finish: look once,
    /// shortly after the last one.
    /// </summary>
    private void QueueDesktopSync()
    {
        if (_shuttingDown) return;
        if (_desktopSyncTimer == null)
        {
            _desktopSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _desktopSyncTimer.Tick += (_, _) =>
            {
                _desktopSyncTimer!.Stop();
                if (_shuttingDown) return;
                Guarded("follow virtual desktops", () => _workspaceManager.SyncDesktops());
            };
        }
        _desktopSyncTimer.Stop();
        _desktopSyncTimer.Start();
    }

    private void OnDesktopChanged()
    {
        if (_shuttingDown) return;
        // The layouts of the desktop now in view were retiled already; the border and
        // the tab strips belong to the desktop that just left.
        QueueStackTabRefresh();
        var focused = NativeMethods.GetForegroundWindow();
        if (focused != IntPtr.Zero) OnFocusChanged(focused);
    }

    private void OnWindowAdded(ManagedWindow window)
    {
        // Fullscreen windows (video players, games) are never tiled
        if (WindowTracker.IsFullscreenWindow(window.Handle))
        {
            window.IsFloating = true;
            Logger.Instance.Debug($"Auto-floated fullscreen window on create: {window}");
        }

        _workspaceManager.AddWindowToActiveWorkspace(window);

        if (_windowRuleEngine.HasRules)
        {
            var result = _windowRuleEngine.Evaluate(window);
            if (result.HasAnyEffect)
                ApplyWindowRuleResult(window, result);
        }

        Logger.Instance.Debug($"New window managed: {window}");
    }

    private void OnWindowRemoved(IntPtr hwnd)
    {
        _dispatcher.ForgetSwapMark(hwnd);
        _workspaceManager.RemoveWindow(hwnd);
        Logger.Instance.Debug($"Window removed: {hwnd}");
    }

    /// <summary>
    /// An app hid its window (closed to the tray) or showed it again: its tile closes up, or it
    /// goes back to its old place.
    /// </summary>
    private void OnWindowVisibilityChanged(IntPtr hwnd)
    {
        // Not for a closed scratchpad: tiling it would bring its windows into view.
        if (_workspaceManager.FindWorkspaceForWindow(hwnd) is { } ws && _workspaceManager.IsActive(ws))
            Retile(ws, animate: false);
        // Windows shows it on the desktop in view, which may not be the one it was hidden on.
        QueueDesktopSync();
    }

    private void OnFocusChanged(IntPtr hwnd)
    {
        // Focus landing on a window of another desktop is how a switch without any
        // window in view (or by clicking a taskbar button) first shows.
        var owner = _workspaceManager.FindWorkspaceForWindow(hwnd);
        if (owner is { IsSpecial: false } && !_workspaceManager.IsActive(owner)) QueueDesktopSync();

        _workspaceManager.UpdateFocus(hwnd);
        // The keyboard hook sees nothing while an elevated window has the keyboard.
        if (hwnd != IntPtr.Zero && NativeMethods.IsWindowOutOfReach(hwnd)) _keyboardHook.ResetHeldKeys();
        _dispatcher.UpdateFullscreenLayers(hwnd); // also while paused, or it would be stuck on top
        if (_paused) return;

        // Focusing a background tab of a stack (Alt+Tab, taskbar) makes it the front tab.
        var focusedWs = _workspaceManager.FindWorkspaceForWindow(hwnd);
        if (focusedWs != null) _tilingEngine.NoteFocus(focusedWs, hwnd);

        if (WindowTracker.IsFullscreenWindow(hwnd))
        {
            _borderRenderer?.Hide();

            var mw = _windowTracker.GetWindow(hwnd);
            if (mw != null && !mw.IsFloating && !mw.IsFullscreen)
            {
                mw.IsFloating = true;
                Logger.Instance.Debug($"Auto-floated fullscreen window: {mw}");
            }
        }
        else
        {
            _borderRenderer?.TrackWindow(hwnd);
        }
        _resizeArrows.Refresh();
        QueueStackTabRefresh(); // the focused stack stands out

        UpdateInactiveOpacity(hwnd, _configManager.Current.Theme.InactiveOpacity);
    }

    // ──────────────── Configuration ────────────────

    private void ReloadConfig() => OnConfigChanged(_configManager.Load());

    private void ApplyTheme(CosmicWinConfig config)
    {
        _windowsColors = new OverlayTheme(OverlayTheme.WindowsAccent(), OverlayTheme.AppsUseDarkTheme());
        string active = config.Theme.BorderActive.Equals(ThemeConfig.Auto, StringComparison.OrdinalIgnoreCase)
            ? _windowsColors.Accent.ToString()
            : config.Theme.BorderActive;
        _borderRenderer?.UpdateTheme(
            active,
            config.Theme.BorderActiveGradient,
            config.Theme.BorderAngle,
            config.Theme.BorderAngleSpeed,
            config.Theme.BorderInactive,
            config.Layout.BorderSize,
            config.Layout.Rounding);
        // The same colour as the outline they belong to, which prefers its gradient.
        var gradient = config.Theme.BorderActiveGradient;
        string accent = gradient.Count >= 2 ? gradient[0] : active;
        _stackTabs?.SetColor(accent);
        _dropPreview?.SetColor(accent);
        _resizeArrows?.SetColor(accent);
    }

    /// <summary>The Windows colours last applied.</summary>
    private OverlayTheme _windowsColors;

    /// <summary>
    /// The accent colour or light/dark was changed in Windows' settings. Windows announces one
    /// change several times over, so most calls find nothing new.
    /// </summary>
    private void OnWindowsColorsChanged()
    {
        if (_shuttingDown) return;
        if (_windowsColors == new OverlayTheme(OverlayTheme.WindowsAccent(), OverlayTheme.AppsUseDarkTheme())) return;
        ApplyTheme(_configManager.Current);
        QueueStackTabRefresh();
        Logger.Instance.Debug($"Windows colours changed: {_windowsColors.Accent}, {(_windowsColors.Dark ? "dark" : "light")}");
    }

    private void OnConfigChanged(CosmicWinConfig config)
    {
        // Raised from the file watcher thread as well as from the UI thread.
        Dispatcher.Invoke(() =>
        {
            try
            {
                KeybindRegistrar.Register(_keyboardHook, _dispatcher, _resizeArrows, config, Panic, AdminPolicy);
                _animationEngine.UpdateFromConfig(config.Animations);
                RegisterBeziers(config);
                LoadWindowRules(config);
                _tilingEngine.UpdateLayout(config.Layout.GapsInner, config.Layout.GapsOuter, config.Layout.StackTabHeight);
                ApplyTheme(config);
                if (config.Layout.AutoTiling != _workspaceManager.AutoTiling)
                    _workspaceManager.AutoTiling = config.Layout.AutoTiling;
                _dispatcher.SetTerminalCommand(config.General.TerminalCommand);
                _dispatcher.SetWorkspaceMode(config.General.WorkspaceMode);
                _windowTracker.SetExclusions(
                    config.Exclude.ProcessNames,
                    config.Exclude.ClassNames,
                    config.Exclude.AllowPopupProcessNames,
                    config.Exclude.AllowPopupClassNames);
                if (config.General.Autostart) AutostartManager.Enable();

                RetileAll();
                if (!_quietReload) Notify("Config reloaded");
                _quietReload = false;
                Logger.Instance.Info("Config reload applied to all subsystems. Settings that differ from the defaults:\n" +
                                     SystemReport.NonDefaultSettings(config));
            }
            catch (Exception ex)
            {
                Logger.Instance.Error("Error applying config reload", ex);
                Notify("Config reload failed (see log)", H.NotifyIcon.Core.NotificationIcon.Error);
            }
        });
    }

    // ──────────────── Displays ────────────────

    /// <summary>
    /// Listen for display changes and for work-area changes (taskbar moved, resized or
    /// set to auto-hide) so tiles always fill the space Windows actually leaves free, and for
    /// a new accent colour or light/dark theme.
    /// </summary>
    private void SetupDisplayChangeHook()
    {
        const int SPI_SETWORKAREA = 0x002F;
        try
        {
            var parameters = new HwndSourceParameters("CosmicWinDisplayListener")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
            };
            // A hidden top-level window: WM_DISPLAYCHANGE and WM_SETTINGCHANGE are
            // broadcasts, which message-only windows do not receive.
            _messageHookSource = new HwndSource(parameters);
            _messageHookSource.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (msg == NativeMethods.WM_DISPLAYCHANGE ||
                    (msg == NativeMethods.WM_SETTINGCHANGE && wParam.ToInt64() == SPI_SETWORKAREA))
                {
                    _monitorManager.OnDisplayChange();
                }
                else if (msg == NativeMethods.WM_DWMCOLORIZATIONCOLORCHANGED ||
                         (msg == NativeMethods.WM_SETTINGCHANGE && lParam != IntPtr.Zero &&
                          System.Runtime.InteropServices.Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet"))
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, OnWindowsColorsChanged);
                }
                return IntPtr.Zero;
            });
        }
        catch (Exception ex)
        {
            Logger.Instance.Warn($"Could not create display change listener: {ex.Message}");
        }
    }

    private void OnMonitorsChanged()
    {
        if (_shuttingDown) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            // A monitor was plugged in or removed (or only the work area changed):
            // give new monitors workspaces and rescue windows from removed ones.
            _workspaceManager.ReconcileMonitors();
            RetileAll();
            LogSessionHeader("monitors changed");
        });
    }

    private void NotifyConfigProblem(string error)
    {
        _quietReload = false;
        Notify("The config file has an error, so the previous settings stay in use. " + error,
            H.NotifyIcon.Core.NotificationIcon.Warning);
    }

    // ──────────────── IPC ────────────────

    /// <summary>Marshal a pipe command onto the UI thread and return its reply.</summary>
    private Task<string> HandleIpcCommandAsync(string command)
    {
        var tcs = new TaskCompletionSource<string>();
        Dispatcher.BeginInvoke(() =>
        {
            try { tcs.SetResult(_ipcHandler.Execute(command)); }
            catch (Exception ex) { tcs.SetResult($"error: {ex.Message}"); }
        });
        return tcs.Task;
    }
}
