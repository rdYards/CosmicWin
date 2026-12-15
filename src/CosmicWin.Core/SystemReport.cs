using System.Collections;
using System.Reflection;
using System.Text;
using CosmicWin.Core.Configuration;

namespace CosmicWin.Core;

/// <summary>
/// Text building blocks for the session header in the log and for system.txt in a
/// diagnostics export. Pure formatting: callers gather the facts, so this is testable
/// and never touches other processes.
/// </summary>
public static class SystemReport
{
    /// <summary>
    /// Programs that also move windows or hook the keyboard. When one runs next to
    /// CosmicWin, "odd behaviour" is usually the two of them disagreeing.
    /// Matched against process names only.
    /// </summary>
    public static readonly string[] KnownConflicts =
    {
        "PowerToys.FancyZones", "komorebi", "glazewm", "whim", "workspacer", "bug.n", "AutoHotkey",
        "AutoHotkey64", "AutoHotkey32", "AutoHotkeyUX", "DisplayFusion", "AquaSnap", "MaxTo", "Divvy",
        "WindowGrid", "Rectangle", "FancyWM", "Seelen-ui", "yasb", "hyprwin", "HyprWin",
    };

    /// <summary>Which of the known conflicting tools are among the running process names.</summary>
    public static IReadOnlyList<string> ConflictsAmong(IEnumerable<string> runningProcessNames)
    {
        var running = new HashSet<string>(runningProcessNames, StringComparer.OrdinalIgnoreCase);
        return KnownConflicts.Where(running.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Every shortcut in effect, one per line: <c>FocusLeft = SUPER+LEFT</c>.</summary>
    public static string Keybinds(KeybindsConfig keybinds)
    {
        var sb = new StringBuilder();
        foreach (var p in ScalarProperties(keybinds))
            sb.AppendLine($"  {p.Name} = {Show(p.GetValue(keybinds))}");
        return sb.ToString();
    }

    /// <summary>
    /// Every setting that differs from a fresh default config, one per line:
    /// <c>Layout.GapsInner = 4 (default 8)</c>. Keybinds are listed separately.
    /// </summary>
    public static string NonDefaultSettings(CosmicWinConfig current)
    {
        var defaults = new CosmicWinConfig();
        var sb = new StringBuilder();
        foreach (var section in typeof(CosmicWinConfig).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (section.PropertyType == typeof(KeybindsConfig)) continue;
            object? cur = section.GetValue(current), def = section.GetValue(defaults);

            if (cur is IList list)
            {
                if (list.Count > 0) sb.AppendLine($"  {section.Name}: {list.Count} entr{(list.Count == 1 ? "y" : "ies")}");
                continue;
            }
            if (cur is null || def is null) continue;

            foreach (var p in ScalarProperties(cur))
            {
                string a = Show(p.GetValue(cur)), b = Show(p.GetValue(def));
                if (a != b) sb.AppendLine($"  {section.Name}.{p.Name} = {a} (default {b})");
            }
        }
        return sb.Length == 0 ? "  (none: every setting is at its default)\n" : sb.ToString();
    }

    /// <summary>One line per managed window. No titles.</summary>
    public static string WindowTable(IEnumerable<ManagedWindow> windows, Func<ManagedWindow, string>? state = null)
    {
        var sb = new StringBuilder();
        foreach (var w in windows.OrderBy(w => w.MonitorIndex).ThenBy(w => w.WorkspaceId))
        {
            var flags = new List<string>();
            if (state != null) flags.Add(state(w));
            if (w.IsFloating) flags.Add("floating");
            if (w.IsFullscreen) flags.Add("fullscreen");
            if (w.IsMinimized) flags.Add("minimized");
            sb.AppendLine($"  [{w.Handle}] {w.ProcessName} class={w.ClassName} mon={w.MonitorIndex} ws={w.WorkspaceId + 1} " +
                          $"{string.Join(",", flags.Where(f => f.Length > 0))} " +
                          $"at ({w.Bounds.Left},{w.Bounds.Top}) {w.Bounds.Width}x{w.Bounds.Height}");
        }
        return sb.Length == 0 ? "  (none)\n" : sb.ToString();
    }

    private static IEnumerable<PropertyInfo> ScalarProperties(object o) =>
        o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0);

    private static string Show(object? value) => value switch
    {
        null => "(unset)",
        string s => s.Length == 0 ? "\"\"" : s,
        bool b => b ? "true" : "false",
        IEnumerable e => "[" + string.Join(", ", e.Cast<object?>().Select(Show)) + "]",
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}
