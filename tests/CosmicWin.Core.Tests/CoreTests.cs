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

public class ThemeColorTests
{
    private static ThemeConfig Load(string toml)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cosmicwin-test-{Guid.NewGuid():N}.toml");
        try
        {
            File.WriteAllText(path, toml);
            using var manager = new ConfigManager(path);
            var theme = manager.Load().Theme;
            Assert.Null(manager.LoadError);
            return theme;
        }
        finally { File.Delete(path); }
    }

    public static TheoryData<string> FollowsWindows => new()
    {
        DefaultConfig.Content,
        "",
        "[theme]\nround_corners = true\n",
        // What every file generated up to 2.0.0 says.
        "[theme]\nborder_active = \"#f77a26\"\nborder_active_gradient = [\"#89b4fa\", \"#CBA6F7\"]\n",
    };

    [Theory]
    [MemberData(nameof(FollowsWindows))]
    public void Border_follows_windows_unless_a_colour_was_chosen(string toml)
    {
        var theme = Load(toml);
        Assert.Equal(ThemeConfig.Auto, theme.BorderActive);
        Assert.Empty(theme.BorderActiveGradient);
    }

    [Theory]
    [InlineData("#ff0000", new string[0])]
    [InlineData("#f77a26", new string[0])]
    [InlineData("#f77a26", new[] { "#111111", "#222222" })]
    [InlineData("#ff0000", new[] { "#89b4fa", "#cba6f7" })]
    public void Chosen_border_colours_are_kept(string active, string[] gradient)
    {
        var theme = Load($"[theme]\nborder_active = \"{active}\"\n" +
                         $"border_active_gradient = [{string.Join(", ", gradient.Select(g => $"\"{g}\""))}]\n");
        Assert.Equal(active, theme.BorderActive);
        Assert.Equal(gradient, theme.BorderActiveGradient);
    }

    [Fact]
    public void Registry_accent_is_read_as_abgr() =>
        Assert.Equal("#FF0078D4", OverlayTheme.FromAbgr(unchecked((int)0xFFD47800)).ToString());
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

    [Fact]
    public void Resize_is_a_hold_on_super_r_and_the_old_resize_keys_are_ignored()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cosmicwin-test-{Guid.NewGuid():N}.toml");
        try
        {
            // A file from before the change: the four old keys, none of the new ones.
            File.WriteAllText(path, "[keybinds]\nresize_left = \"SUPER+CTRL+LEFT\"\nresize_right = \"SUPER+CTRL+RIGHT\"\n");
            using var manager = new ConfigManager(path);
            var kb = manager.Load().Keybinds;
            Assert.Null(manager.LoadError);
            Assert.Equal("SUPER+R", kb.ResizeOutward);
            Assert.Equal("SUPER+SHIFT+R", kb.ResizeInward);

            File.WriteAllText(path, "[keybinds]\nresize_outward = \"SUPER+Z\"\nresize_inward = \"\"\n");
            kb = manager.Load().Keybinds;
            Assert.Equal("SUPER+Z", kb.ResizeOutward);
            Assert.Equal("", kb.ResizeInward);
        }
        finally { File.Delete(path); }
    }
}

