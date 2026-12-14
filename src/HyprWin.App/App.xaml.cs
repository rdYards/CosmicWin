using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using HyprWin.Core;
using HyprWin.Core.Configuration;
using HyprWin.Core.Interop;

namespace HyprWin.App;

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
    private WindowRuleEngine _windowRuleEngine = null!;
    private IpcServer _ipcServer = null!;
    private IpcCommandHandler _ipcHandler = null!;
    private HwndSource? _messageHookSource;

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
            Logger.Instance.Info("CosmicWin starting...");

            // CLI client mode: "dispatch ...", "get ...", "reload", "version" are sent to
            // the running instance over the named pipe.
            var cmdArgs = Environment.GetCommandLineArgs();
            if (cmdArgs.Length > 1 && IpcCommandHandler.IsCliVerb(cmdArgs[1]))
            {
                IpcCommandHandler.RunCliClient(cmdArgs.Skip(1));
                Shutdown(0);
                return;
            }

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
            // Setting it to 0 for this session makes keyboard focus switching reliable.
            try { NativeMethods.DisableForegroundLockTimeout(); }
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
            _workspaceManager.Initialize(config.General.WorkspaceCount);

            _tilingEngine = new TilingEngine(_monitorManager, _animationEngine);
            _tilingEngine.UpdateLayout(config.Layout.GapsInner, config.Layout.GapsOuter);

            _dispatcher = new WindowDispatcher(_windowTracker, _workspaceManager, _tilingEngine, _monitorManager);
            _dispatcher.SetTerminalCommand(config.General.TerminalCommand);
            _dispatcher.SetWorkspaceMode(config.General.WorkspaceMode);

            // Keyboard hook (must be installed on the UI thread)
            _keyboardHook = new KeyboardHook();
            KeybindRegistrar.Register(_keyboardHook, _dispatcher, config, Panic);
            _keyboardHook.Install();

            // Start tracking and adopt the windows that already exist
            _windowTracker.Start(_monitorManager);
            _workspaceManager.AssignExistingWindows();

            _workspaceManager.RetileRequested += Retile;
            _workspaceManager.WorkspaceSwitched += OnWorkspaceSwitched;

            _windowTracker.WindowAdded += OnWindowAdded;
            _windowTracker.WindowRemoved += OnWindowRemoved;
            _windowTracker.FocusChanged += OnFocusChanged;
            _windowTracker.WindowRestored += hwnd => RetileWorkspaceOf(hwnd);
            _windowTracker.WindowMinimized += hwnd => RetileWorkspaceOf(hwnd);

            RetileAll();

            _borderRenderer = new BorderRenderer();
            ApplyTheme(config);
            _borderRenderer.Start();

            // Mouse hook (Super + left drag = swap, Super + right drag = resize)
            _mouseHook = new MouseHook(_windowTracker, _workspaceManager, _tilingEngine, _monitorManager);
            _mouseHook.Install();

            _ipcHandler = new IpcCommandHandler(_dispatcher, _windowTracker, ReloadConfig);
            _ipcServer = new IpcServer(HandleIpcCommandAsync);
            _ipcServer.Start();

            CreateTrayIcon();
            AutostartManager.SetEnabled(config.General.Autostart);

            _monitorManager.MonitorChanged += OnMonitorsChanged;
            SetupDisplayChangeHook();

            _configManager.ConfigChanged += OnConfigChanged;
            _configManager.StartWatching();

            Logger.Instance.Info("CosmicWin started successfully");
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Fatal error during startup", ex);
            MessageBox.Show($"CosmicWin failed to start:\n{ex.Message}", "CosmicWin",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shuttingDown = true;
        Logger.Instance.Info("CosmicWin shutting down...");

        try
        {
            _ipcServer?.Dispose();
            _messageHookSource?.Dispose();

            // Release hooks first so no shortcut fires during teardown
            _mouseHook?.Dispose();
            _keyboardHook?.Dispose();
            _borderRenderer?.Dispose();

            // Put every managed window back where it was before CosmicWin started
            _windowTracker?.RestoreAllWindows();

            _windowTracker?.Dispose();
            _animationEngine?.Dispose();
            _configManager?.Dispose();
            _trayIcon?.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error during shutdown", ex);
        }

        Logger.Instance.Info("CosmicWin stopped");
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
    }

    private void Panic()
    {
        Logger.Instance.Warn($"Panic shortcut {KeybindRegistrar.PanicShortcut} pressed, shutting down");
        Shutdown();
    }

    // ──────────────── Pause ────────────────

    private void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        _keyboardHook.Enabled = !paused;

        if (paused)
        {
            _mouseHook.Uninstall();
            _borderRenderer.Hide();
        }
        else
        {
            _mouseHook.Install();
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

    // ──────────────── Event handlers ────────────────

    private void OnWorkspaceSwitched(int monitorIndex, int workspaceIndex)
    {
        if (_shuttingDown) return;
        // A second, non-animated pass after the switch has painted: makes sure windows
        // parked off-screen by the previous workspace are back in place.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            var ws = _workspaceManager.GetActiveWorkspace(monitorIndex);
            if (ws != null) Retile(ws, animate: false);
        });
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
        _workspaceManager.RemoveWindow(hwnd);
        Logger.Instance.Debug($"Window removed: {hwnd}");
    }

    private void OnFocusChanged(IntPtr hwnd)
    {
        _workspaceManager.UpdateFocus(hwnd);
        if (_paused) return;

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

        UpdateInactiveOpacity(hwnd, _configManager.Current.Theme.InactiveOpacity);
    }

    // ──────────────── Configuration ────────────────

    private void ReloadConfig() => OnConfigChanged(_configManager.Load());

    private void ApplyTheme(HyprWinConfig config)
    {
        _borderRenderer?.UpdateTheme(
            config.Theme.BorderActive,
            config.Theme.BorderActiveGradient,
            config.Theme.BorderAngle,
            config.Theme.BorderAngleSpeed,
            config.Theme.BorderInactive,
            config.Layout.BorderSize,
            config.Layout.Rounding);
    }

    private void OnConfigChanged(HyprWinConfig config)
    {
        // Raised from the file watcher thread as well as from the UI thread.
        Dispatcher.Invoke(() =>
        {
            try
            {
                KeybindRegistrar.Register(_keyboardHook, _dispatcher, config, Panic);
                _animationEngine.UpdateFromConfig(config.Animations);
                RegisterBeziers(config);
                LoadWindowRules(config);
                _tilingEngine.UpdateLayout(config.Layout.GapsInner, config.Layout.GapsOuter);
                ApplyTheme(config);
                _dispatcher.SetTerminalCommand(config.General.TerminalCommand);
                _dispatcher.SetWorkspaceMode(config.General.WorkspaceMode);
                _windowTracker.SetExclusions(
                    config.Exclude.ProcessNames,
                    config.Exclude.ClassNames,
                    config.Exclude.AllowPopupProcessNames,
                    config.Exclude.AllowPopupClassNames);
                AutostartManager.SetEnabled(config.General.Autostart);

                RetileAll();
                Notify("Config reloaded");
                Logger.Instance.Info("Config reload applied to all subsystems");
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
    /// set to auto-hide) so tiles always fill the space Windows actually leaves free.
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
        Dispatcher.BeginInvoke(DispatcherPriority.Background, RetileAll);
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
