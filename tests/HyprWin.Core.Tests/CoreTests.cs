using HyprWin.Core;
using HyprWin.Core.Configuration;
using HyprWin.Core.Interop;
using Mods = HyprWin.Core.Configuration.KeybindParser.Modifiers;

namespace HyprWin.Core.Tests;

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
        var path = Path.Combine(Path.GetTempPath(), $"hyprwin-test-{Guid.NewGuid():N}.toml");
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
        var path = Path.Combine(Path.GetTempPath(), $"hyprwin-test-{Guid.NewGuid():N}.toml");
        try
        {
            File.WriteAllText(path, DefaultConfig.Content);
            using var manager = new ConfigManager(path);
            Assert.False(manager.Load().General.Autostart);
        }
        finally { File.Delete(path); }
    }
}

public class IpcServerTests
{
    [Theory]
    [InlineData(null, "hyprwin-ipc")]
    [InlineData("", "hyprwin-ipc")]
    [InlineData("dev", "hyprwin-ipc-dev")]
    [InlineData(@"..\evil/name", "hyprwin-ipc-evilname")]
    [InlineData("///", "hyprwin-ipc")]
    public void Instance_name_is_sanitised_into_the_pipe_name(string? instance, string expected)
        => Assert.Equal(expected, IpcServer.BuildPipeName(instance));
}

public class RectBridgeTests
{
    [Fact]
    public void Win32_and_layout_rects_convert_both_ways()
    {
        var native = new NativeMethods.RECT(1, 2, 30, 40);
        HyprWin.Layout.Rect layout = native;
        NativeMethods.RECT back = layout;

        Assert.Equal(new HyprWin.Layout.Rect(1, 2, 30, 40), layout);
        Assert.Equal((1, 2, 30, 40), (back.Left, back.Top, back.Right, back.Bottom));
    }
}
