using OpsDock.App;
using OpsDock.ScreenView.Capture;

namespace OpsDock.App.Tests;

public sealed class BoundClickSessionGrantTests
{
    private static readonly BoundWindowIdentity Window = new((nint)1, 21, 1000);

    [Fact]
    public void ScopeIsExplicitAndCanBeRevoked()
    {
        Assert.False(new BoundClickSessionGrant(Window, false, default, TimeProvider.System).Allows(Window));
        var permitted = new BoundClickSessionGrant(Window, true, default, TimeProvider.System);
        Assert.True(permitted.Allows(Window));
        Assert.False(permitted.Allows(Window with { Handle = (nint)2 }));
        Assert.False(permitted.Allows(Window with { StartTimeUtcTicks = 2000 }));
        permitted.Revoke();
        Assert.False(permitted.Allows(Window));
    }

    [Fact]
    public void StopAndExpiryCannotBeReused()
    {
        using var stop = new CancellationTokenSource();
        var stopped = new BoundClickSessionGrant(Window, true, stop.Token, TimeProvider.System);
        stop.Cancel();
        Assert.False(stopped.Allows(Window));
        var clock = new Clock();
        var expiring = new BoundClickSessionGrant(Window, true, default, clock);
        clock.Tick = (long)TimeSpan.FromMinutes(9).TotalSeconds;
        Assert.True(expiring.Allows(Window));
        clock.Tick += 60;
        Assert.False(expiring.Allows(Window));
    }

    private sealed class Clock : TimeProvider
    {
        public long Tick { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Tick;
    }
}