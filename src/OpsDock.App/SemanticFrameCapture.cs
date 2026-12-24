using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpsDock.ScreenView.Capture;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace OpsDock.App;

// One-shot, explicitly scoped readback. Window frames use Windows Graphics
// Capture for the exact identity, never a desktop crop. Monitor/desktop frames
// read only explicitly selected physical monitor rectangles and keep each
// monitor separate (no bounding-box pixels/gaps).
internal static class SemanticFrameCapture
{
    internal const int MaximumFrames = 8;
    internal const int MaximumPngBytes = 384 * 1024;
    internal const int MaximumImageEdge = 1280;
    private const int MaximumSourcePixels = 16_777_216;

    private sealed record Frame(string scope, string label, int width, int height,
        int sourceWidth, int sourceHeight, int? x, int? y, string data)
    {
        public string mimeType => "image/png";
    }
    private sealed record Encoded(int Width, int Height, string Base64);

    internal sealed record CoordinateFrameResult(object Response,BackgroundCoordinateBackend.Frame? Witness)
    {
        internal long CapturedMonotonic {get;init;}
    }
    internal static async Task<CoordinateFrameResult> CaptureCoordinateAsync(SemanticScopeBackend scope,Func<bool> authorized,
        bool coordinateEnabled,CancellationToken token)
    {
        if(scope.Mode!="window"||scope.Targets.Count!=1||!Current())return Denied("coordinate_scope_required");
        var target=scope.Targets[0];
        try
        {
            // Single-window visual-only shares also return one opaque frame ID,
            // but no action witness exists unless the local coordinate grant is on.
            BackgroundCoordinateBackend.Anchor? anchor=coordinateEnabled?
                await Task.Run(()=>BackgroundCoordinateBackend.CreateAnchor(scope,Current),token).WaitAsync(token):null;
            if(coordinateEnabled&&anchor is null)return Denied("coordinate_unavailable");
            if(!Current())return Denied("access_revoked");
            using var capture=BoundWindowCapture.OpenAfterConsent(target.Identity,
                ()=>Current()&&target.Identity.IsCurrent()&&(!coordinateEnabled||anchor!.Current()),preferNativePacing:false);
            var sample=await capture.PollAsync(token);
            if(sample.Pixels is not { } pixels)return Denied("frame_unavailable");
            try
            {
                long sampleAt=System.Diagnostics.Stopwatch.GetTimestamp();
                long capturedAtUnixMs=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if(!Current())return Denied("access_revoked");
                var encoded=await Task.Run(()=>Encode(pixels,token,180*1024),token);
                if(encoded is null)return Denied("frame_too_large");
                if(!Current()||System.Diagnostics.Stopwatch.GetElapsedTime(sampleAt)>=TimeSpan.FromSeconds(15))return Denied("frame_expired");
                var witness=coordinateEnabled?BackgroundCoordinateBackend.Freeze(anchor!,pixels,encoded.Width,encoded.Height,sampleAt):null;
                if(coordinateEnabled&&(witness is null||!witness.Fresh))return Denied("coordinate_unavailable");
                if(!Current())return Denied("access_revoked");
                return new CoordinateFrameResult(new {ok=true,status="frame",frame=new
                {
                    frame_id=(witness?.Id??Guid.NewGuid()).ToString("D"),width=encoded.Width,height=encoded.Height,
                    sourceWidth=pixels.Width,sourceHeight=pixels.Height,capturedAtUnixMs,expiresInSeconds=15,
                    mimeType="image/png",data=encoded.Base64
                }},witness){CapturedMonotonic=sampleAt};
            }
            finally{CryptographicOperations.ZeroMemory(pixels.Bgra);}
        }
        catch(Exception ex) when(ex is UnauthorizedAccessException or InvalidOperationException or ArgumentException or OperationCanceledException or NotSupportedException or IOException or ExternalException or OverflowException)
        {return Denied(Current()?"frame_unavailable":"access_revoked");}
        bool Current()=>!token.IsCancellationRequested&&authorized()&&scope.IsCurrent();
        CoordinateFrameResult Denied(string code)=>new(SemanticPipeEndpoint.Error(code),null);
    }
    internal static async Task<object> CaptureAsync(SemanticScopeBackend scope, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!Authorized()) return SemanticPipeEndpoint.Error("access_revoked");
        bool windows = scope.Mode is "window" or "windows";
        int count = windows ? scope.Targets.Count : scope.Monitors.Count;
        if (count is < 1 or > MaximumFrames)
            return SemanticPipeEndpoint.Error("frame_scope_too_large");
        var frames = new List<Frame>(count);
        try
        {
            if (windows)
            {
                foreach (var target in scope.Targets)
                {
                    if (!Authorized() || !target.Identity.IsCurrent()) return Denied();
                    // Open from the caller/UI thread; native capture/readback is
                    // already scheduled by CaptureSelection, PNG encoding below
                    // runs off the UI thread. No selection is persisted.
                    using var capture = BoundWindowCapture.OpenAfterConsent(target.Identity,
                        () => Authorized() && target.Identity.IsCurrent(), preferNativePacing: false);
                    var sample = await capture.PollAsync(token);
                    if (sample.Pixels is not { } pixels) return Denied("frame_unavailable");
                    try
                    {
                        if (!Authorized()) return Denied();
                        var encoded = await Task.Run(() => Encode(pixels, token), token);
                        if (!Authorized()) return Denied();
                        if (encoded is null) return Denied("frame_too_large");
                        frames.Add(new("window", CleanLabel(target.Title), encoded.Width, encoded.Height,
                            pixels.Width, pixels.Height, null, null, encoded.Base64));
                    }
                    finally { CryptographicOperations.ZeroMemory(pixels.Bgra); }
                }
            }
            else if (scope.Mode is "monitor" or "desktop")
            {
                foreach (var monitor in scope.Monitors)
                {
                    if (!Authorized()) return Denied();
                    var bounds = monitor.Bounds;
                    if (!ValidBounds(bounds)) return Denied("frame_scope_too_large");
                    // CopyFromScreen is used only after explicit physical
                    // monitor/desktop consent. It must not be used for windows.
                    var encoded = await Task.Run(() =>
                    {
                        if (!Authorized()) return null;
                        var pixels = ReadMonitor(bounds);
                        try { return Authorized() ? Encode(pixels, token) : null; }
                        finally { CryptographicOperations.ZeroMemory(pixels.Bgra); }
                    }, token);
                    if (!Authorized()) return Denied();
                    if (encoded is null) return Denied("frame_too_large");
                    frames.Add(new(scope.Mode, CleanLabel(monitor.Id), encoded.Width, encoded.Height,
                        bounds.Width, bounds.Height, bounds.X, bounds.Y, encoded.Base64));
                }
            }
            else return Denied("invalid_scope");

            // Never send a partial set, or a stale set after Stop/scope change.
            return Authorized() && frames.Count == count ?
                new { ok = true, status = "frame", frames = frames.ToArray() } : Denied();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or OperationCanceledException or NotSupportedException or IOException or ExternalException or OverflowException)
        {
            return Denied(Authorized() ? "frame_unavailable" : "access_revoked");
        }

