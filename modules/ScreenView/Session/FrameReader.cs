using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;

namespace OpsDock.ScreenView;

public sealed class ReceivedFrame(long version, int width, int height, byte[] pixels) : IDisposable
{
    public long Version { get; } = version;
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = pixels;
    public PixelRegion Region { get; init; } = new(0, 0, width, height);
    public int FrameWidth { get; init; } = width;
    public int FrameHeight { get; init; } = height;
    public bool IsCrop => Region != new PixelRegion(0, 0, FrameWidth, FrameHeight);
    public void Dispose() => CryptographicOperations.ZeroMemory(Pixels);
}

public sealed class FrameReader : IAsyncDisposable
{
    private readonly NamedPipeClientStream pipe;
    private int reading;
    private FrameReader(NamedPipeClientStream pipe) => this.pipe = pipe;
    public bool HasFrame { get; private set; }

    public static async Task<FrameReader> FromInvitationAsync(Stream inheritedInput, CancellationToken cancel)
    {
        byte[] invitation = new byte[48];
        try
        {
            await inheritedInput.ReadExactlyAsync(invitation, cancel).ConfigureAwait(false);
            return await ConnectAsync(invitation, cancel).ConfigureAwait(false);
        }
        finally { CryptographicOperations.ZeroMemory(invitation); }
    }

    internal static async Task<FrameReader> ConnectAsync(byte[] grant, CancellationToken cancel)
    {
        var pipe = new NamedPipeClientStream(".", ViewSession.PipeName(new Guid(grant.AsSpan(0, 16))),
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            await pipe.WriteAsync(grant.AsMemory(16, 32), timeout.Token).ConfigureAwait(false);
            var ack = new byte[1];
            await pipe.ReadExactlyAsync(ack, timeout.Token).ConfigureAwait(false);
            if (ack[0] != 1) throw new IOException("Receiver authorization failed");
            return new FrameReader(pipe);
        }
        catch { pipe.Dispose(); throw; }
    }

    // Poll on this connection. Null + HasFrame means unchanged; null + !HasFrame revokes the display.
    public Task<ReceivedFrame?> ReadLatestAsync(long sinceVersion, CancellationToken cancellation = default) =>
        ReadAsync(sinceVersion, regions: false, cancellation);

    // This mode requires a sender with crop support. If baseVersion is not the exact preceding
    // image (e.g. 0 or a skipped version), the sender returns an overview.
    public Task<ReceivedFrame?> ReadLatestRegionAsync(long baseVersion, CancellationToken cancellation = default) =>
        ReadAsync(baseVersion, regions: true, cancellation);

    public async Task SendHeartbeatAsync(CancellationToken cancellation = default)
    {
        bool hadFrame = HasFrame;
        using var unexpected = await ReadAsync(ViewSession.HeartbeatVersion, regions: true, cancellation).ConfigureAwait(false);
        if (unexpected != null || !HasFrame) throw new IOException("Heartbeat rejected");
        HasFrame = hadFrame;
    }

    private async Task<ReceivedFrame?> ReadAsync(long sinceVersion, bool regions, CancellationToken cancellation)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sinceVersion);
        if (Interlocked.Exchange(ref reading, 1) != 0) throw new InvalidOperationException("Read already pending");
        byte[]? pending = null;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            var stop = deadline.Token;
            var header = new byte[regions ? 32 : 16];
            BitConverter.TryWriteBytes(header.AsSpan(), regions ? ~sinceVersion : sinceVersion);
            await pipe.WriteAsync(header.AsMemory(0, 8), stop).ConfigureAwait(false);
            await pipe.ReadExactlyAsync(header, stop).ConfigureAwait(false);
            long version = BitConverter.ToInt64(header);
            int width = BitConverter.ToInt32(header, 8);
            int height = BitConverter.ToInt32(header, 12);
            HasFrame = version > 0;
            if (version == 0 || version == sinceVersion) return null;
            int frameWidth = regions ? BitConverter.ToInt32(header, 24) : width;
            int frameHeight = regions ? BitConverter.ToInt32(header, 28) : height;
            var region = new PixelRegion(regions ? BitConverter.ToInt32(header, 16) : 0,
                regions ? BitConverter.ToInt32(header, 20) : 0, width, height);
            if (!ViewSession.ValidFrame(frameWidth, frameHeight) || !region.Fits(frameWidth, frameHeight))
                throw new InvalidDataException("Invalid frame or crop dimensions");
            pending = new byte[checked(width * height * 4)];
            int offset = 0;
            while (true)
            {
                await pipe.ReadExactlyAsync(header.AsMemory(0, 4), stop).ConfigureAwait(false);
                int count = BitConverter.ToInt32(header);
                if (count == -1) { HasFrame = false; return null; }
                if (count == 0 && offset == pending.Length) break;
                if (count <= 0 || count > ViewSession.ChunkBytes || count > pending.Length - offset)
                    throw new InvalidDataException("Invalid frame chunk");
                await pipe.ReadExactlyAsync(pending.AsMemory(offset, count), stop).ConfigureAwait(false);
                offset += count;
            }
            var frame = new ReceivedFrame(version, width, height, pending)
            {
                Region = region,
                FrameWidth = frameWidth,
                FrameHeight = frameHeight
            };
            pending = null;
            return frame;
        }
        catch { HasFrame = false; pipe.Dispose(); throw; }
        finally
        {
            if (pending != null) CryptographicOperations.ZeroMemory(pending);
            Volatile.Write(ref reading, 0);
        }
    }

    public ValueTask DisposeAsync() => pipe.DisposeAsync();
}
