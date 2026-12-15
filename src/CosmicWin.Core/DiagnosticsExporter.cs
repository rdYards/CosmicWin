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
    // Current lines read "[1234567] process class=Name WS=0 Mon=1" and are left as they are.
    private static readonly Regex LegacyTitle = new(@"\[(?<hwnd>\d+)\] (?!\S+ class=).*? (?=WS=-?\d+ Mon=\d+)", RegexOptions.Compiled);

    /// <summary>
    /// Remove personal details from text: the profile path becomes %USERPROFILE%, and
    /// window captions in old-style log lines become a placeholder.
    /// </summary>
    /// <param name="privateWords">
    /// Whole words to replace wherever they stand, with their placeholder: the account name,
    /// the PC name, the domain. Words shorter than three letters are ignored.
    /// </param>
    public static string Scrub(string text, string? userProfile, IReadOnlyDictionary<string, string>? privateWords = null)
    {
        text = ScrubPaths(text, userProfile);
        if (privateWords != null)
        {
            foreach (var (word, placeholder) in privateWords.OrderByDescending(w => w.Key.Length))
            {
                if (string.IsNullOrWhiteSpace(word) || word.Length < 3) continue;
                text = Regex.Replace(text, $@"(?<![\w]){Regex.Escape(word)}(?![\w])", placeholder.Replace("$", "$$"),
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
        }
        return text;
    }

    /// <summary>The words that identify the person and the PC, with what replaces them.</summary>
    public static Dictionary<string, string> PrivateWords(string? userName, string? machineName, string? domainName)
    {
        var words = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(userName)) words[userName] = "<user>";
        if (!string.IsNullOrWhiteSpace(machineName)) words[machineName] = "<pc>";
        if (!string.IsNullOrWhiteSpace(domainName) && !words.ContainsKey(domainName)) words[domainName] = "<domain>";
        return words;
    }

    // An uncommented `args = ...` line of a [[launch]] entry in the config file.
    private static readonly Regex LaunchArgs = new(@"^(?<lead>[ \t]*args[ \t]*=[ \t]*)[^\r\n]*", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>
    /// Blank the arguments of [[launch]] entries in config text. They are the one place in
    /// the file where a password, token or internal server name is likely to end up.
    /// </summary>
    public static string ScrubLaunchArgs(string configText) =>
        LaunchArgs.Replace(configText, m => m.Groups["lead"].Value + "\"<removed>\"");

    private static string ScrubPaths(string text, string? userProfile)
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
    /// <param name="extraFiles">More text files for the zip, by name (for example windows-events.txt).</param>
    /// <param name="privateWords">See <see cref="Scrub"/>.</param>
    public static string Export(string destinationFolder, string logPath, string configPath,
        string systemInfo, string? userProfile, DateTime now,
        IReadOnlyDictionary<string, string>? extraFiles = null,
        IReadOnlyDictionary<string, string>? privateWords = null)
    {
        Directory.CreateDirectory(destinationFolder);
        string zipPath = Path.Combine(destinationFolder, $"CosmicWin-diagnostics-{now:yyyyMMdd-HHmmss}.zip");

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        Add(zip, "README.txt",
            "CosmicWin diagnostics\r\n\r\n" +
            "system.txt      version, Windows, monitors, open windows (program names only), settings\r\n" +
            "windows-events.txt  what Windows recorded if CosmicWin itself crashed (when included)\r\n" +
            "cosmicwin.toml  the config file in use\r\n" +
            "cosmicwin.log   the most recent log lines (and cosmicwin.log.1, the file before it)\r\n\r\n" +
            "Your user-profile path has been replaced by %USERPROFILE%, and your account name and\r\n" +
            "PC name by <user> and <pc>. Logs name programs by process name and do not contain\r\n" +
            "window titles. The config file is included as you wrote it, except that the\r\n" +
            "arguments of [[launch]] entries are removed: have a look before sharing if you put\r\n" +
            "anything private in it.\r\n");

        Add(zip, "system.txt", Scrub(systemInfo, userProfile, privateWords));
        AddFile(zip, "cosmicwin.toml", configPath, userProfile, privateWords, int.MaxValue, ScrubLaunchArgs);
        AddFile(zip, "cosmicwin.log", logPath, userProfile, privateWords, MaxLogBytes);
        AddFile(zip, "cosmicwin.log.1", Logger.PreviousLogPath(logPath), userProfile, privateWords, MaxLogBytes);
        if (extraFiles != null)
            foreach (var (name, content) in extraFiles)
                Add(zip, name, Scrub(content, userProfile, privateWords));

        return zipPath;
    }

    private static void AddFile(ZipArchive zip, string name, string path, string? userProfile,
        IReadOnlyDictionary<string, string>? privateWords, int maxBytes, Func<string, string>? alsoScrub = null)
    {
        if (!File.Exists(path)) return;
        string text;
        try
        {
            // The log is open for writing by this process: share it rather than fail.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            text = reader.ReadToEnd();
            if (alsoScrub != null) text = alsoScrub(text);
        }
        catch (Exception ex)
        {
            text = $"(could not read {name}: {ex.Message})";
        }
        Add(zip, name, Scrub(Tail(text, maxBytes), userProfile, privateWords));
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
