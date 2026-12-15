using System.Text.RegularExpressions;

namespace CosmicWin.Core.Configuration;

/// <summary>
/// Changes single values in the text of a config file and leaves everything else exactly
/// as the user wrote it: comments, spacing, order and line endings. Used by the tray
/// menu's quick settings, so that a click never rewrites a hand-edited file.
/// Pure text in, text out; no file access.
/// </summary>
public static class ConfigEditor
{
    // key = value   # comment      (value: "string", 'string', or anything up to a #)
    private static readonly Regex Assignment = new(
        @"^(?<lead>\s*)(?<key>[A-Za-z0-9_\-]+)(?<eq>\s*=\s*)(?<value>""(?:[^""\\]|\\.)*""|'[^']*'|[^#]*?)(?<tail>\s*(?:#.*)?)$",
        RegexOptions.Compiled);

    private static readonly Regex TableHeader = new(@"^\s*\[\s*(?<name>[^\[\]]+?)\s*\]\s*(?:#.*)?$", RegexOptions.Compiled);
    private static readonly Regex ArrayTableHeader = new(@"^\s*\[\[.*\]\]\s*(?:#.*)?$", RegexOptions.Compiled);

    public static string SetBool(string toml, string section, string key, bool value) =>
        SetRaw(toml, section, key, value ? "true" : "false");

    public static string SetInt(string toml, string section, string key, int value) =>
        SetRaw(toml, section, key, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static string SetString(string toml, string section, string key, string value) =>
        SetRaw(toml, section, key, "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");

    /// <summary>
    /// Set <c>key</c> in <c>[section]</c> to an already formatted TOML value. The key's own
    /// line keeps its indentation and trailing comment. A missing key is added right under
    /// the section header; a missing section is added at the end of the file.
    /// </summary>
    public static string SetRaw(string toml, string section, string key, string rawValue)
    {
        string newline = toml.Contains("\r\n") ? "\r\n" : "\n";
        var lines = toml.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

        int header = -1;          // line of [section]
        bool inSection = false;

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];

            if (ArrayTableHeader.IsMatch(line))
            {
                inSection = false;
                continue;
            }

            var table = TableHeader.Match(line);
            if (table.Success)
            {
                inSection = table.Groups["name"].Value == section;
                if (inSection && header < 0) header = i;
                continue;
            }

            if (!inSection) continue;

            var m = Assignment.Match(line);
            if (!m.Success || m.Groups["key"].Value != key) continue;

            lines[i] = m.Groups["lead"].Value + key + m.Groups["eq"].Value + rawValue + m.Groups["tail"].Value;
            return string.Join(newline, lines);
        }

        if (header >= 0)
        {
            lines.Insert(header + 1, $"{key} = {rawValue}");
            return string.Join(newline, lines);
        }

        // No such section yet: append it, separated by one blank line.
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count > 0) lines.Add("");
        lines.Add($"[{section}]");
        lines.Add($"{key} = {rawValue}");
        lines.Add("");
        return string.Join(newline, lines);
    }
}
