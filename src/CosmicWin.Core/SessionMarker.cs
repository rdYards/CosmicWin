using System.IO;

namespace CosmicWin.Core;

/// <summary>
/// A small file that exists only while CosmicWin runs. Finding it at startup means the
/// previous session ended without its normal shutdown (a crash, a kill from Task Manager,
/// a power cut), which is exactly when the log has no closing lines to say so.
/// </summary>
public static class SessionMarker
{
    public static string PathFor(string logPath, string instanceName) =>
        Path.Combine(Path.GetDirectoryName(logPath)!, $"running-{instanceName}.txt");

    /// <summary>
    /// Start a session. Returns what the leftover marker of an unclean previous session
    /// said (when it started), or null when the previous session ended normally.
    /// </summary>
    public static string? Begin(string markerPath, DateTime now)
    {
        string? previous = null;
        try
        {
            if (File.Exists(markerPath))
            {
                previous = File.ReadAllText(markerPath).Trim();
                if (previous.Length == 0) previous = "at an unknown time";
            }
            Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
            File.WriteAllText(markerPath, $"started {now:yyyy-MM-dd HH:mm:ss}, process {Environment.ProcessId}");
        }
        catch (Exception ex)
        {
            Logger.Instance.Warn($"Could not write the session marker: {ex.Message}");
        }
        return previous;
    }

    /// <summary>End a session normally.</summary>
    public static void End(string markerPath)
    {
        try { File.Delete(markerPath); }
        catch (Exception ex) { Logger.Instance.Warn($"Could not remove the session marker: {ex.Message}"); }
    }

    /// <summary>What a leftover marker says, without changing anything (for an export while not running).</summary>
    public static string? Peek(string markerPath)
    {
        try { return File.Exists(markerPath) ? File.ReadAllText(markerPath).Trim() : null; }
        catch { return null; }
    }
}
