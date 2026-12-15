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
        ApplyMenuTheme(menu);
        menu.Opened += (_, _) => ApplyMenuTheme(menu);

        _pauseItem = new MenuItem { Header = "Pause tiling", IsCheckable = true };
        _pauseItem.Click += (_, _) => SetPaused(_pauseItem.IsChecked);

        var autostartItem = new MenuItem
        {
            Header = AdminPolicy.DisableAutostart ? "Start at logon (turned off by your administrator)" : "Start at logon",
            IsCheckable = true,
            IsChecked = !AdminPolicy.DisableAutostart && AutostartManager.IsEnabled(),
            IsEnabled = !AdminPolicy.DisableAutostart,
        };
        autostartItem.Click += (_, _) =>
        {
            AutostartManager.SetEnabled(autostartItem.IsChecked);
            Logger.Instance.Info($"Autostart toggled to {autostartItem.IsChecked} via tray menu");
        };

        var quit = MenuAction("Quit", () => Shutdown());
        quit.InputGestureText = KeybindRegistrar.PanicShortcut;

        menu.Items.Add(_pauseItem);
        menu.Items.Add(CreateSettingsMenu(menu));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("Reload config", ReloadConfig));
        menu.Items.Add(MenuAction("Open config file", () => ShellOpen(_configManager.ConfigPath)));
        menu.Items.Add(MenuAction("Open log", () => ShellOpen(Logger.GetDefaultLogPath())));
        menu.Items.Add(MenuAction("Export diagnostics…", ExportDiagnostics));
        menu.Items.Add(autostartItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(quit);
        return menu;
    }

    private bool? _menuIsDark;

    /// <summary>
    /// Give the menu the look of Windows 11's own, light or dark: .NET's Fluent theme. Only
    /// for the menu, because applied to the whole program it would restyle the overlays.
    /// </summary>
    private void ApplyMenuTheme(ContextMenu menu)
    {
        bool dark = OverlayTheme.AppsUseDarkTheme();
        if (_menuIsDark == dark) return;
        _menuIsDark = dark;
        try
        {
            var theme = new System.Windows.ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.{(dark ? "Dark" : "Light")}.xaml"),
            };
            menu.Resources.MergedDictionaries.Clear();
            menu.Resources.MergedDictionaries.Add(theme);
            if (theme[typeof(ContextMenu)] is System.Windows.Style style) menu.Style = style;
        }
        catch (Exception ex)
        {
            Logger.Instance.Warn($"Could not give the tray menu the Windows 11 look: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ──────────────── Quick settings ────────────────

    private static readonly (string Label, int Pixels)[] GapPresets =
        { ("None", 0), ("Small (4 px)", 4), ("Medium (8 px)", 8), ("Large (16 px)", 16) };

    private static readonly (string Label, string Key)[] ResizeKeyPresets =
    {
        ("Win+R, as on COSMIC (replaces Run)", "R"),
        ("Win+Z (replaces Snap layouts)", "Z"),
        ("Win+J", "J"),
    };

    /// <summary>
    /// The handful of settings worth changing without opening the config file. Each click
    /// rewrites just that value in the file (comments and layout of the file are kept) and
    /// the normal live reload applies it. Everything else stays in the file.
    /// </summary>
    private MenuItem CreateSettingsMenu(ContextMenu owner)
    {
        var settings = new MenuItem { Header = "Settings" };

        var autoTiling = new MenuItem { Header = "Auto-tiling" };
        var tileAll = new MenuItem { Header = "On all workspaces", IsCheckable = true };
        tileAll.Click += (_, _) => ChangeConfig(text =>
            ConfigEditor.SetBool(text, "layout", "auto_tiling", tileAll.IsChecked));

        var tiling = new MenuItem { Header = "On this workspace", IsCheckable = true };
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
        var perMonitor = new MenuItem { Header = "Goes to that virtual desktop", IsCheckable = true };
        var jumpsMonitor = new MenuItem { Header = "Jumps to that monitor", IsCheckable = true };
        perMonitor.Click += (_, _) => ChangeConfig(text => ConfigEditor.SetString(text, "general", "workspace_mode", "virtual"));
        jumpsMonitor.Click += (_, _) => ChangeConfig(text => ConfigEditor.SetString(text, "general", "workspace_mode", "monitor_bound"));
        workspaces.Items.Add(perMonitor);
        workspaces.Items.Add(jumpsMonitor);

        // Hold-to-resize key: R as on COSMIC, or a key that leaves Win+R (Run) to Windows.
        var resize = new MenuItem { Header = "Resize key (hold + arrows)" };
        var resizeItems = new List<(MenuItem Item, string Key)>();
        foreach (var (label, key) in ResizeKeyPresets)
        {
            var item = new MenuItem { Header = label, IsCheckable = true };
            item.Click += (_, _) => ChangeConfig(text => ConfigEditor.SetString(
                ConfigEditor.SetString(text, "keybinds", "resize_outward", $"SUPER+{key}"),
                "keybinds", "resize_inward", $"SUPER+SHIFT+{key}"));
            resize.Items.Add(item);
            resizeItems.Add((item, key));
        }

        autoTiling.Items.Add(tiling);
        autoTiling.Items.Add(tileAll);

        settings.Items.Add(autoTiling);
        settings.Items.Add(gaps);
        settings.Items.Add(animations);
        settings.Items.Add(workspaces);
        settings.Items.Add(resize);

        // Show the current state every time the menu opens.
        owner.Opened += (_, _) => Guarded("refresh settings menu", () =>
        {
            var config = _configManager.Current;
            int monitor = _monitorManager.GetMonitorAtCursor()?.Index ?? 0;
            tileAll.IsChecked = config.Layout.AutoTiling;
            tiling.InputGestureText = config.Keybinds.ToggleTiling.Replace("SUPER", "Win");
            tiling.IsChecked = _workspaceManager.GetActiveWorkspace(monitor)?.TilingEnabled ?? true;
            foreach (var (item, pixels) in gapItems)
                item.IsChecked = config.Layout.GapsInner == pixels && config.Layout.GapsOuter == pixels;
            animations.IsChecked = config.Animations.Enabled;
            bool bound = config.General.WorkspaceMode.Equals("monitor_bound", StringComparison.OrdinalIgnoreCase);
            perMonitor.IsChecked = !bound;
            jumpsMonitor.IsChecked = bound;
            foreach (var (item, key) in resizeItems)
                item.IsChecked = config.Keybinds.ResizeOutward.Equals($"SUPER+{key}", StringComparison.OrdinalIgnoreCase)
                              && config.Keybinds.ResizeInward.Equals($"SUPER+SHIFT+{key}", StringComparison.OrdinalIgnoreCase);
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
