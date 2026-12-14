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
