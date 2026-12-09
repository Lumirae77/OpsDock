using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpsDock.ScreenView;

// Read-only adapter for an already authenticated local reader.
// The binding must write to its response stream, never console or diagnostic logs.
internal sealed class FrameTool(FrameReader reader)
{
    internal const int MaximumPixels = 3_900_000;
    internal const int MaximumPngBytes = 8 * 1024 * 1024;

    internal Task SendHeartbeatAsync(CancellationToken token) => reader.SendHeartbeatAsync(token);

    internal async Task<FrameToolResult> GetLatestAsync(long afterVersion, CancellationToken token = default)
    {
        if (afterVersion < 0) return new("invalid_version");
        try
        {
            using var frame = await reader.ReadLatestRegionAsync(afterVersion, token).ConfigureAwait(false);
            if (frame == null) return new(reader.HasFrame ? "unchanged" : "no_frame");
            if ((long)frame.Width * frame.Height > MaximumPixels) return new("image_too_large");
            token.ThrowIfCancellationRequested();
            var source = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null,
                frame.Pixels, checked(frame.Width * 4));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            try
            {
                encoder.Save(stream);
                token.ThrowIfCancellationRequested();
                if (stream.Length > MaximumPngBytes) return new("image_too_large");
                return new("ok", frame.Version, frame.Region, frame.FrameWidth, frame.FrameHeight, stream.ToArray());
            }
            finally
            {
                if (stream.TryGetBuffer(out var buffer))
                    CryptographicOperations.ZeroMemory(buffer.AsSpan());
            }
        }
        catch (IOException) { return new("closed"); }
        catch (ObjectDisposedException) { return new("closed"); }
    }
}

internal sealed class FrameToolResult(string status, long version = 0, PixelRegion region = default,
    int sourceWidth = 0, int sourceHeight = 0, byte[]? png = null) : IDisposable
{
    internal string Status { get; } = status;
    internal long Version { get; } = version;
    internal PixelRegion Region { get; } = region;
    internal int SourceWidth { get; } = sourceWidth;
    internal int SourceHeight { get; } = sourceHeight;
    internal ReadOnlyMemory<byte> Png => png;

    internal void WriteToolResult(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("structuredContent");
        writer.WriteStartObject();
        writer.WriteString("status", Status);
        if (png != null)
        {
            writer.WriteNumber("frame_version", Version);
            writer.WriteNumber("x", Region.X);
            writer.WriteNumber("y", Region.Y);
            writer.WriteNumber("width", Region.Width);
            writer.WriteNumber("height", Region.Height);
            writer.WriteNumber("source_width", SourceWidth);
            writer.WriteNumber("source_height", SourceHeight);
        }
        writer.WriteEndObject();
        writer.WritePropertyName("content");
        writer.WriteStartArray();
        if (png != null)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "image");
            writer.WriteString("mimeType", "image/png");
            writer.WriteBase64String("data", png);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public void Dispose()
    {
        if (png != null) CryptographicOperations.ZeroMemory(png);
        png = null;
    }
}

internal static class FrameToolCheck
{
    internal static async Task<int> RunAsync()
    {
        using var session = new ViewSession(TimeSpan.FromSeconds(15));
        var pixels = new byte[8 * 8 * 4];
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        session.Publish(8, 8, pixels);
        await using var reader = await session.ConnectLocalReaderAsync();
        var tool = new FrameTool(reader);
        using var overview = await tool.GetLatestAsync(0);
        if (overview.Status != "ok" || overview.Region != new PixelRegion(0, 0, 8, 8)) return 1;
        using var unchanged = await tool.GetLatestAsync(overview.Version);
        if (unchanged.Status != "unchanged") return 2;
        using (var empty = ReadResult(unchanged))
            if (empty.RootElement.GetProperty("content").GetArrayLength() != 0) return 3;
        var changed = new byte[8 * 8 * 4];
        for (int i = 3; i < changed.Length; i += 4) changed[i] = 255;
        changed[(3 * 8 + 4) * 4] = 73;
        session.Publish(8, 8, changed);
        using var crop = await tool.GetLatestAsync(overview.Version);
        if (crop.Status != "ok" || crop.Region != new PixelRegion(4, 3, 1, 1)) return 4;
        using (var result = ReadResult(crop))
        {
            var root = result.RootElement;
            var content = root.GetProperty("content");
            if (content.GetArrayLength() != 1 || content[0].GetProperty("type").GetString() != "image" ||
                content[0].GetProperty("mimeType").GetString() != "image/png" ||
                root.GetProperty("structuredContent").GetProperty("source_width").GetInt32() != 8) return 5;
            using var png = new MemoryStream(content[0].GetProperty("data").GetBytesFromBase64());
            var bitmap = new PngBitmapDecoder(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            if (bitmap.PixelWidth != 1 || bitmap.PixelHeight != 1) return 6;
            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            var pixel = new byte[4];
            converted.CopyPixels(pixel, 4, 0);
            if (!pixel.SequenceEqual(new byte[] { 73, 0, 0, 255 })) return 7;
        }
        session.Stop("tested_stop");
        using var closed = await tool.GetLatestAsync(0);
        using var denied = ReadResult(closed);
        if (closed.Status != "closed" || denied.RootElement.GetProperty("content").GetArrayLength() != 0) return 8;
        return 0;
    }

    private static JsonDocument ReadResult(FrameToolResult result)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) result.WriteToolResult(writer);
        return JsonDocument.Parse(buffer.WrittenMemory);
    }
}
