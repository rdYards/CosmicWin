using CosmicWin.Core;

namespace CosmicWin.Core.Tests;

public class FullscreenLayerTests
{
    [Theory]
    [InlineData(true, true, true)]    // in use
    [InlineData(false, true, false)]  // another window here has focus: it must be able to come in front
    [InlineData(false, false, true)]  // working on the other monitor: keep covering this taskbar
    public void Fullscreen_stays_on_top_only_while_in_nobodys_way(bool hasFocus, bool sameMonitor, bool expected)
        => Assert.Equal(expected, WindowDispatcher.FullscreenStaysOnTop(hasFocus, sameMonitor));
}
