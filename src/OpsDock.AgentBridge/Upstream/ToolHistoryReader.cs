using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpsDock.Core.Activity;

namespace OpsDock.AgentBridge.Upstream;

public sealed class ToolHistoryReader(CommanderPaths paths)
{
    public const string SourceKey = "tool-history";
    private const int BufferSize = 8192;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public async IAsyncEnumerable<ToolHistoryReadEntry> ReadNewEntriesAsync(
        ImportCursor cursor,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (!File.Exists(paths.HistoryPath)) yield break;

        var info = new FileInfo(paths.HistoryPath);
        var fileLength = info.Length;
        var lastWriteUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
        var identity = await GetFileIdentityAsync(info, Math.Min(4096, cursor.ByteOffset), cancellationToken).ConfigureAwait(false);
        var rotated = cursor.FileIdentity is not null
            && !string.Equals(cursor.FileIdentity, identity, StringComparison.Ordinal);
        var truncated = fileLength < cursor.FileLength || fileLength < cursor.ByteOffset;
        var offset = rotated || truncated ? 0 : Math.Min(cursor.ByteOffset, fileLength);

        await using var stream = new FileStream(paths.HistoryPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        stream.Position = offset;
        var lineStart = offset;
        using var line = new MemoryStream();
        var buffer = new byte[BufferSize];

        while (stream.Position < fileLength)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requested = (int)Math.Min(buffer.Length, fileLength - stream.Position);
            var read = await stream.ReadAsync(buffer.AsMemory(0, requested), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;

            for (var index = 0; index < read; index++)
            {
                var current = buffer[index];
                if (current != (byte)'\n')
                {
                    line.WriteByte(current);
                    continue;
                }

                var bytes = line.ToArray();
                if (bytes.Length > 0 && bytes[^1] == (byte)'\r') bytes = bytes[..^1];
                var nextOffset = stream.Position - read + index + 1;
                var nextCursor = new ImportCursor(SourceKey, nextOffset, fileLength, lastWriteUtc, identity);
                var parsed = ParseLine(bytes, lineStart);
                if (parsed.IsBlank)
                {
                    yield return new ToolHistoryReadEntry(null, nextCursor);
                }
                else
                {
                    yield return new ToolHistoryReadEntry(parsed.Operation, nextCursor, parsed.IsMalformed);
                }

                lineStart = nextOffset;
                line.SetLength(0);
            }
        }

        var finalIdentity = await GetFileIdentityAsync(info, Math.Min(4096, lineStart), cancellationToken).ConfigureAwait(false);
        var finalCursor = new ImportCursor(SourceKey, lineStart, fileLength, lastWriteUtc, finalIdentity);
        yield return new ToolHistoryReadEntry(null, finalCursor, IsCheckpointOnly: true);
    }

    private (OperationRecord? Operation, bool IsMalformed, bool IsBlank) ParseLine(byte[] bytes, long lineOffset)
    {
        if (bytes.Length == 0) return (null, false, true);

        try
        {
            var json = StrictUtf8.GetString(bytes);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("timestamp", out var timestampElement)
                || timestampElement.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(timestampElement.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp)
                || !root.TryGetProperty("toolName", out var toolElement)
                || toolElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(toolElement.GetString()))
            {
                return (null, true, false);
            }

            long? duration = null;
            if (root.TryGetProperty("duration", out var durationElement)
                && durationElement.TryGetInt64(out var parsedDuration)
                && parsedDuration >= 0)
            {
                duration = parsedDuration;
            }

            var lineHash = Convert.ToHexString(SHA256.HashData(bytes));
            var fingerprintInput = $"{Path.GetFullPath(paths.HistoryPath).ToUpperInvariant()}:{lineOffset}:{lineHash}";
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintInput)));
            var operation = new OperationRecord(
                fingerprint,
                timestamp,
                toolElement.GetString()!,
                OperationStatus.Unknown,
                summary: null,
                sessionId: null,
                durationMilliseconds: duration);
            return (operation, false, false);
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException or ArgumentException)
        {
            return (null, true, false);
        }
    }

    private static async Task<string> GetFileIdentityAsync(FileInfo info, long prefixLength, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var prefix = new byte[(int)Math.Min(Math.Min(4096, prefixLength), stream.Length)];
        var read = await stream.ReadAsync(prefix.AsMemory(), cancellationToken).ConfigureAwait(false);
        var hash = Convert.ToHexString(SHA256.HashData(prefix.AsSpan(0, read)));
        return $"{Path.GetFullPath(info.FullName).ToUpperInvariant()}:{info.CreationTimeUtc.Ticks:x}:{hash}";
    }
}