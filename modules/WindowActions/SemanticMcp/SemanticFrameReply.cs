using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpsDock.SemanticMcp;

// Standard MCP image blocks are constructed only for a successful, bounded
// response to semantic_frame. Image bytes are never included in the text
// summary. Dimensions and structure must match the declared PNG.
internal sealed record SemanticImage(string MimeType, string Data);

internal static class SemanticFrameReply
{
    internal const int MaximumFrames = 8;
    internal const int MaximumPngBytes = 384 * 1024;
    internal const int MaximumImageEdge = 1280;
    internal const int FrameResponseLimit = 6 * 1024 * 1024;
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    internal static PipeReply Parse(JsonElement root)
    {
        if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return Invalid();
        if (ok.ValueKind == JsonValueKind.False && !root.TryGetProperty("frames", out _))
        {
            if (StrictJson.TryString(root, "status", out var errorStatus) &&
                errorStatus.Length is > 0 and <= 128 &&
                errorStatus.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
                return new PipeReply(JsonSerializer.Serialize(new { ok = false, status = errorStatus }), true);
            return Invalid();
        }
        if (ok.ValueKind != JsonValueKind.True ||
            !StrictJson.TryString(root, "status", out var status) || status != "frame" ||
            !root.TryGetProperty("frames", out var frames) || frames.ValueKind != JsonValueKind.Array ||
            frames.GetArrayLength() is < 1 or > MaximumFrames ||
            root.EnumerateObject().Any(p => p.Name is not ("ok" or "status" or "frames")))
            return Invalid();

        var images = new List<SemanticImage>();
        var metadata = new List<object>();
        foreach (var frame in frames.EnumerateArray())
        {
            if (frame.ValueKind != JsonValueKind.Object ||
                frame.EnumerateObject().Any(p => p.Name is not
                    ("scope" or "label" or "mimeType" or "width" or "height" or "sourceWidth" or "sourceHeight" or "x" or "y" or "data")) ||
                !StrictJson.TryString(frame, "scope", out var scope) || scope is not ("window" or "monitor" or "desktop") ||
                !StrictJson.TryString(frame, "label", out var label) || label.Length is < 1 or > 128 ||
                label.Any(char.IsControl) ||
                !StrictJson.TryString(frame, "mimeType", out var mimeType) || mimeType != "image/png" ||
                !Number(frame, "width", out int width) || !Number(frame, "height", out int height) ||
                !Number(frame, "sourceWidth", out int sourceWidth) || !Number(frame, "sourceHeight", out int sourceHeight) ||
                width is < 1 or > MaximumImageEdge || height is < 1 or > MaximumImageEdge ||
                sourceWidth < width || sourceHeight < height || (long)sourceWidth * sourceHeight > 16_777_216 ||
                !StrictJson.TryString(frame, "data", out var data) || !ValidImage(data, width, height))
                return Invalid();

            int? x = null, y = null;
            if (scope == "window")
            {
                if (frame.TryGetProperty("x", out var rawX) && rawX.ValueKind != JsonValueKind.Null ||
                    frame.TryGetProperty("y", out var rawY) && rawY.ValueKind != JsonValueKind.Null)
                    return Invalid();
            }
            else
            {
                if (!Number(frame, "x", out var originX) || !Number(frame, "y", out var originY) ||
                    (long)originX + sourceWidth > int.MaxValue || (long)originY + sourceHeight > int.MaxValue)
                    return Invalid();
                x = originX;
                y = originY;
            }
            images.Add(new("image/png", data));
            metadata.Add(new { scope, label, width, height, sourceWidth, sourceHeight, x, y });
        }

        return new PipeReply(JsonSerializer.Serialize(new { ok = true, status = "frame", frames = metadata }),
            false, images.ToArray());
    }

    private static bool Number(JsonElement root, string key, out int value)
    {
        value = 0;
        return root.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number &&
            item.TryGetInt32(out value);
    }

    private static PipeReply Invalid() => PipeReply.Failed("OpsDock returned an invalid or oversized PNG frame; no image was delivered.");

    internal static bool ValidImage(string base64, int width, int height)
    {
        const int maxBase64 = ((MaximumPngBytes + 2) / 3) * 4;
        if (base64.Length is < 4 or > maxBase64 || base64.Length % 4 != 0 ||
            base64.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '='))) return false;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MaximumPngBytes);
        try
        {
            if (!Convert.TryFromBase64String(base64, buffer.AsSpan(0, MaximumPngBytes), out var bytesWritten))
                return false;
            return ValidPng(buffer.AsSpan(0, bytesWritten), width, height);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static bool ValidPng(ReadOnlySpan<byte> bytes, int width, int height)
    {
        if (bytes.Length is < 45 or > MaximumPngBytes || !bytes[..8].SequenceEqual(Signature)) return false;
        bool first = true, idat = false;
        int offset = 8, chunks = 0;
        while (offset <= bytes.Length - 12 && ++chunks <= 2048)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset, 4));
            if (length > bytes.Length - offset - 12) return false;
            int n = (int)length;
            var type = bytes.Slice(offset + 4, 4);
            var data = bytes.Slice(offset + 8, n);
            uint crc = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset + 8 + n, 4));
            if (Crc(bytes.Slice(offset + 4, 4 + n)) != crc) return false;
            if (first)
            {
                if (!type.SequenceEqual("IHDR"u8) || n != 13 ||
                    BinaryPrimitives.ReadUInt32BigEndian(data[..4]) != (uint)width ||
                    BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4,4)) != (uint)height ||
                    data[10] != 0 || data[11] != 0 || data[12] > 1) return false;
                first = false;
            }
            else if (type.SequenceEqual("IHDR"u8)) return false;
            else if (type.SequenceEqual("IDAT"u8)) idat |= n > 0;
            else if (type.SequenceEqual("IEND"u8))
                return n == 0 && idat && offset + 12 == bytes.Length;
            offset += 12 + n;
        }
        return false;
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320u : crc >> 1;
        }
        return ~crc;
    }
}
