using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace CosmicWin.Core;

/// <summary>
/// Builds one zip with what is needed to look into a bug report: the recent log, the
/// config file and a short description of the system. Everything is read from CosmicWin's
/// own files, written to a folder the user chooses, and sent nowhere.
/// The user's profile path (which contains the account name) is replaced in all text.
/// </summary>
public static class DiagnosticsExporter
{
    /// <summary>How much of the end of each log file is included.</summary>
    public const int MaxLogBytes = 1024 * 1024;

    // Log lines written by versions that still put window captions after the handle:
    //   "[1234567] Some Title WS=0 Mon=1"
    private static readonly Regex LegacyTitle = new(@"\[(?<hwnd>\d+)\] .*? (?=WS=-?\d+ Mon=\d+)", RegexOptions.Compiled);

    /// <summary>
    /// Remove personal details from text: the profile path becomes %USERPROFILE%, and
    /// window captions in old-style log lines become a placeholder.
    /// </summary>
    public static string Scrub(string text, string? userProfile)
    {
        if (!string.IsNullOrEmpty(userProfile))
        {
            text = text.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            // The same path as it appears inside TOML or JSON strings.
            text = text.Replace(userProfile.Replace("\\", "\\\\"), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }
        return LegacyTitle.Replace(text, m => $"[{m.Groups["hwnd"].Value}] <title removed> ");
    }

    /// <summary>The last <paramref name="maxBytes"/> of a text, starting at a line boundary.</summary>
    public static string Tail(string text, int maxBytes)
    {
        if (text.Length <= maxBytes) return text;
        int start = text.Length - maxBytes;
        int newline = text.IndexOf('\n', start);
        return "[... earlier lines left out ...]\n" + text[(newline >= 0 ? newline + 1 : start)..];
    }

    /// <summary>
    /// Write the zip and return its path.
    /// </summary>
    /// <param name="destinationFolder">Where to put the zip (for example the Desktop).</param>
    /// <param name="logPath">Current log file; its rotated predecessor is included when present.</param>
    /// <param name="configPath">The config file in use.</param>
    /// <param name="systemInfo">Free-form description of version, Windows and monitors.</param>
    /// <param name="userProfile">Profile path to scrub from all text.</param>
    public static string Export(string destinationFolder, string logPath, string configPath,
        string systemInfo, string? userProfile, DateTime now)
    {
        Directory.CreateDirectory(destinationFolder);
        string zipPath = Path.Combine(destinationFolder, $"CosmicWin-diagnostics-{now:yyyyMMdd-HHmmss}.zip");

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        Add(zip, "README.txt",
            "CosmicWin diagnostics\r\n\r\n" +
            "system.txt      version, Windows and monitor layout\r\n" +
            "cosmicwin.toml  the config file in use\r\n" +
            "cosmicwin.log   the most recent log lines (and cosmicwin.log.1, the file before it)\r\n\r\n" +
            "Your user-profile path has been replaced by %USERPROFILE%. Logs name programs by\r\n" +
            "process name and do not contain window titles. The config file is included as you\r\n" +
            "wrote it: have a look before sharing if you put anything private in it.\r\n");

        Add(zip, "system.txt", Scrub(systemInfo, userProfile));
        AddFile(zip, "cosmicwin.toml", configPath, userProfile, int.MaxValue);
        AddFile(zip, "cosmicwin.log", logPath, userProfile, MaxLogBytes);
        AddFile(zip, "cosmicwin.log.1", Logger.PreviousLogPath(logPath), userProfile, MaxLogBytes);

        return zipPath;
    }

    private static void AddFile(ZipArchive zip, string name, string path, string? userProfile, int maxBytes)
    {
        if (!File.Exists(path)) return;
        string text;
        try
        {
            // The log is open for writing by this process: share it rather than fail.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            text = reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            text = $"(could not read {name}: {ex.Message})";
        }
        Add(zip, name, Scrub(Tail(text, maxBytes), userProfile));
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
