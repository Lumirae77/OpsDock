using OpsDock.App.Services;

namespace OpsDock.App.Tests;

public sealed class IndependentWaveTests
{
    [Fact]
    public void TheTwoWavesDoNotUseTheSameTimingOrDirection()
    {
        var lower = ConsumerMotion.HomeTiming(14.3, false);
        var upper = ConsumerMotion.HomeTiming(24.1, true);
        Assert.NotEqual(lower.Shape, upper.Shape);
        Assert.NotEqual(lower.Drift, upper.Drift);
        Assert.NotEqual(lower.Glint, upper.Glint);
        Assert.NotEqual(lower.Brightness, upper.Brightness);
        Assert.NotEqual(lower.Direction, upper.Direction);
        Assert.NotEqual(lower.Shape, lower.Glint);
        Assert.NotEqual(upper.Shape, upper.Glint);
    }
}