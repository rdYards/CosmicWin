using CosmicWin.Core;
using CosmicWin.Core.Configuration;
using CosmicWin.Core.Interop;
using Mods = CosmicWin.Core.Configuration.KeybindParser.Modifiers;

namespace CosmicWin.Core.Tests;

public class KeybindParserTests
{
    [Fact]
    public void Parses_modifiers_and_key()
    {
        var kb = KeybindParser.Parse("SUPER+SHIFT+LEFT");
        Assert.True(kb.Mods.HasFlag(Mods.Super));
        Assert.True(kb.Mods.HasFlag(Mods.Shift));
        Assert.False(kb.Mods.HasFlag(Mods.Ctrl));
        Assert.Equal(0x25, kb.VirtualKey); // VK_LEFT
    }

    [Fact]
    public void Garbage_does_not_parse()
    {
        Assert.Null(KeybindParser.TryParse("SUPER+NOT_A_KEY"));
        Assert.Null(KeybindParser.TryParse(""));
    }

    [Fact]
    public void Every_default_keybind_parses()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cosmicwin-test-{Guid.NewGuid():N}.toml");
        try
        {
            File.WriteAllText(path, DefaultConfig.Content);
            using var manager = new ConfigManager(path);
            var kb = manager.Load().Keybinds;

            foreach (var prop in kb.GetType().GetProperties().Where(p => p.PropertyType == typeof(string)))
            {
                var value = (string?)prop.GetValue(kb);
                if (string.IsNullOrWhiteSpace(value)) continue;
                Assert.True(KeybindParser.TryParse(value) != null, $"{prop.Name} = \"{value}\" does not parse");
            }
        }
        finally { File.Delete(path); }
    }
}

public class DefaultConfigTests
{
    [Fact]
    public void Default_config_does_not_enable_autostart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cosmicwin-test-{Guid.NewGuid():N}.toml");
        try
        {
            File.WriteAllText(path, DefaultConfig.Content);
            using var manager = new ConfigManager(path);
            Assert.False(manager.Load().General.Autostart);
        }
        finally { File.Delete(path); }
    }
}

public class SlimConfigTests
{
    [Theory]
    [InlineData("[top_bar")]
    [InlineData("[gaming]")]
    [InlineData("[touchpad]")]
    [InlineData("windows_keys_to_passthrough")]
    [InlineData("launch_explorer")]
    public void Default_config_has_no_removed_sections(string removed)
        => Assert.DoesNotContain(removed, DefaultConfig.Content);

    [Fact]
    public void No_windows_shortcut_is_blocked_by_default()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cosmicwin-test-{Guid.NewGuid():N}.toml");
        try
        {
            File.WriteAllText(path, DefaultConfig.Content);
            using var manager = new ConfigManager(path);
            Assert.Empty(manager.Load().WindowsKeysToSuppress.Keys);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Default_keybinds_do_not_collide_with_each_other()
    {
        var kb = new KeybindsConfig();
        var parsed = kb.GetType().GetProperties()
            .Where(p => p.PropertyType == typeof(string))
            .Select(p => (p.Name, Bind: KeybindParser.Parse((string)p.GetValue(kb)!)))
            .GroupBy(x => x.Bind)
            .Where(g => g.Count() > 1)
            .Select(g => string.Join(" = ", g.Select(x => x.Name)))
            .ToList();
        Assert.True(parsed.Count == 0, "Duplicate default keybinds: " + string.Join("; ", parsed));
    }
}

public class DiagnosticsExporterTests
{
    [Fact]
    public void Scrub_replaces_the_profile_path_and_old_style_window_titles()
    {
        const string profile = @"C:\Users\jane.doe";
        string log =
            "[2026-12-14 10:00:00.000] [INFO] Config loaded from: C:\\Users\\jane.doe\\AppData\\Roaming\\CosmicWin\\cosmicwin.toml\n" +
            "[2026-12-14 10:00:01.000] [DEBUG] New window managed: [657890] Payroll 2026 - Excel WS=0 Mon=1\n" +
            "[2026-12-14 10:00:02.000] [DEBUG] New window managed: [123] excel WS=-1 Mon=0\n";

        string scrubbed = DiagnosticsExporter.Scrub(log, profile);

        Assert.DoesNotContain("jane.doe", scrubbed);
        Assert.DoesNotContain("Payroll", scrubbed);
        Assert.Contains(@"%USERPROFILE%\AppData\Roaming\CosmicWin\cosmicwin.toml", scrubbed);
        Assert.Contains("[657890] <title removed> WS=0 Mon=1", scrubbed);
    }