        bool Authorized() => !token.IsCancellationRequested && scope.IsCurrent();
        object Denied(string code = "access_revoked") => SemanticPipeEndpoint.Error(code);
    }

    private static bool ValidBounds(Drawing.Rectangle bounds) =>
        bounds.Width > 0 && bounds.Height > 0 &&
        (long)bounds.Width * bounds.Height <= MaximumSourcePixels &&
        (long)bounds.X + bounds.Width <= int.MaxValue &&
        (long)bounds.Y + bounds.Height <= int.MaxValue;

    private static CapturePixels ReadMonitor(Drawing.Rectangle bounds)
    {
        using var bitmap = new Drawing.Bitmap(bounds.Width, bounds.Height, DrawingImaging.PixelFormat.Format32bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size, Drawing.CopyPixelOperation.SourceCopy);
        var rectangle = new Drawing.Rectangle(0, 0, bounds.Width, bounds.Height);
        var locked = bitmap.LockBits(rectangle, DrawingImaging.ImageLockMode.ReadOnly,
            DrawingImaging.PixelFormat.Format32bppRgb);
        byte[]? pixels = null;
        try
        {
            int stride = checked(bounds.Width * 4);
            if (Math.Abs((long)locked.Stride) < stride) throw new InvalidOperationException("Bad capture stride.");
            pixels = GC.AllocateUninitializedArray<byte>(checked(stride * bounds.Height));
            for (int row = 0; row < bounds.Height; row++)
                Marshal.Copy(IntPtr.Add(locked.Scan0, checked(row * locked.Stride)), pixels, row * stride, stride);
            return new CapturePixels(bounds.Width, bounds.Height, pixels);
        }
        catch
        {
            if (pixels is not null) CryptographicOperations.ZeroMemory(pixels);
            throw;
        }
        finally { bitmap.UnlockBits(locked); }
    }

    private static Encoded? Encode(CapturePixels pixels, CancellationToken token,int maxBytes=MaximumPngBytes)
    {
        token.ThrowIfCancellationRequested();
        if (pixels.Width <= 0 || pixels.Height <= 0 ||
            (long)pixels.Width * pixels.Height > MaximumSourcePixels ||
            pixels.Bgra.Length != checked(pixels.Width * pixels.Height * 4)) return null;

        var source = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgr32, null,
            pixels.Bgra, checked(pixels.Width * 4));
        int edge = Math.Min(MaximumImageEdge, Math.Max(pixels.Width, pixels.Height));
        // Lossless PNG; if a noisy image does not fit, lower only resolution.
        // Never crop or silently change the target.
        while (edge >= 1)
        {
            token.ThrowIfCancellationRequested();
            double scale = (double)edge / Math.Max(pixels.Width, pixels.Height);
            var view = scale >= 1 ? source : new TransformedBitmap(source, new ScaleTransform(scale, scale));
            if (view.PixelWidth <= 0 || view.PixelHeight <= 0) return null;
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(view));
            using var stream = new MemoryStream();
            try
            {
                encoder.Save(stream);
                token.ThrowIfCancellationRequested();
                if (stream.Length <= maxBytes && view.PixelWidth <= MaximumImageEdge &&
                    view.PixelHeight <= MaximumImageEdge && stream.TryGetBuffer(out var bytes))
                    return new(view.PixelWidth, view.PixelHeight,
                        Convert.ToBase64String(bytes.Array!, bytes.Offset, checked((int)stream.Length)));
            }
            finally
            {
                if (stream.TryGetBuffer(out var bytes)) CryptographicOperations.ZeroMemory(bytes.AsSpan());
            }
            if (edge <= 120) break;
            edge = Math.Max(120, edge * 3 / 4);
        }
        return null;
    }

    private static string CleanLabel(string label)
    {
        var result = new StringBuilder(Math.Min(label.Length, 128));
        foreach (Rune rune in label.EnumerateRunes())
        {
            if (result.Length + rune.Utf16SequenceLength > 128) break;
            if (Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or
                System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.OtherNotAssigned)
                continue;
            result.Append(rune.ToString());
        }
        return result.Length == 0 ? "Selected source" : result.ToString();
    }
}
