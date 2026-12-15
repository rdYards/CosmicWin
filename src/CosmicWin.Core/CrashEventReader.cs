using System.Diagnostics.Eventing.Reader;
using System.Text;

namespace CosmicWin.Core;

/// <summary>
/// Reads Windows' own record of this program crashing. A hard crash (a native fault, a
/// stack overflow) kills the process before anything reaches CosmicWin's log; Windows still
/// writes an entry to the Application event log, which any user may read. Only entries that
/// name this executable are returned; nothing else in the event log is looked at.
/// </summary>
public static class CrashEventReader
{
    private const string Query =
        "*[System[(Provider[@Name='.NET Runtime'] or Provider[@Name='Application Error'] or " +
        "Provider[@Name='Windows Error Reporting'] or Provider[@Name='Application Hang']) and " +
        "TimeCreated[timediff(@SystemTime) <= 1209600000]]]"; // last 14 days

    public static string RecentCrashes(string executableName = "CosmicWin", int max = 20, int scanLimit = 400)
    {
        var sb = new StringBuilder();
        try
        {
            var query = new EventLogQuery("Application", PathType.LogName, Query) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            int found = 0;
            for (int scanned = 0; scanned < scanLimit && found < max; scanned++)
            {
                using var record = reader.ReadEvent();
                if (record == null) break;

                string text;
                try { text = record.FormatDescription() ?? ""; }
                catch { text = ""; }
                if (text.Length == 0)
                    text = string.Join(" | ", record.Properties.Select(p => p.Value?.ToString() ?? ""));
                if (!text.Contains(executableName, StringComparison.OrdinalIgnoreCase)) continue;

                found++;
                sb.AppendLine($"--- {record.TimeCreated:yyyy-MM-dd HH:mm:ss}  {record.ProviderName}  event {record.Id}");
                sb.AppendLine(text.Trim());
                sb.AppendLine();
            }
            if (found == 0)
                sb.AppendLine($"Windows recorded no crash or hang of {executableName} in the last 14 days.");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"(could not read the Application event log: {ex.GetType().Name}: {ex.Message})");
        }
        return sb.ToString();
    }
}
