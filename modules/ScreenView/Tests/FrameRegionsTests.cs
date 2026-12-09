using OpsDock.ScreenView;

namespace ScreenView.Tests;

public class FrameRegionsTests
{
    [Fact]
    public void IdenticalPixelsProduceNoRegion()
    {
        var before = new byte[8 * 5 * 4];
        Assert.Null(FrameRegions.DetectChanges(before, 8, 5, before.ToArray(), 8, 5));
    }

    [Fact]
    public void ChangesProduceSmallestEnclosingRectangle()
    {
        var before = new byte[8 * 5 * 4];
        var after = before.ToArray();
        after[(3 + 1 * 8) * 4] = 4;
        after[(6 + 4 * 8) * 4 + 2] = 9;
        Assert.Equal(new PixelRegion(3, 1, 4, 4), FrameRegions.DetectChanges(before, 8, 5, after, 8, 5));
    }

    [Fact]
    public void ResizingToTheSamePixelCountStillNeedsAFullFrame()
    {
        var bytes = new byte[24];
        Assert.Equal(new PixelRegion(0, 0, 3, 2), FrameRegions.DetectChanges(bytes, 2, 3, bytes, 3, 2));
        Assert.Throws<ArgumentException>(() => FrameRegions.DetectChanges(bytes, 3, 2, bytes, 4, 2));
    }

    private static FramePlacement TestPlacement() => new(Guid.NewGuid(), 7, (nint)77, 123, 12345,
        "DISPLAY2", 120, -1600, -70, 700, 500);

    [Fact]
    public void UnscaledCropMapsOnANegativeOriginMonitor()
    {
        var p = TestPlacement();
        Assert.True(FrameRegions.TryMapUnscaledCrop(p, p, new(80, 90, 60, 40), 50, 30, out var x, out var y));
        Assert.Equal((-1470, 50), (x, y));
    }

    [Fact]
    public void MovedWindowChangedFrameChangedDpiOrOtherWindowAreRejected()
    {
        var p = TestPlacement();
        FramePlacement[] changed = [p with { Left = 1 }, p with { FrameVersion = 8 }, p with { Dpi = 96 },
            p with { Window = (nint)78 }, p with { ProcessBirth = 999 }, p with { Session = Guid.NewGuid() }];
        foreach (var other in changed)
            Assert.False(FrameRegions.TryMapUnscaledCrop(p, other, new(0, 0, 10, 10), 1, 1, out _, out _));
    }

    [Fact]
    public void InvalidCoordinatesAndOverflowAreRejected()
    {
        var p = TestPlacement();
        Assert.False(FrameRegions.TryMapUnscaledCrop(p, p, new(699, 0, 2, 2), 0, 0, out _, out _));
        Assert.False(FrameRegions.TryMapUnscaledCrop(p, p, new(0, 0, 2, 2), 2, 0, out _, out _));
        var overflow = p with { Left = int.MaxValue };
        Assert.False(FrameRegions.TryMapUnscaledCrop(overflow, overflow, new(0, 0, 2, 2), 1, 0, out _, out _));
    }
}
