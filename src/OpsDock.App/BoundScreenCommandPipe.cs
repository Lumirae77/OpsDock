using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpsDock.App;

// One ephemeral current-user pipe for one previously published whole-frame witness.
// The pipe cannot authorize an action. The receiver callback is responsible for
// reviewing this exact point locally and verifying the live foreground capture.
internal sealed class BoundScreenCommandPipe : IAsyncDisposable
{
    internal readonly record struct ClickRequest(Guid FrameId, long Version, int X, int Y, int Wheel = 0, bool Right = false, string? InputText = null, bool ToClipboard = false, int? ToX = null, int? ToY = null, string? NavigationKey = null)
    {
        internal bool IsDrag => ToX.HasValue && ToY.HasValue;
    }

    internal enum ClickResult : byte
    {
        Rejected = 1,
        DispatchedUnverified = 2,
        DispatchFailed = 3,
        Unavailable = 4,
        Malformed = 5
    }

    private const string Prefix = "OpsDock.BoundClick.";
    private const int NameHexLength = 48;
    private const int MaximumBytes = 2048;
    private const int MaximumCoordinate = 16_383;
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(65);
    private readonly NamedPipeServerStream pipe;
    private readonly CancellationTokenSource lifetime;
    private readonly CancellationTokenRegistration closeOnStop;
    private int disposed;

