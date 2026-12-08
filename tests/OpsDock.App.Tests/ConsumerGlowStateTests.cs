using System.Windows;
using OpsDock.App.Services;

namespace OpsDock.App.Tests;

public sealed class ConsumerGlowStateTests
{
    [Fact]
    public void ExitFadesAtDisplayedPositionAndStops()
    {
        var glow = new ConsumerGlowState();
        glow.MoveTo(new Point(130, 120));
        Assert.True(glow.Advance(16));
        glow.MoveTo(new Point(265, 150));
        glow.Advance(16);
        var shown = glow.Position;
        double alpha = glow.Opacity;
        glow.Leave();
        Assert.True(glow.Advance(16));
        Assert.Equal(shown, glow.Position);
        Assert.InRange(glow.Opacity, 0, alpha - .0001);
        for (int i = 0; i < 36; i++) glow.Advance(16);
        Assert.False(glow.Advance(16));
        Assert.Equal(0, glow.Opacity);
        Assert.Equal(shown, glow.Position);
    }

    [Fact]
    public void ReentryAppearsAtNewPointerWithoutJumpingFromAHomePoint()
    {
        var glow = new ConsumerGlowState();
        glow.MoveTo(new Point(44, 80));
        glow.Advance(16);
        glow.Leave();
        for (int i = 0; i < 36; i++) glow.Advance(16);
        glow.MoveTo(new Point(303, 92));
        Assert.Equal(new Point(303, 92), glow.Position);
        Assert.Equal(0, glow.Opacity);
        glow.Advance(16);
        Assert.InRange(glow.Opacity, .001, .015);
        for (int i = 0; i < 9; i++) glow.Advance(16);
        Assert.InRange(glow.Opacity, .43, .50);
        for (int i = 0; i < 11; i++) glow.Advance(16);
        Assert.Equal(1, glow.Opacity);
    }
}