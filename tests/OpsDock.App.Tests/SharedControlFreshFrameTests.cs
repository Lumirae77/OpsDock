using Xunit;
using OpsDock.ScreenView;

namespace OpsDock.App.Tests;

public sealed class SharedControlFreshFrameTests
{
    [Fact]
    public void FreshControlFrameCanBePublishedOnceWithoutRestartingShare()
    {
        using var session = new ViewSession(TimeSpan.FromSeconds(15));
        Assert.True(session.Publish(1, 1, new byte[4]));
        Assert.False(session.Publish(1, 1, new byte[4]));
        long before = 0, after = 0;
        session.WithLatest((version, _, _, _) => before = version);
        Assert.True(session.Publish(1, 1, new byte[4], refreshFullFrame: true));
        session.WithLatest((version, _, _, _) => after = version);
        Assert.Equal(before + 1, after);
        Assert.False(session.Publish(1, 1, new byte[4]));
        session.Stop("user");
        Assert.False(session.Publish(1, 1, new byte[4], refreshFullFrame: true));
    }
}
