using OpsDock.App;
using OpsDock.ScreenView.Capture;

namespace OpsDock.App.Tests;

public sealed class BoundPointerSessionGrantTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SeparateOptInsAndIdentity(bool click, bool scroll)
    {
        var window = new BoundWindowIdentity((nint)1, 21, 1000);
        using var stop = new CancellationTokenSource();
        var grants = new BoundPointerSessionGrants(window, click, scroll, stop.Token, TimeProvider.System);
        Assert.Equal(click, grants.ForWheel(0)?.Allows(window) == true);
        Assert.Equal(scroll, grants.ForWheel(-3)?.Allows(window) == true);
        Assert.Equal(scroll, grants.ForWheel(3)?.Allows(window) == true);
        Assert.False(grants.ForWheel(1)?.Allows(window with { StartTimeUtcTicks = 2000 }) == true);
        stop.Cancel();
        Assert.False(grants.ForWheel(0)?.Allows(window) == true);
        Assert.False(grants.ForWheel(1)?.Allows(window) == true);
    }
}