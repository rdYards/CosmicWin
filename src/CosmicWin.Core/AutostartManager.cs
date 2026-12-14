using Microsoft.Win32;

namespace CosmicWin.Core;

/// <summary>
/// Manages CosmicWin autostart through the per-user Run key
/// (HKCU\Software\Microsoft\Windows\CurrentVersion\Run).
/// CosmicWin runs unelevated, so no scheduled task and no administrator rights are involved.
/// </summary>
public static class AutostartManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "CosmicWin";

    /// <summary>Returns true if CosmicWin is registered to start at logon.</summary>
    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(AppName) != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Called once at startup. The tray toggle (the registry value) is what decides;
    /// <paramref name="configWantsAutostart"/> can only switch it on, never off. When
    /// autostart is on, the stored path is refreshed in case the folder was moved.
    /// </summary>
    public static void SyncAtStartup(bool configWantsAutostart)
    {
        if (configWantsAutostart || IsEnabled()) Enable();
    }

    public static void Enable()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (exePath == null)
            {
                Logger.Instance.Warn("Cannot enable autostart: executable path unknown");
                return;
            }

            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;

            var value = $"\"{exePath}\"";
            if (key.GetValue(AppName) as string == value) return;
            key.SetValue(AppName, value);
            Logger.Instance.Info($"Autostart registry entry set: {exePath}");
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Failed to enable autostart", ex);
        }
    }

    public static void Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(AppName) != null)
            {
                key.DeleteValue(AppName, throwOnMissingValue: false);
                Logger.Instance.Info("Autostart registry entry removed");
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Failed to disable autostart", ex);
        }
    }

    /// <summary>Set autostart state based on config value.</summary>
    public static void SetEnabled(bool enabled)
    {
        if (enabled) Enable();
        else Disable();
    }
}
