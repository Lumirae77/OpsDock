using System.Runtime.InteropServices;

namespace OpsDock.ScreenView;

public readonly record struct PixelRegion(int X, int Y, int Width, int Height)
{
    internal bool Fits(int frameWidth, int frameHeight) =>
        X >= 0 && Y >= 0 && Width > 0 && Height > 0 &&
        (long)X + Width <= frameWidth && (long)Y + Height <= frameHeight;
}

// These are physical screen pixels, not WPF units. Bounds describe the exact captured pixels,
// not any approximate or title-matched window rectangle.
public readonly record struct FramePlacement(Guid Session, long FrameVersion, nint Window, int ProcessId,
    long ProcessBirth, string Monitor, uint Dpi, int Left, int Top, int Width, int Height);

public static class FrameRegions
{
    // Null means identical. A shape change requires a full overview rather than a relative crop.
    public static PixelRegion? DetectChanges(ReadOnlySpan<byte> before, int beforeWidth, int beforeHeight,
        ReadOnlySpan<byte> after, int width, int height)
    {
        Validate(before, beforeWidth, beforeHeight);
        Validate(after, width, height);
        if (beforeWidth != width || beforeHeight != height) return new(0, 0, width, height);
        var a = MemoryMarshal.Cast<byte, uint>(before);
        var b = MemoryMarshal.Cast<byte, uint>(after);
        int left = width, right = -1, top = height, bottom = -1;
        for (int y = 0; y < height; y++)
        {
            var oldRow = a.Slice(y * width, width);
            var newRow = b.Slice(y * width, width);
            if (oldRow.SequenceEqual(newRow)) continue;
            int lo = 0, hi = width - 1;
            while (oldRow[lo] == newRow[lo]) lo++;
            while (hi > lo && oldRow[hi] == newRow[hi]) hi--;
            left = Math.Min(left, lo); right = Math.Max(right, hi);
            top = Math.Min(top, y); bottom = y;
        }
        return right < 0 ? null : new(left, top, right - left + 1, bottom - top + 1);
    }

    // Only maps coordinates. The caller must enforce consent and freshly verify the hit window
    // immediately before moving/clicking; matching geometry alone is not action authorization.
    public static bool TryMapUnscaledCrop(FramePlacement issued, FramePlacement observed, PixelRegion crop,
        int xInCrop, int yInCrop, out int xOnScreen, out int yOnScreen)
    {
        xOnScreen = 0;
        yOnScreen = 0;
        if (issued != observed || issued.Session == Guid.Empty || issued.FrameVersion <= 0 ||
            issued.Window == 0 || issued.ProcessId <= 0 || issued.ProcessBirth <= 0 || issued.Dpi == 0 ||
            string.IsNullOrEmpty(issued.Monitor) || !ViewSession.ValidFrame(issued.Width, issued.Height) ||
            !crop.Fits(issued.Width, issued.Height) ||
            xInCrop < 0 || xInCrop >= crop.Width || yInCrop < 0 || yInCrop >= crop.Height)
            return false;
        long x = (long)issued.Left + crop.X + xInCrop;
        long y = (long)issued.Top + crop.Y + yInCrop;
        if (x is < int.MinValue or > int.MaxValue || y is < int.MinValue or > int.MaxValue) return false;
        xOnScreen = (int)x;
        yOnScreen = (int)y;
        return true;
    }

    private static void Validate(ReadOnlySpan<byte> pixels, int width, int height)
    {
        if (!ViewSession.ValidFrame(width, height) || pixels.Length != (long)width * height * 4)
            throw new ArgumentException("Expected dense BGRA32 pixels");
    }
}
