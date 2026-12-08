using OpsDock.App.Services;

namespace OpsDock.App.Tests;

public sealed class ConsumerAmbientCycleTests
{
    [Theory]
    [InlineData(.15)]
    [InlineData(.61)]
    [InlineData(-.45)]
    public void RepeatedWaveMatchesPositionAndSlopeAcrossTheJoin(double shift)
    {
        const double tick = 1e-6;
        double Sample(double t) => ConsumerMotion.Wave(t, shift, .22);
        Assert.Equal(Sample(0), Sample(1), precision: 12);
        Assert.InRange(Math.Abs((Sample(0) - Sample(1 - tick)) / tick - (Sample(tick) - Sample(0)) / tick), 0, .001);
    }
}