using System.Diagnostics;
using System.Text;
using System.Windows;
using CosmicWin.Core;
using CosmicWin.Core.Configuration;
using CosmicWin.Core.Interop;

namespace CosmicWin.App;

/// <summary>
/// The session header written to the log and the diagnostics export. Everything here must
/// also work when startup failed half-way, so each part is gathered on its own and a part
/// that cannot be gathered says so instead of taking the rest down with it.
/// </summary>
public partial class App
{
    /// <summary>What the marker of the previous session said, if that session did not exit cleanly.</summary>
    private string? _previousUncleanSession;
    private string? _sessionMarkerPath;

    private static string MarkerPath => SessionMarker.PathFor(Logger.GetDefaultLogPath(), IpcServer.PipeName);

    private static string AppVersion =>
        System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(App).Assembly)
            ?.InformationalVersion
        ?? typeof(App).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    /// <summary>Tray menu: put the diagnostics zip on the Desktop and show it in Explorer.</summary>
    private void ExportDiagnostics() => Guarded("export diagnostics", () =>
    {
        string zip = WriteDiagnosticsZip(DescribeSystem());
        Logger.Instance.Info("Diagnostics exported");
        ShowInExplorer(zip);
        Notify("Diagnostics saved to your Desktop: " + System.IO.Path.GetFileName(zip));
    });

    /// <summary>
    /// <c>CosmicWin.exe --export-diagnostics</c>, and the button on the "failed to start" box:
    /// write the zip without a running, working CosmicWin.
    /// </summary>
    private string? ExportDiagnosticsStandalone(bool showResult)
    {
        try
        {
            string zip = WriteDiagnosticsZip(DescribeSystem());
            Logger.Instance.Info("Diagnostics exported (standalone)");
            ShowInExplorer(zip);
            if (showResult)
                MessageBox.Show($"Diagnostics saved to your Desktop:\n{System.IO.Path.GetFileName(zip)}\n\n" +
                                "Attach that file to your bug report.", "CosmicWin",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return zip;
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Could not export diagnostics", ex);
            MessageBox.Show($"Could not save diagnostics:\n{ex.Message}\n\nThe log is at:\n{Logger.GetDefaultLogPath()}",
                "CosmicWin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    private string WriteDiagnosticsZip(string systemInfo)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string configPath = _configManager?.ConfigPath ?? ConfigManager.GetDefaultConfigPath();

        var extra = new Dictionary<string, string> { ["windows-events.txt"] = CrashEventReader.RecentCrashes() };
        var words = DiagnosticsExporter.PrivateWords(Environment.UserName, Environment.MachineName, Environment.UserDomainName);

        return DiagnosticsExporter.Export(desktop, Logger.GetDefaultLogPath(), configPath,
            systemInfo, profile, DateTime.Now, extra, words);
    }

    private static void ShowInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Instance.Warn($"Could not open Explorer: {ex.Message}"); }
    }

    /// <summary>Write the system description to the log, so the log explains itself after a restart or rotation.</summary>
    private void LogSessionHeader(string reason)
    {
        try { Logger.Instance.Info($"System ({reason}):\n{DescribeSystem()}"); }
        catch (Exception ex) { Logger.Instance.Warn($"Could not describe the system: {ex.Message}"); }
    }

    /// <summary>Version, Windows, monitors, windows, settings. Program names and window classes only.</summary>
    private string DescribeSystem()
    {
        var sb = new StringBuilder();

        Part(sb, null, () =>
        {
            var text = new StringBuilder();
            text.AppendLine($"CosmicWin      {AppVersion}");
            text.AppendLine($"Windows        {Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")})");
            text.AppendLine($".NET           {Environment.Version} ({System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture})");
            text.AppendLine($"Elevated       {(Environment.IsPrivilegedProcess ? "YES (CosmicWin is meant to run unelevated)" : "no")}");
            text.AppendLine($"Program folder {AppContext.BaseDirectory}");
            text.AppendLine($"Instance       {Environment.GetEnvironmentVariable("COSMICWIN_INSTANCE") ?? "(default)"}");
            text.AppendLine($"Running since  {Process.GetCurrentProcess().StartTime:yyyy-MM-dd HH:mm:ss}");
            text.AppendLine($"Remote session {SessionHelper.IsRemoteSession()}");
            text.AppendLine($"Window contents while dragging {NativeMethods.GetDragFullWindows()?.ToString() ?? "unknown"}");
            text.AppendLine($"Admin policy   {AdminPolicy.Describe()}");
            text.AppendLine($"Culture        {System.Globalization.CultureInfo.CurrentCulture.Name}, UI {System.Globalization.CultureInfo.CurrentUICulture.Name}");
            string? unclean = _previousUncleanSession ?? (_sessionMarkerPath == null ? SessionMarker.Peek(MarkerPath) : null);
            text.AppendLine($"Previous exit  {(unclean == null ? "clean" : $"NOT CLEAN: the session that {unclean} ended without a normal shutdown")}");
            return text.ToString();
        });

        Part(sb, null, () =>
        {
            if (_configManager == null) return "Config         not loaded yet\n";
            var text = new StringBuilder();
            text.AppendLine($"Config file    {_configManager.ConfigPath}");
            text.AppendLine($"Config problem {_configManager.LoadError ?? "none"}");
            text.AppendLine($"Paused         {_paused}");
            text.AppendLine($"Start at logon {AutostartManager.IsEnabled()}");
            var general = _configManager.Current.General;
            text.AppendLine($"Workspace mode {general.WorkspaceMode}");
            text.AppendLine($"Desktops       {Math.Max(1, CosmicWin.Core.Interop.VirtualDesktops.Order().Count)} Windows virtual desktop(s)");
            return text.ToString();
        });

        Part(sb, "Other window tools running", () =>
        {
            var names = Process.GetProcesses().Select(p => { using (p) return p.ProcessName; });
            var found = SystemReport.ConflictsAmong(names);
            return found.Count == 0 ? "  (none of the known ones)\n" : "  " + string.Join(", ", found) + "\n";
        });

        Part(sb, "Monitors", () =>
        {
            if (_monitorManager == null) return "  (not started)\n";
            var text = new StringBuilder();
            foreach (var mon in _monitorManager.Monitors)
            {
                text.AppendLine($"  {mon.Index}: {mon.Bounds.Width}x{mon.Bounds.Height} at ({mon.Bounds.Left},{mon.Bounds.Top}), " +
                                $"work area {mon.EffectiveWorkArea.Width}x{mon.EffectiveWorkArea.Height} at ({mon.EffectiveWorkArea.Left},{mon.EffectiveWorkArea.Top}), " +
                                $"scaling {mon.ScaleFactor * 100:0}%");
                var ws = _workspaceManager?.GetActiveWorkspace(mon.Index);
                if (ws != null)
                    text.AppendLine($"     workspace {ws.Id + 1}, tiling {(ws.TilingEnabled ? "on" : "off")}, {ws.Windows.Count} window(s), " +
                                    $"layout {CosmicWin.Layout.LayoutRenderer.ToText(ws.Layout)}");
            }
            return text.ToString();
        });

        Part(sb, "Managed windows", () =>
            _windowTracker == null ? "  (not started)\n" : SystemReport.WindowTable(_windowTracker.Windows));

        Part(sb, "Settings that differ from the defaults", () =>
            _configManager == null ? "  (config not loaded)\n" : SystemReport.NonDefaultSettings(_configManager.Current));

        Part(sb, "Shortcuts in effect", () =>
            _configManager == null ? "  (config not loaded)\n" : SystemReport.Keybinds(_configManager.Current.Keybinds));

        return sb.ToString();
    }

    private static void Part(StringBuilder sb, string? heading, Func<string> build)
    {
        if (heading != null) sb.AppendLine().AppendLine(heading);
        try { sb.Append(build()); }
        catch (Exception ex) { sb.AppendLine($"  (unavailable: {ex.GetType().Name}: {ex.Message})"); }
    }
}
