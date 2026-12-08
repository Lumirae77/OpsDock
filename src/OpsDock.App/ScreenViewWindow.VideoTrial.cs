#if OPSDOCK_VIDEO_TRIAL
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using OpsDock.ScreenView;
using OpsDock.ScreenView.Capture;
using OpsDock.VideoPrototype;

namespace OpsDock.App;

public partial class ScreenViewWindow
{
    private const string VideoFixtureTitle = "OpsDock Video Motion Test";
    private RecentVideoFrames? video;
    private BoundScreenControl.Target? videoTarget;

    private async Task PickVideoFixtureAsync()
    {
        if (closed || session != null || source == null || !desktop.DefaultDesktop) return;
        StopView("replace");
        Pick.IsEnabled = false;
        try
        {
            if (BoundScreenControl.Choose(this, t => t.HasCaptionPrefix(VideoFixtureTitle)) is not { Window: var target }) return;
            videoTarget = target;
            video = new(TimeProvider.System);
            var picked = BoundWindowCapture.OpenAfterConsent(target.Identity,
                () => !closed && ReferenceEquals(videoTarget, target) && target.HasCaptionPrefix(VideoFixtureTitle));
            selection = picked;
            picked.Closed += TargetClosed;
            await BeginCaptureAsync();
            await ShareSelectedAsync(alreadyConfirmed: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or NotSupportedException or COMException or InvalidOperationException)
        { StopView("capture_failed"); }
        finally { Pick.IsEnabled = !closed && session is null; }
    }

    // Only the active read-only fixture session can produce a sheet. The sheet
    // uses its own sequence and cannot create any authorization for clicks.
    private FrameToolResult BuildVideoResponse(long afterVersion, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ring = Volatile.Read(ref video);
        if (ring is null) return new("no_frame");
        using var snapshot = ring.Read();
        if (snapshot.Frames.Length == 0) return new("no_frame");
        var newest = snapshot.Frames[^1];
        if (afterVersion >= newest.Sequence) return new("unchanged");
        int cols = Math.Min(4, snapshot.Frames.Length), rows = (snapshot.Frames.Length + cols - 1) / cols;
        const int pitchX = 330, pitchY = 203, pad = 10, heading = 38;
        int w = cols * pitchX + pad, h = rows * pitchY + heading;
        var drawnAt = DateTimeOffset.UtcNow;
        using var sheet = new Bitmap(w, h);
        using var graphics = Graphics.FromImage(sheet);
        graphics.Clear(Color.FromArgb(21,27,42));
        using var mono = new Font("Consolas", 12);
        var captureUtc = snapshot.State == "still" ? drawnAt - snapshot.ObservationAge.GetValueOrDefault() : drawnAt - newest.Age;
        graphics.DrawString(FormattableString.Invariant(
            $"VIDEO QA | {snapshot.State.ToUpperInvariant()} | newest {captureUtc.ToUnixTimeMilliseconds()} UTC ms"), mono, Brushes.White, pad, pad);
        for (int i = 0; i < snapshot.Frames.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            var tile = snapshot.Frames[i];
            using var pngTile = new Bitmap(RecentVideoFrames.Width, RecentVideoFrames.Height, PixelFormat.Format32bppArgb);
            var data = pngTile.LockBits(new Rectangle(0,0,pngTile.Width,pngTile.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(tile.Pixels, 0, data.Scan0, tile.Pixels.Length); }
            finally { pngTile.UnlockBits(data); }
            int x = pad + (i % cols) * pitchX, y = heading + (i / cols) * pitchY;
            graphics.DrawImageUnscaled(pngTile, x, y);
            graphics.DrawString(FormattableString.Invariant($"#{tile.Sequence} | -{tile.Age.TotalMilliseconds:F0} ms"),
                mono, Brushes.White, x, y + RecentVideoFrames.Height);
        }
        using var stream = new MemoryStream();
        try
        {
            sheet.Save(stream, ImageFormat.Png);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(ring, Volatile.Read(ref video)) ||
                !(Volatile.Read(ref session)?.Active ?? false) ||
                Volatile.Read(ref videoTarget)?.HasCaptionPrefix(VideoFixtureTitle) != true) return new("no_frame");
            if (stream.Length > FrameTool.MaximumPngBytes) return new("image_too_large");
            return new("ok", newest.Sequence, new PixelRegion(0,0,w,h), w,h,stream.ToArray());
        }
        finally
        {
            if (stream.TryGetBuffer(out var buffer)) CryptographicOperations.ZeroMemory(buffer.AsSpan());
        }
    }
}
#endif