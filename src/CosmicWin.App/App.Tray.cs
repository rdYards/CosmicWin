using System.Diagnostics;
using System.Windows.Controls;
using H.NotifyIcon;
using CosmicWin.Core;
using CosmicWin.Core.Configuration;

namespace CosmicWin.App;

/// <summary>Notification-area icon and its menu.</summary>
public partial class App
{
    private TaskbarIcon? _trayIcon;
    private MenuItem? _pauseItem;

    // A reload caused by a click in the Settings submenu needs no "Config reloaded" toast.
    private bool _quietReload;

    private void CreateTrayIcon()
    {
        _trayIcon = new TaskbarIcon
        {
            ToolTipText = "CosmicWin",
            ContextMenu = CreateTrayMenu(),
        };

        // Use the executable's embedded icon (ApplicationIcon in the .csproj)
        try
        {
            var exePath = Environment.ProcessPath;
            if (exePath != null && System.IO.File.Exists(exePath))
                _trayIcon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
        }
        catch (Exception ex)
        {
            Logger.Instance.Warn($"Could not load tray icon: {ex.Message}");
        }

        _trayIcon.ForceCreate();
        Logger.Instance.Info("Tray icon created");
    }

    private ContextMenu CreateTrayMenu()
    {
        var menu = new ContextMenu();

        _pauseItem = new MenuItem { Header = "Pause tiling", IsCheckable = true };
        _pauseItem.Click += (_, _) => SetPaused(_pauseItem.IsChecked);

        var autostartItem = new MenuItem
        {
            Header = "Start at logon",
            IsCheckable = true,
            IsChecked = AutostartManager.IsEnabled(),
        };
        autostartItem.Click += (_, _) =>
        {
            AutostartManager.SetEnabled(autostartItem.IsChecked);
            Logger.Instance.Info($"Autostart toggled to {autostartItem.IsChecked} via tray menu");
        };

        menu.Items.Add(_pauseItem);
        menu.Items.Add(CreateSettingsMenu(menu));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("Reload config", ReloadConfig));
        menu.Items.Add(MenuAction("Open config file", () => ShellOpen(_configManager.ConfigPath)));
        menu.Items.Add(MenuAction("Open log", () => ShellOpen(Logger.GetDefaultLogPath())));
        menu.Items.Add(MenuAction("Export diagnostics…", ExportDiagnostics));
        menu.Items.Add(autostartItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction($"Quit  ({KeybindRegistrar.PanicShortcut})", () => Shutdown()));
        return menu;
    }

    // ──────────────── Quick settings ────────────────

    private static readonly (string Label, int Pixels)[] GapPresets =
        { ("None", 0), ("Small (4 px)", 4), ("Medium (8 px)", 8), ("Large (16 px)", 16) };

    /// <summary>
    /// The handful of settings worth changing without opening the config file. Each click
    /// rewrites just that value in the file (comments and layout of the file are kept) and
    /// the normal live reload applies it. Everything else stays in the file.
    /// </summary>
    private MenuItem CreateSettingsMenu(ContextMenu owner)
    {
        var settings = new MenuItem { Header = "Settings" };

        var tiling = new MenuItem { Header = "Tile windows on this workspace", IsCheckable = true };
        tiling.Click += (_, _) => Guarded("toggle tiling", () =>
        {
            // "This workspace" is the one on the monitor the menu was opened on.
            int monitor = _monitorManager.GetMonitorAtCursor()?.Index ?? 0;
            _dispatcher.ToggleTiling(monitor);
        });

        var gaps = new MenuItem { Header = "Gaps between windows" };
        var gapItems = new List<(MenuItem Item, int Pixels)>();
        foreach (var (label, pixels) in GapPresets)
        {
            var item = new MenuItem { Header = label, IsCheckable = true };
            item.Click += (_, _) => ChangeConfig(text =>
                ConfigEditor.SetInt(ConfigEditor.SetInt(text, "layout", "gaps_inner", pixels), "layout", "gaps_outer", pixels));
            gaps.Items.Add(item);
            gapItems.Add((item, pixels));
        }

        var animations = new MenuItem { Header = "Animations", IsCheckable = true };
        animations.Click += (_, _) => ChangeConfig(text =>
            ConfigEditor.SetBool(text, "animations", "enabled", animations.IsChecked));

        var workspaces = new MenuItem { Header = "Win+number" };
        var perMonitor = new MenuItem { Header = "Switches workspace on the current monitor", IsCheckable = true };
        var jumpsMonitor = new MenuItem { Header = "Jumps to that monitor", IsCheckable = true };
        perMonitor.Click += (_, _) => ChangeConfig(text => ConfigEditor.SetString(text, "general", "workspace_mode", "virtual"));
        jumpsMonitor.Click += (_, _) => ChangeConfig(text => ConfigEditor.SetString(text, "general", "workspace_mode", "monitor_bound"));
        workspaces.Items.Add(perMonitor);
        workspaces.Items.Add(jumpsMonitor);

        settings.Items.Add(tiling);
        settings.Items.Add(gaps);
        settings.Items.Add(animations);
        settings.Items.Add(workspaces);

        // Show the current state every time the menu opens.
        owner.Opened += (_, _) => Guarded("refresh settings menu", () =>
        {
            var config = _configManager.Current;
            int monitor = _monitorManager.GetMonitorAtCursor()?.Index ?? 0;
            tiling.IsChecked = _workspaceManager.GetActiveWorkspace(monitor)?.TilingEnabled ?? true;
            foreach (var (item, pixels) in gapItems)
                item.IsChecked = config.Layout.GapsInner == pixels && config.Layout.GapsOuter == pixels;
            animations.IsChecked = config.Animations.Enabled;
            bool bound = config.General.WorkspaceMode.Equals("monitor_bound", StringComparison.OrdinalIgnoreCase);
            perMonitor.IsChecked = !bound;
            jumpsMonitor.IsChecked = bound;
        });

        return settings;
    }

    /// <summary>Apply an edit to the config file's text and let the file watcher reload it.</summary>
    private void ChangeConfig(Func<string, string> edit) => Guarded("change a setting", () =>
    {
        string path = _configManager.ConfigPath;
        byte[] bytes = System.IO.File.ReadAllBytes(path);
        bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        string before = new System.Text.UTF8Encoding(false).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
        string after = edit(before);
        if (after == before) return;

        _quietReload = true;
        // Written back in the same encoding, byte-order mark included or not, as found.
        System.IO.File.WriteAllText(path, after, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom));
    });

    private void Guarded(string what, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            Logger.Instance.Error($"Tray: could not {what}", ex);
            Notify($"Could not {what}: {ex.Message}", H.NotifyIcon.Core.NotificationIcon.Warning);
        }
    }

    // ──────────────── Diagnostics ────────────────

    /// <summary>
    /// Put a zip with the recent log, the config and a system description on the Desktop
    /// and show it in Explorer, ready to attach to a bug report. Nothing is sent anywhere.
    /// </summary>
    private void ExportDiagnostics() => Guarded("export diagnostics", () =>
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string zip = DiagnosticsExporter.Export(
            desktop, Logger.GetDefaultLogPath(), _configManager.ConfigPath,
            DescribeSystem(), profile, DateTime.Now);

        Logger.Instance.Info("Diagnostics exported");
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{zip}\"") { UseShellExecute = true });
        Notify("Diagnostics saved to your Desktop: " + System.IO.Path.GetFileName(zip));
    });

    private string DescribeSystem()
    {
        var sb = new System.Text.StringBuilder();
        var version = typeof(App).Assembly.GetName().Version;
        sb.AppendLine($"CosmicWin      {version?.ToString(3)}");
        sb.AppendLine($"Windows        {Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")})");
        sb.AppendLine($".NET           {Environment.Version}");
        sb.AppendLine($"Program folder {AppContext.BaseDirectory}");
        sb.AppendLine($"Config file    {_configManager.ConfigPath}");
        sb.AppendLine($"Config problem {_configManager.LoadError ?? "none"}");
        sb.AppendLine($"Instance       {Environment.GetEnvironmentVariable("COSMICWIN_INSTANCE") ?? "(default)"}");
        sb.AppendLine($"Paused         {_paused}");
        sb.AppendLine($"Start at logon {AutostartManager.IsEnabled()}");
        sb.AppendLine($"Workspace mode {_configManager.Current.General.WorkspaceMode}, {_configManager.Current.General.WorkspaceCount} per monitor");
        sb.AppendLine();
        sb.AppendLine("Monitors");
        foreach (var mon in _monitorManager.Monitors)
        {
            var ws = _workspaceManager.GetActiveWorkspace(mon.Index);
            sb.AppendLine($"  {mon.Index}: {mon.Bounds.Width}x{mon.Bounds.Height} at ({mon.Bounds.Left},{mon.Bounds.Top}), " +
                          $"work area {mon.EffectiveWorkArea.Width}x{mon.EffectiveWorkArea.Height} at ({mon.EffectiveWorkArea.Left},{mon.EffectiveWorkArea.Top}), " +
                          $"scaling {mon.ScaleFactor * 100:0}%");
            if (ws != null)
                sb.AppendLine($"     workspace {ws.Id + 1}, tiling {(ws.TilingEnabled ? "on" : "off")}, {ws.Windows.Count} window(s), " +
                              $"layout {CosmicWin.Layout.LayoutRenderer.ToText(ws.Layout)}");
        }
        return sb.ToString();
    }

    private static MenuItem MenuAction(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { Logger.Instance.Error($"Tray action '{header}' failed", ex); }
        };
        return item;
    }

    private static void ShellOpen(string path) =>
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });

    private void Notify(string message, H.NotifyIcon.Core.NotificationIcon icon = H.NotifyIcon.Core.NotificationIcon.Info)
    {
        try { _trayIcon?.ShowNotification("CosmicWin", message, icon); }
        catch (Exception ex) { Logger.Instance.Debug($"Tray notification failed: {ex.Message}"); }
    }
}
