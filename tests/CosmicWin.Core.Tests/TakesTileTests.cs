using CosmicWin.Core;

namespace CosmicWin.Core.Tests;

public class TakesTileTests
{
    [Theory]
    [InlineData(true, false, false, false, true)]
    [InlineData(false, false, false, false, false)] // closed to the tray
    [InlineData(false, true, false, false, false)]  // minimized to the tray
    [InlineData(true, true, false, false, false)]
    [InlineData(true, false, true, false, false)]
    [InlineData(true, false, false, true, false)]
    public void Only_windows_in_view_take_a_tile(bool visible, bool minimized, bool floating, bool fullscreen, bool expected)
        => Assert.Equal(expected, TilingEngine.TakesTile(
            new ManagedWindow { IsMinimized = minimized, IsFloating = floating, IsFullscreen = fullscreen }, visible));
}