public class VirtualDesktopTests
{
    private static readonly Guid A = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid B = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid C = new("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void Desktop_ids_are_read_sixteen_bytes_at_a_time()
    {
        var bytes = A.ToByteArray().Concat(B.ToByteArray()).ToArray();
        Assert.Equal(new[] { A, B }, CosmicWin.Core.Interop.VirtualDesktops.ParseIds(bytes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(17)]
    public void A_value_that_is_not_whole_ids_reads_as_no_desktops(int length)
        => Assert.Empty(CosmicWin.Core.Interop.VirtualDesktops.ParseIds(new byte[length]));

    [Fact]
    public void A_missing_value_reads_as_no_desktops()
        => Assert.Empty(CosmicWin.Core.Interop.VirtualDesktops.ParseIds(null));

    [Theory]
    [InlineData(0, 0, 0, 0)]   // already there
    [InlineData(0, 2, 2, 0)]   // two to the right
    [InlineData(2, 0, -2, 0)]  // two to the left
    [InlineData(1, 3, 0, 1)]   // one past the end: add one (adding switches to it)
    [InlineData(0, 5, 0, 3)]   // three past the end
    public void Route_steps_left_or_right_or_adds_desktops_at_the_end(int from, int target, int steps, int create)
    {
        var order = new[] { A, B, C };
        Assert.Equal((steps, create), CosmicWin.Core.Interop.VirtualDesktops.Route(order, order[from], target));
    }

    [Fact]
    public void Route_is_unknown_when_the_current_desktop_is_not_in_the_list()
    {
        Assert.Null(CosmicWin.Core.Interop.VirtualDesktops.Route(new[] { A, B }, C, 1));
        Assert.Null(CosmicWin.Core.Interop.VirtualDesktops.Route(new[] { A, B }, A, -1));
    }

    [Fact]
    public void With_no_list_the_session_counts_as_one_desktop()
    {
        var none = Array.Empty<Guid>();
        Assert.Equal((0, 0), CosmicWin.Core.Interop.VirtualDesktops.Route(none, Guid.Empty, 0));
        Assert.Equal((0, 2), CosmicWin.Core.Interop.VirtualDesktops.Route(none, Guid.Empty, 2));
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

/// <summary>One class, so these run one after another: they replace the process-wide logger.</summary>
public class LoggerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"cosmicwin-log-{Guid.NewGuid():N}");
    private readonly string _log;

    public LoggerTests()
    {
        Directory.CreateDirectory(_dir);
        _log = Path.Combine(_dir, "cosmicwin.log");
        Logger.Initialize(_log);
    }

    public void Dispose()
    {
        Logger.Instance.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string ReadLog()
    {
        using var stream = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void Exceptions_are_logged_with_type_hresult_and_inner_exceptions()
    {
        try { throw new InvalidOperationException("outer problem", new ArgumentException("inner cause")); }
        catch (Exception ex) { Logger.Instance.Error("Boom", ex); }

        string text = ReadLog();
        Assert.Contains("System.InvalidOperationException: outer problem", text);
        Assert.Contains("System.ArgumentException: inner cause", text);
        Assert.Contains("[0x80131509]", text);
    }

    [Fact]
    public void Lines_carry_level_and_thread()
    {
        Logger.Instance.Info("hello-thread-test");
        Assert.Matches(@"\[INFO\] \[t\d+\] hello-thread-test", ReadLog());
    }

    [Fact]
    public void A_repeating_message_is_written_once_a_minute_with_a_count()
    {
        for (int i = 0; i < 5; i++)
            Logger.Instance.LogOnce(Logger.Level.WARN, "repeat-test", "same-thing-again", nowTick: 1_000 + i);
        Logger.Instance.LogOnce(Logger.Level.WARN, "repeat-test", "same-thing-again", nowTick: 1_000 + 61_000);
        Logger.Instance.LogOnce(Logger.Level.WARN, "other-key", "same-thing-again-elsewhere", nowTick: 1_001);

        string text = ReadLog();
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, "same-thing-again(?!-)").Count);
        Assert.Contains("same-thing-again (and 4 more like it in the last minute)", text);
        Assert.Contains("same-thing-again-elsewhere", text);
    }

    [Fact]
    public void A_win32_failure_names_the_call_the_window_and_the_error()
    {
        Logger.Instance.Win32("SetWindowPos (test)", 5, (IntPtr)4242);
        string text = ReadLog();
        Assert.Contains("SetWindowPos (test) failed for [4242]: Win32 error 5, ", text);
        Assert.Contains("[WARN]", text);
    }

    [Fact]
    public void Another_process_can_append_to_the_log_while_it_is_open()
    {
        Logger.Instance.Info("line-one");
        using (var other = new FileStream(_log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        using (var writer = new StreamWriter(other))
            writer.WriteLine("from-another-process");
        Logger.Instance.Info("line-two");

        string text = ReadLog();
        Assert.True(text.IndexOf("line-one") < text.IndexOf("from-another-process"));
        Assert.True(text.IndexOf("from-another-process") < text.IndexOf("line-two"));
    }

    [Fact]
    public void A_log_file_that_cannot_be_opened_does_not_stop_the_program()
    {
        string locked = Path.Combine(_dir, "locked.log");
        using var hold = new FileStream(locked, FileMode.Create, FileAccess.Write, FileShare.None);
        Logger.Initialize(locked);
        Logger.Instance.Info("goes nowhere");
        Assert.False(Logger.Instance.IsWritable);
    }
}

public class SessionMarkerTests
{
    [Fact]
    public void A_marker_left_behind_reports_the_unclean_session_and_a_clean_end_clears_it()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"cosmicwin-marker-{Guid.NewGuid():N}");
        try
        {
            string marker = SessionMarker.PathFor(Path.Combine(dir, "cosmicwin.log"), "cosmicwin-ipc");
            Assert.Null(SessionMarker.Begin(marker, new DateTime(2026, 12, 14, 9, 0, 0)));
            Assert.StartsWith("started 2026-12-14 09:00:00", SessionMarker.Peek(marker));

            Assert.StartsWith("started 2026-12-14 09:00:00", SessionMarker.Begin(marker, new DateTime(2026, 12, 14, 10, 0, 0)));

            SessionMarker.End(marker);
            Assert.Null(SessionMarker.Peek(marker));
            Assert.Null(SessionMarker.Begin(marker, DateTime.Now));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }
}

public class SystemReportTests
{
    [Fact]
    public void Only_settings_that_differ_from_the_defaults_are_listed()
    {
        Assert.Contains("every setting is at its default", SystemReport.NonDefaultSettings(new CosmicWinConfig()));

        var changed = new CosmicWinConfig { Layout = new LayoutConfig { GapsInner = 3 } };
        string text = SystemReport.NonDefaultSettings(changed);
        Assert.Contains($"Layout.GapsInner = 3 (default {new LayoutConfig().GapsInner})", text);
        Assert.DoesNotContain("Keybinds", text);
        Assert.DoesNotContain("GapsOuter", text);
    }

    [Fact]
    public void Every_shortcut_is_listed_by_name()
    {
        string text = SystemReport.Keybinds(new KeybindsConfig());
        Assert.Contains("ToggleTiling = SUPER+Y", text);
        Assert.Contains("FocusLeft = SUPER+LEFT", text);
    }

    [Fact]
    public void Known_window_tools_are_recognised_by_process_name_only()
    {
        var found = SystemReport.ConflictsAmong(new[] { "explorer", "powertoys.fancyzones", "chrome", "AutoHotkey64" });
        Assert.Equal(new[] { "PowerToys.FancyZones", "AutoHotkey64" }, found);
        Assert.Empty(SystemReport.ConflictsAmong(new[] { "explorer", "notepad" }));
    }

    [Fact]
    public void The_window_table_names_program_and_class_but_never_the_title()
    {
        var window = new ManagedWindow
        {
            Handle = (IntPtr)77, Title = "Payroll 2026 - Excel", ProcessName = "excel", ClassName = "XLMAIN",
            MonitorIndex = 1, WorkspaceId = 2, IsFloating = true,
        };
        string text = SystemReport.WindowTable(new[] { window });
        Assert.Contains("[77] excel class=XLMAIN mon=1 ws=3 floating", text);
        Assert.DoesNotContain("Payroll", text);
        Assert.DoesNotContain("Payroll", window.ToString());
        Assert.Contains("(none)", SystemReport.WindowTable(Array.Empty<ManagedWindow>()));
    }

    [Theory]
    [InlineData("d.FocusLeft", "FocusLeft")]
    [InlineData("() => d.SwitchToWorkspace(0)", "SwitchToWorkspace(0)")]
    [InlineData("() => d.LaunchProgram(cmd, args)", "LaunchProgram(cmd, args)")]
    [InlineData("onPanic", "onPanic")]
    [InlineData(null, "(action)")]
    public void Action_names_in_the_log_are_short(string? expression, string expected) =>
        Assert.Equal(expected, KeyboardHook.ShortName(expression));
}

public class PolicyTests
{
    private static Func<string, object?> Values(params (string Name, object Value)[] values) =>
        name => values.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void Nothing_set_means_no_restrictions()
    {
        var policy = Policy.Read(Values(), Values());
        Assert.Equal(Policy.None, policy);
        Assert.Equal("none", policy.Describe());
    }

    [Fact]
    public void A_dword_of_one_in_either_hive_switches_a_restriction_on()
    {
        var policy = Policy.Read(Values(("DisableLaunch", 1)), Values(("DisableIpc", 1)));
        Assert.True(policy.DisableLaunch);
        Assert.True(policy.DisableIpc);
        Assert.False(policy.DisableAutostart);
        Assert.Equal("DisableLaunch, DisableIpc", policy.Describe());
    }

    [Fact]
    public void The_machine_value_wins_over_the_users()
    {
        Assert.False(Policy.Read(Values(("DisableLaunch", 0)), Values(("DisableLaunch", 1))).DisableLaunch);
        Assert.True(Policy.Read(Values(("DisableLaunch", 1)), Values(("DisableLaunch", 0))).DisableLaunch);
    }

    [Fact]
    public void A_value_that_is_not_a_dword_is_ignored()
    {
        Assert.False(Policy.Read(Values(("DisableLaunch", "1")), Values()).DisableLaunch);
        Assert.True(Policy.Read(Values(("DisableLaunch", "yes")), Values(("DisableLaunch", 1))).DisableLaunch);
    }

    [Fact]
    public void DisableConfigOverride_pins_the_config_file_to_appdata()
    {
        string previous = Environment.GetEnvironmentVariable("COSMICWIN_CONFIG") ?? "";
        string elsewhere = Path.Combine(Path.GetTempPath(), "cosmicwin-elsewhere.toml");
        Environment.SetEnvironmentVariable("COSMICWIN_CONFIG", elsewhere);
        try
        {
            Assert.Equal(elsewhere, ConfigManager.ResolveConfigPath(Policy.None));
            Assert.Equal(ConfigManager.GetDefaultConfigPath(),
                ConfigManager.ResolveConfigPath(Policy.None with { DisableConfigOverride = true }));
        }
        finally
        {
            Environment.SetEnvironmentVariable("COSMICWIN_CONFIG", previous.Length == 0 ? null : previous);
        }
    }
}

public class IpcCommandReadTests
{
    private static Task<string?> Read(byte[] bytes, int max = IpcServer.MaxCommandBytes) =>
        IpcServer.ReadCommandAsync(new MemoryStream(bytes), max, CancellationToken.None);

    [Fact]
    public async Task A_command_is_read_up_to_the_newline_without_the_byte_order_mark()
    {
        var bytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes("dispatch focus left\r\nignored")).ToArray();
        Assert.Equal("dispatch focus left", await Read(bytes));
    }

    [Fact]
    public async Task A_command_without_a_newline_is_taken_when_the_client_closes()
    {
        Assert.Equal("version", await Read(System.Text.Encoding.UTF8.GetBytes("version")));
    }

    [Fact]
    public async Task A_line_longer_than_the_limit_is_refused()
    {
        Assert.Null(await Read(System.Text.Encoding.UTF8.GetBytes(new string('x', 5000) + "\n")));
        Assert.Equal("abc", await Read(System.Text.Encoding.UTF8.GetBytes("abc\n"), max: 4));
    }

    [Fact]
    public async Task A_silent_client_is_given_up_on()
    {
        using var pipe = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => IpcServer.ReadCommandAsync(pipe, IpcServer.MaxCommandBytes, cts.Token));
    }
}

public class DiagnosticsExporterTests
{
    [Fact]
    public void Scrub_replaces_account_pc_and_domain_names_as_whole_words()
    {
        var words = DiagnosticsExporter.PrivateWords("jdoe", "DESKTOP-AB12", "CORP");
        string scrubbed = DiagnosticsExporter.Scrub(
            @"C:\Users\jdoe\x; user JDoe on DESKTOP-AB12 (CORP\jdoe); jdoe2 stays", @"C:\Users\jdoe", words);

        Assert.Equal(@"%USERPROFILE%\x; user <user> on <pc> (<domain>\<user>); jdoe2 stays", scrubbed);
    }

    [Fact]
    public void Scrub_keeps_current_window_lines_and_removes_titles_from_old_ones()
    {
        string scrubbed = DiagnosticsExporter.Scrub(
            "[123] chrome class=Chrome_WidgetWin_1 WS=0 Mon=1\n[9] Secret Title WS=0 Mon=0\n", null);
        Assert.Contains("[123] chrome class=Chrome_WidgetWin_1 WS=0 Mon=1", scrubbed);
        Assert.Contains("[9] <title removed> WS=0 Mon=0", scrubbed);
    }

    [Fact]
    public void Export_adds_extra_files_and_scrubs_them_too()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"cosmicwin-diag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string log = Path.Combine(dir, "cosmicwin.log");
            File.WriteAllText(log, "user jdoe pressed a key\n");
            string zip = DiagnosticsExporter.Export(Path.Combine(dir, "out"), log, Path.Combine(dir, "missing.toml"),
                "pc DESKTOP-AB12", userProfile: null, new DateTime(2026, 12, 14, 9, 30, 0),
                extraFiles: new Dictionary<string, string> { ["windows-events.txt"] = "crash seen by jdoe" },
                privateWords: DiagnosticsExporter.PrivateWords("jdoe", "DESKTOP-AB12", null));

            using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
            string Read(string name)
            {
                using var reader = new StreamReader(archive.GetEntry(name)!.Open());
                return reader.ReadToEnd();
            }
            Assert.Equal("crash seen by <user>", Read("windows-events.txt"));
            Assert.Equal("pc <pc>", Read("system.txt"));
            Assert.Contains("user <user> pressed a key", Read("cosmicwin.log"));
            Assert.Null(archive.GetEntry("cosmicwin.toml"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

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
    public void Launch_arguments_are_removed_from_the_config_copy_but_comments_and_other_keys_stay()
    {
        string toml =
            "[[launch]]\r\nshortcut = \"SUPER+B\"\r\ncommand  = \"tool.exe\"\r\n  args     = \"--token s3cret\"\r\n" +
            "# args     = \"-p PowerShell\"\nargs=\"x\"\n";

        string scrubbed = DiagnosticsExporter.ScrubLaunchArgs(toml);

        Assert.DoesNotContain("s3cret", scrubbed);
        Assert.Contains("command  = \"tool.exe\"\r\n  args     = \"<removed>\"\r\n", scrubbed);
        Assert.Contains("# args     = \"-p PowerShell\"\n", scrubbed);
        Assert.EndsWith("args=\"<removed>\"\n", scrubbed);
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
