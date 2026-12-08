using OpsDock.App.Services;

namespace OpsDock.App.Tests;

public sealed class ConsumerSmoothScrollTests
{
    [Fact]
    public void RepeatedNotchesAccumulateAndClamp()
    {
        var x = ConsumerSmoothScroll.WheelTarget(0, 80, 200, 3, -120);
        Assert.Equal(48, x);
        Assert.Equal(80, ConsumerSmoothScroll.WheelTarget(x, 80, 200, 3, -120));
        Assert.Equal(0, ConsumerSmoothScroll.WheelTarget(x, 80, 200, 3, 240));
        Assert.Equal(172, ConsumerSmoothScroll.WheelTarget(0, 600, 200, -1, -120));
    }

    [Fact]
    public void WheelMotionApproachesItsTargetWithoutJumpingOrOvershooting()
    {
        double offset = 0, velocity = 0;
        var first = ConsumerSmoothScroll.SpringStep(offset, velocity, 48, 16);
        Assert.InRange(first.Offset, 1, 5);
        for (int i = 0; i < 36; i++)
        {
            var next = ConsumerSmoothScroll.SpringStep(offset, velocity, 48, 16);
            Assert.InRange(next.Offset, offset, 48);
            (offset, velocity) = next;
        }
        Assert.Equal(48, offset);
        Assert.Equal(0, velocity);
    }
}