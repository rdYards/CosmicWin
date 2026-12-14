using System.Diagnostics;
using System.Windows.Controls;
using H.NotifyIcon;
using CosmicWin.Core;

namespace CosmicWin.App;

/// <summary>Notification-area icon and its menu.</summary>
public partial class App
{
    private TaskbarIcon? _trayIcon;
    private MenuItem? _pauseItem;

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
        menu.Items.Add(MenuAction("Reload config", ReloadConfig));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("Open config", () => ShellOpen(_configManager.ConfigPath)));
        menu.Items.Add(MenuAction("Open log", () => ShellOpen(Logger.GetDefaultLogPath())));
        menu.Items.Add(autostartItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction($"Quit  ({KeybindRegistrar.PanicShortcut})", () => Shutdown()));
        return menu;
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