    internal BoundScreenCommandPipe(Guid witnessId, long frameVersion,
        Func<ClickRequest, CancellationToken, Task<ClickResult>> onClick, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(onClick);
        if (witnessId == Guid.Empty || frameVersion <= 0)
            throw new ArgumentException("Expected a published click witness.");
        stop.ThrowIfCancellationRequested();

        Name = Prefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(NameHexLength / 2));
        pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 256, 256);
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        lifetime.CancelAfter(Lifetime);
        closeOnStop = lifetime.Token.Register(static value => ((NamedPipeServerStream)value!).Dispose(), pipe);
        Completion = ReceiveAsync(witnessId, frameVersion, onClick, lifetime.Token);
    }

    internal string Name { get; }
    internal Task Completion { get; }

    private async Task ReceiveAsync(Guid witnessId, long version,
        Func<ClickRequest, CancellationToken, Task<ClickResult>> onClick, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[MaximumBytes];
        try
        {
            // Do not reopen for a second request, even if the first was malformed.
            await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            byte[] size = new byte[4];
            await pipe.ReadExactlyAsync(size, cancellationToken).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadInt32LittleEndian(size);
            ClickResult result;
            if (length is < 2 or > MaximumBytes)
            {
                result = ClickResult.Malformed;
            }
            else
            {
                await pipe.ReadExactlyAsync(buffer.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
                var request = ReadRequest(buffer.AsSpan(0, length));
                if (request is not { } valid)
                    result = ClickResult.Malformed;
                else if (valid.FrameId != witnessId || valid.Version != version)
                    result = ClickResult.Rejected;
                else
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Do not assume a returned status is a verified UI result.
                    result = await onClick(valid, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
                    if (result is not (ClickResult.Rejected or ClickResult.DispatchedUnverified or ClickResult.DispatchFailed))
                        result = ClickResult.Rejected;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await pipe.WriteAsync(new byte[] { (byte)result }, cancellationToken).ConfigureAwait(false);
            await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or
            InvalidOperationException or UnauthorizedAccessException)
        {
            // An interrupted session cannot be retried on this witness.
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            pipe.Dispose();
        }
    }

    // The stdin sender reads one JSON document up to EOF. It does not interpret
    // file paths or get authorization by calling the endpoint.
    internal static async Task<ClickResult> SendFromStandardInputAsync(string name, Stream input,
        CancellationToken stop)
    {
        if (!IsValidName(name)) return ClickResult.Malformed;
        ArgumentNullException.ThrowIfNull(input);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(Lifetime);
        byte[] command = new byte[MaximumBytes + 1];
        try
        {
            int length = 0;
            while (length < command.Length)
            {
                int count = await input.ReadAsync(command.AsMemory(length), limit.Token).ConfigureAwait(false);
                if (count == 0) break;
                length += count;
            }

            if (length > MaximumBytes || ReadRequest(command.AsSpan(0, length)) is not { } request)
                return ClickResult.Malformed;
            return await SendAsync(name, request, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or
            UnauthorizedAccessException or NotSupportedException)
        {
            return ClickResult.Unavailable;
        }
        finally { CryptographicOperations.ZeroMemory(command); }
    }

    internal static async Task<ClickResult> SendAsync(string name, ClickRequest request, CancellationToken stop)
    {
        if (!IsValidName(name) || !IsValidRequest(request)) return ClickResult.Malformed;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(Lifetime);

        var writerBuffer = new ArrayBufferWriter<byte>(MaximumBytes);
        using (var json = new Utf8JsonWriter(writerBuffer))
        {
            json.WriteStartObject();
            json.WriteString("frame", request.FrameId);
            json.WriteNumber("version", request.Version);
            json.WriteNumber("x", request.X);
            json.WriteNumber("y", request.Y);
            if (request.Wheel != 0) json.WriteNumber("wheel", request.Wheel);
            if (request.Right) json.WriteBoolean("right", true);
            if (request.InputText is not null) json.WriteString("text", request.InputText);
            if (request.ToClipboard) json.WriteBoolean("clipboard", true);
            if (request.NavigationKey is not null) json.WriteString("key", request.NavigationKey);
            if (request.ToX is { } tx && request.ToY is { } ty)
            {
                json.WriteNumber("toX", tx);
                json.WriteNumber("toY", ty);
            }
            json.WriteEndObject();
            json.Flush();
        }

        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(limit.Token).ConfigureAwait(false);
            byte[] length = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, writerBuffer.WrittenCount);
            await client.WriteAsync(length, limit.Token).ConfigureAwait(false);
            await client.WriteAsync(writerBuffer.WrittenMemory, limit.Token).ConfigureAwait(false);
            await client.FlushAsync(limit.Token).ConfigureAwait(false);
            await client.ReadExactlyAsync(length.AsMemory(0, 1), limit.Token).ConfigureAwait(false);
            return length[0] switch
            {
                (byte)ClickResult.Rejected => ClickResult.Rejected,
                (byte)ClickResult.DispatchedUnverified => ClickResult.DispatchedUnverified,
                (byte)ClickResult.DispatchFailed => ClickResult.DispatchFailed,
                (byte)ClickResult.Malformed => ClickResult.Malformed,
                _ => ClickResult.Unavailable
            };
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or
            InvalidOperationException or UnauthorizedAccessException)
        {
            return ClickResult.Unavailable;
        }
        finally { writerBuffer.Clear(); }
    }

    private static bool IsValidName(string? name)
    {
        if (name is null || name.Length != Prefix.Length + NameHexLength ||
            !name.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        foreach (char c in name.AsSpan(Prefix.Length))
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }

    private static bool IsValidRequest(ClickRequest request) =>
        request.FrameId != Guid.Empty && request.Version is > 0 and < long.MaxValue &&
        request.X is >= 0 and <= MaximumCoordinate && request.Y is >= 0 and <= MaximumCoordinate && request.Wheel is >= -3 and <= 3 && (!request.Right || request.Wheel == 0) &&
        (!request.ToX.HasValue && !request.ToY.HasValue ||
            request.ToX is >= 0 and <= MaximumCoordinate && request.ToY is >= 0 and <= MaximumCoordinate &&
            !request.ToClipboard && request.InputText is null && !request.Right && request.Wheel == 0 &&
            ValidDragDistance(request.X, request.Y, request.ToX.Value, request.ToY.Value)) &&
        (request.NavigationKey is null || NavigationVirtualKey(request.NavigationKey) != 0 &&
            request.InputText is null && !request.ToClipboard && !request.Right && request.Wheel == 0 &&
            !request.ToX.HasValue && !request.ToY.HasValue) &&
        (request.InputText is null ? !request.ToClipboard : !request.Right && request.Wheel == 0 &&
            (request.ToClipboard ? IsCopyText(request.InputText) : IsPlainText(request.InputText)));

    internal static ushort NavigationVirtualKey(string? key) => key switch
    {
        "Tab" => 0x09, "Escape" => 0x1B, "Left" => 0x25, "Up" => 0x26,
        "Right" => 0x27, "Down" => 0x28, _ => 0
    };

    internal static bool ValidDragDistance(int fromX, int fromY, int toX, int toY)
    {
        long dx = (long)toX - fromX, dy = (long)toY - fromY;
        return dx is >= -1000 and <= 1000 && dy is >= -1000 and <= 1000 &&
            dx * dx + dy * dy is >= 64 and <= 1_000_000;
    }

    internal static bool IsCopyText(string value) =>
        value.Length is >= 1 and <= 256 && !string.IsNullOrWhiteSpace(value) &&
        value.All(c => c is '\r' or '\n' or '\t' || char.GetUnicodeCategory(c) is not
            (System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format or
             System.Globalization.UnicodeCategory.Surrogate or System.Globalization.UnicodeCategory.OtherNotAssigned));

    internal static bool IsPlainText(string value) =>
        value.Length is >= 1 and <= 48 && !string.IsNullOrWhiteSpace(value) &&
        value.All(c => c == ' ' || char.GetUnicodeCategory(c) is
            System.Globalization.UnicodeCategory.UppercaseLetter or
            System.Globalization.UnicodeCategory.LowercaseLetter or
            System.Globalization.UnicodeCategory.TitlecaseLetter or
            System.Globalization.UnicodeCategory.ModifierLetter or
            System.Globalization.UnicodeCategory.OtherLetter or
            System.Globalization.UnicodeCategory.DecimalDigitNumber or
            System.Globalization.UnicodeCategory.DashPunctuation or
            System.Globalization.UnicodeCategory.OtherPunctuation);

    // Ordinal allow-list: object with four required properties; clipboard is an explicit modifier of text only;
    // no nulls, strings for numbers, extra keys, or nested JSON.
    internal static ClickRequest? ReadRequest(ReadOnlySpan<byte> command)
    {
        if (command.Length is < 2 or > MaximumBytes) return null;
        try
        {
            var json = new Utf8JsonReader(command, new JsonReaderOptions { MaxDepth = 1 });
            if (!json.Read() || json.TokenType != JsonTokenType.StartObject) return null;
            int fields = 0, x = -1, y = -1, wheel = 0;
            int? toX = null, toY = null;
            string? inputText = null, navigationKey = null;
            bool right = false, clipboard = false;
            Guid frame = Guid.Empty;
            long version = 0;
            while (json.Read() && json.TokenType != JsonTokenType.EndObject)
            {
                if (json.TokenType != JsonTokenType.PropertyName || json.ValueIsEscaped) return null;
                int flag = json.ValueTextEquals("frame"u8) ? 1 :
                    json.ValueTextEquals("version"u8) ? 2 :
                    json.ValueTextEquals("x"u8) ? 4 :
                    json.ValueTextEquals("y"u8) ? 8 :
                    json.ValueTextEquals("wheel"u8) ? 16 :
                    json.ValueTextEquals("right"u8) ? 32 :
                    json.ValueTextEquals("text"u8) ? 64 :
                    json.ValueTextEquals("clipboard"u8) ? 128 :
                    json.ValueTextEquals("toX"u8) ? 256 :
                    json.ValueTextEquals("toY"u8) ? 512 :
                    json.ValueTextEquals("key"u8) ? 1024 : 0;
                if (flag == 0 || (fields & flag) != 0 || !json.Read()) return null;

                bool valid = flag switch
                {
                    1 => json.TokenType == JsonTokenType.String && !json.ValueIsEscaped && json.TryGetGuid(out frame),
                    2 => json.TokenType == JsonTokenType.Number && json.TryGetInt64(out version),
                    4 => json.TokenType == JsonTokenType.Number && json.TryGetInt32(out x),
                    8 => json.TokenType == JsonTokenType.Number && json.TryGetInt32(out y),
                    16 => json.TokenType == JsonTokenType.Number && json.TryGetInt32(out wheel) && wheel is >= -3 and <= 3 and not 0,
                    32 => right = json.TokenType == JsonTokenType.True,
                    64 => json.TokenType == JsonTokenType.String && (inputText = json.GetString()) is not null,
                    128 => clipboard = json.TokenType == JsonTokenType.True,
                    256 => json.TokenType == JsonTokenType.Number && json.TryGetInt32(out int tx) && (toX = tx).HasValue,
                    512 => json.TokenType == JsonTokenType.Number && json.TryGetInt32(out int ty) && (toY = ty).HasValue,
                    1024 => json.TokenType == JsonTokenType.String && !json.ValueIsEscaped && NavigationVirtualKey(navigationKey = json.GetString()) != 0,
                    _ => false
                };
                if (!valid) return null;
                fields |= flag;
            }

            if ((fields & 15) != 15 || json.TokenType != JsonTokenType.EndObject || json.Read()) return null;
            var parsed = new ClickRequest(frame, version, x, y, wheel, right, inputText, clipboard, toX, toY, navigationKey);
            return IsValidRequest(parsed) ? parsed : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    public async ValueTask DisposeAsync()
    {
        int first = Interlocked.Exchange(ref disposed, 1);
        if (first == 0) await lifetime.CancelAsync().ConfigureAwait(false);
        try { await Completion.ConfigureAwait(false); }
        finally
        {
            if (first == 0)
            {
                await closeOnStop.DisposeAsync().ConfigureAwait(false);
                lifetime.Dispose();
            }
        }
    }
}