    [Fact]
    public void Tail_keeps_the_end_and_starts_on_a_whole_line()
    {
        string text = string.Join("\n", Enumerable.Range(1, 100).Select(i => $"line {i:000}"));
        string tail = DiagnosticsExporter.Tail(text, 40);
        Assert.EndsWith("line 100", tail);
        Assert.StartsWith("[... earlier lines left out ...]\nline ", tail);
        Assert.Equal(text, DiagnosticsExporter.Tail(text, text.Length));
    }

    [Fact]
    public void Export_writes_a_zip_with_scrubbed_log_config_and_system_info()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"cosmicwin-diag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string log = Path.Combine(dir, "cosmicwin.log");
            string config = Path.Combine(dir, "cosmicwin.toml");
            File.WriteAllText(log, $"started in {dir}\\app\n");
            File.WriteAllText(config, "[layout]\ngaps_inner = 8\n");

            string zip = DiagnosticsExporter.Export(Path.Combine(dir, "out"), log, config,
                $"CosmicWin 2.0.0, folder {dir}", userProfile: dir, new DateTime(2026, 12, 14, 9, 30, 0));

            Assert.Equal("CosmicWin-diagnostics-20261214-093000.zip", Path.GetFileName(zip));
            using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
            string Read(string name)
            {
                using var reader = new StreamReader(archive.GetEntry(name)!.Open());
                return reader.ReadToEnd();
            }
            Assert.Equal(new[] { "README.txt", "cosmicwin.log", "cosmicwin.toml", "system.txt" },
                archive.Entries.Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal));
            Assert.Contains("started in %USERPROFILE%", Read("cosmicwin.log"));
            Assert.Contains("gaps_inner = 8", Read("cosmicwin.toml"));
            Assert.Equal("CosmicWin 2.0.0, folder %USERPROFILE%", Read("system.txt"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

public class ConfigEditorTests
{
    private const string Sample =
        "# my settings\n" +
        "[general]\n" +
        "workspace_count  = 3     # how many\n" +
        "\n" +
        "[layout]\n" +
        "  gaps_inner = 4 # px, see \"docs\"\n" +
        "gaps_outer   = 0\n" +
        "\n" +
        "[animations]\n" +
        "enabled = true            # Off by default\n" +
        "easing = \"ease # out\"   # a string with a hash\n" +
        "\n" +
        "[[launch]]\n" +
        "enabled = \"not this one\"\n";

    [Fact]
    public void Changes_only_the_value_and_keeps_indentation_spacing_and_comment()
    {
        var result = ConfigEditor.SetInt(Sample, "layout", "gaps_inner", 16);
        Assert.Equal(Sample.Replace("  gaps_inner = 4 # px", "  gaps_inner = 16 # px"), result);
    }

    [Fact]
    public void Only_touches_the_key_in_the_named_section()
    {
        var result = ConfigEditor.SetBool(Sample, "animations", "enabled", false);
        Assert.Contains("enabled = false            # Off by default", result);
        Assert.Contains("enabled = \"not this one\"", result);
    }

    [Fact]
    public void A_hash_inside_a_string_is_not_taken_for_a_comment()
    {
        var result = ConfigEditor.SetString(Sample, "animations", "easing", "linear");
        Assert.Contains("easing = \"linear\"   # a string with a hash", result);
    }

    [Fact]
    public void A_missing_key_is_added_under_its_section_and_a_missing_section_at_the_end()
    {
        var added = ConfigEditor.SetString(Sample, "general", "workspace_mode", "virtual");
        Assert.Contains("[general]\nworkspace_mode = \"virtual\"\nworkspace_count  = 3", added);

        var appended = ConfigEditor.SetInt("# only a comment\n", "layout", "gaps_inner", 8);
        Assert.Equal("# only a comment\n\n[layout]\ngaps_inner = 8\n", appended);
    }

    [Fact]
    public void Windows_line_endings_are_preserved()
    {
        var crlf = Sample.Replace("\n", "\r\n");
        var result = ConfigEditor.SetInt(crlf, "layout", "gaps_outer", 8);
        Assert.Equal(crlf.Replace("gaps_outer   = 0", "gaps_outer   = 8"), result);
    }

    [Fact]
    public void Editing_the_generated_default_file_round_trips_through_the_parser()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cosmicwin-test-{Guid.NewGuid():N}.toml");
        try
        {
            var text = DefaultConfig.Content;
            text = ConfigEditor.SetInt(text, "layout", "gaps_inner", 16);
            text = ConfigEditor.SetInt(text, "layout", "gaps_outer", 16);
            text = ConfigEditor.SetBool(text, "animations", "enabled", true);
            text = ConfigEditor.SetString(text, "general", "workspace_mode", "monitor_bound");
            File.WriteAllText(path, text);

            using var manager = new ConfigManager(path);
            var config = manager.Load();
            Assert.Null(manager.LoadError);
            Assert.Equal(16, config.Layout.GapsInner);
            Assert.Equal(16, config.Layout.GapsOuter);
            Assert.True(config.Animations.Enabled);
            Assert.Equal("monitor_bound", config.General.WorkspaceMode);
            // Nothing but those four lines changed.
            Assert.Equal(4, DefaultConfig.Content.Split('\n').Zip(text.Split('\n')).Count(p => p.First != p.Second));
        }
        finally { File.Delete(path); }
    }
}

public class OutOfTheBoxTests
{
    private static string TempConfig() =>
        Path.Combine(Path.GetTempPath(), $"cosmicwin-test-{Guid.NewGuid():N}.toml");

    [Fact]
    public void First_load_creates_the_file_and_reports_it()
    {
        var path = TempConfig();
        try
        {
            using var manager = new ConfigManager(path);
            manager.Load();
            Assert.True(manager.CreatedDefault);
            Assert.Null(manager.LoadError);
            Assert.True(File.Exists(path));

            manager.Load();
            Assert.False(manager.CreatedDefault);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_broken_config_is_reported_and_left_untouched()
    {
        var path = TempConfig();
        const string broken = "[general\nworkspace_count = = 3\n# my notes";
        try
        {
            File.WriteAllText(path, broken);
            using var manager = new ConfigManager(path);
            var config = manager.Load();

            Assert.NotNull(manager.LoadError);
            Assert.Equal(broken, File.ReadAllText(path));
            Assert.False(File.Exists(path + ".broken"));
            Assert.Equal(new KeybindsConfig().FocusLeft, config.Keybinds.FocusLeft); // defaults in use
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Defaults_suit_a_single_monitor_work_pc()
    {
        var path = TempConfig();
        try
        {
            File.WriteAllText(path, DefaultConfig.Content);
            using var manager = new ConfigManager(path);
            foreach (var config in new[] { new CosmicWinConfig(), manager.Load() })
            {
                Assert.Equal("virtual", config.General.WorkspaceMode); // SUPER+2 works with one monitor
                Assert.False(config.Animations.Enabled);
                Assert.False(config.General.Autostart);
            }
        }
        finally { File.Delete(path); }
    }
}

public class CosmicKeybindTests
{
    [Fact]
    public void Cosmic_tiling_keys_are_the_defaults_in_code_and_in_the_generated_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cosmicwin-test-{Guid.NewGuid():N}.toml");
        try
        {
            File.WriteAllText(path, DefaultConfig.Content);
            using var manager = new ConfigManager(path);
            foreach (var kb in new[] { new KeybindsConfig(), manager.Load().Keybinds })
            {
                Assert.Equal("SUPER+Y", kb.ToggleTiling);
                Assert.Equal("SUPER+O", kb.ToggleOrientation);
                Assert.Equal("SUPER+S", kb.ToggleStack);
                Assert.Equal("SUPER+X", kb.SwapWindow);
                Assert.Equal("SUPER+GRAVE", kb.ToggleSpecialWorkspace);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Punctuation_key_names_parse()
    {
        Assert.Equal(0xC0u, (uint)KeybindParser.Parse("SUPER+GRAVE").VirtualKey);
        Assert.NotNull(KeybindParser.TryParse("SUPER+SHIFT+MINUS"));
    }

    [Fact]
    public void No_default_keybind_uses_win_l_which_windows_reserves_for_locking()
    {
        var kb = new KeybindsConfig();
        var lockCombo = KeybindParser.Parse("SUPER+L");
        foreach (var prop in kb.GetType().GetProperties().Where(p => p.PropertyType == typeof(string)))
            Assert.NotEqual(lockCombo, KeybindParser.Parse((string)prop.GetValue(kb)!));
    }
}

public class IpcServerTests
{
    [Theory]
    [InlineData(null, "cosmicwin-ipc")]
    [InlineData("", "cosmicwin-ipc")]
    [InlineData("dev", "cosmicwin-ipc-dev")]
    [InlineData(@"..\evil/name", "cosmicwin-ipc-evilname")]
    [InlineData("///", "cosmicwin-ipc")]
    public void Instance_name_is_sanitised_into_the_pipe_name(string? instance, string expected)
        => Assert.Equal(expected, IpcServer.BuildPipeName(instance));
}

public class RectBridgeTests
{
    [Fact]
    public void Win32_and_layout_rects_convert_both_ways()
    {
        var native = new NativeMethods.RECT(1, 2, 30, 40);
        CosmicWin.Layout.Rect layout = native;
        NativeMethods.RECT back = layout;

        Assert.Equal(new CosmicWin.Layout.Rect(1, 2, 30, 40), layout);
        Assert.Equal((1, 2, 30, 40), (back.Left, back.Top, back.Right, back.Bottom));
    }
}
