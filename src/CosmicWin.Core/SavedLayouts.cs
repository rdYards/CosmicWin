using System.IO;
using System.Text.Json;
using CosmicWin.Core.Interop;

namespace CosmicWin.Core;

/// <summary>
/// The layouts of all workspaces, kept in a file so that quitting, updating or crashing does
/// not lose them. Windows stay open meanwhile and keep their handles, so each one can be put
/// back exactly. After signing out or restarting the PC all windows are new and nothing matches.
/// No window titles are stored.
/// </summary>
public sealed record SavedLayouts
{
    public sealed record SavedWindow(long Handle, uint ProcessId, string ProcessName, bool Floating);

    public sealed record SavedWorkspace(Guid Desktop, string Monitor, bool Tiling, string Layout, List<SavedWindow> Windows);

    public bool AutoTiling { get; init; } = true;
    public List<SavedWorkspace> Workspaces { get; init; } = new();

    public static string PathFor(string logPath, string instanceName) =>
        Path.Combine(Path.GetDirectoryName(logPath)!, $"layouts-{instanceName}.json");

    /// <summary>The saved windows that still exist and belong to the same process.</summary>
    public HashSet<IntPtr> WindowsStillOpen() => Workspaces.SelectMany(ws => ws.Windows)
        .Where(w => NativeMethods.GetWindowThreadProcessId((IntPtr)w.Handle, out uint pid) != 0 && pid == w.ProcessId)
        .Select(w => (IntPtr)w.Handle)
        .ToHashSet();

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>The layouts in a file, or null when there is none or it cannot be read.</summary>
    public static SavedLayouts? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var saved = JsonSerializer.Deserialize<SavedLayouts>(File.ReadAllText(path));
            bool complete = saved is { Workspaces: not null }
                && saved.Workspaces.All(ws => ws is { Monitor: not null, Layout: not null, Windows: not null }
                                              && ws.Windows.All(w => w is { ProcessName: not null }));
            return complete ? saved : null;
        }
        catch (Exception ex)
        {
            Logger.Instance.Warn($"Could not read the saved layouts: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Replaces the file in one step, so a crash cannot leave half of it.</summary>
    public static void Write(string path, string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", json);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogOnce(Logger.Level.WARN, "save-layouts|" + ex.GetType().Name,
                $"Could not save the layouts: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
