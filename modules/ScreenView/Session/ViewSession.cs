using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace OpsDock.ScreenView;

public sealed class ViewSession : IDisposable
{
    internal const int MaxFrameBytes = 256 * 1024 * 1024;
    internal const int ChunkBytes = 64 * 1024;
    internal const long HeartbeatVersion = long.MaxValue;
    private readonly object gate = new();
    private readonly Guid id = Guid.NewGuid();
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    private readonly CancellationTokenSource lifetime = new();
    private readonly NamedPipeServerStream pipe;
    private readonly Timer timer;
    private Timer? connectDeadline;
    private byte[]? pixels;
    private int width, height;
    private long version;
    private PixelRegion? latestChange;
    private long? changeBaseVersion;
    private string? reason;
    private bool readerGranted;

    public ViewSession(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new UnauthorizedAccessException("No Windows user");
        var acl = new PipeSecurity();
        acl.SetOwner(owner);
        acl.SetAccessRuleProtection(true, false);
        // SMB connections carry the Network SID even when they authenticate as the same user.
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.FullControl, AccessControlType.Allow));
        pipe = NamedPipeServerStreamAcl.Create(PipeName(id), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, ChunkBytes, acl);
        timer = new Timer(_ => Stop("timeout"), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(timeout, Timeout.InfiniteTimeSpan);
        _ = ServeAsync(lifetime.Token);
    }

    internal static string PipeName(Guid id) => "OpsDock.ScreenView." + id.ToString("N");
    internal Guid Id => id;
    public bool Active { get { lock (gate) return reason is null; } }
    public string? StopReason { get { lock (gate) return reason; } }
    // A caller lacking this exact BaseVersion needs a new overview, not a crop alone.
    public (long Version, long? BaseVersion, PixelRegion Region)? LatestChange
    {
        get { lock (gate) return latestChange is { } region ? (version, changeBaseVersion, region) : null; }
    }
    public event Action<string>? Stopped;

    // Takes ownership of a dense BGRA32 buffer, including on duplicate, invalid or stopped input.
    public bool Publish(int width, int height, byte[] bgra, bool refreshFullFrame = false)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        if (!ValidFrame(width, height) || bgra.Length != (long)width * height * 4)
        {
            CryptographicOperations.ZeroMemory(bgra);
            throw new ArgumentException("Expected dense BGRA32 pixels");
        }
        lock (gate)
        {
            if (ReferenceEquals(pixels, bgra)) throw new ArgumentException("Buffer already belongs to this session");
            if (reason != null || (!refreshFullFrame && this.width == width && this.height == height && bgra.AsSpan().SequenceEqual(pixels)))
            {
                CryptographicOperations.ZeroMemory(bgra);
                return false;
            }
            long? baseVersion = pixels != null && this.width == width && this.height == height ? version : null;
            PixelRegion? change = pixels == null || refreshFullFrame
                ? new PixelRegion(0, 0, width, height)
                : FrameRegions.DetectChanges(pixels, this.width, this.height, bgra, width, height);
            ClearLocked();
            pixels = bgra;
            this.width = width;
            this.height = height;
            latestChange = change;
            changeBaseVersion = baseVersion;
            version++;
            return true;
        }
    }

    internal static bool ValidFrame(int w, int h) =>
        w > 0 && h > 0 && (long)w * h <= MaxFrameBytes / 4;

    // Borrowed only for the duration of the callback; the preview must release its display on Clear/Stop.
    public void WithLatest(Action<long, int, int, ReadOnlyMemory<byte>> read)
    {
        lock (gate)
            if (pixels != null) read(version, width, height, pixels);
    }

    public void ClearFrame()
    {
        lock (gate) ClearLocked();
    }

    private void ClearLocked()
    {
        if (pixels != null) CryptographicOperations.ZeroMemory(pixels);
        pixels = null;
        latestChange = null;
        changeBaseVersion = null;
        width = height = 0;
    }

    public void Stop(string reason)
    {
        lock (gate)
        {
            if (this.reason != null) return;
            this.reason = reason ?? throw new ArgumentNullException(nameof(reason));
            ClearLocked();
            CryptographicOperations.ZeroMemory(key);
        }
        timer.Dispose();
        connectDeadline?.Dispose();
        lifetime.Cancel();
        pipe.Dispose();
        Stopped?.Invoke(reason);
    }

    public void Dispose() => Stop("disposed");

    // The capability travels once through inherited stdin, never through an argument, URI, file or environment.
    public Process LaunchReceiver(string receiverExe, bool assistantView = false)
    {
        if (!Path.IsPathFullyQualified(receiverExe)) throw new ArgumentException("Absolute receiver path required");
        var grant = IssueGrant();
        Process? child = null;
        try
        {
            var start = new ProcessStartInfo(receiverExe)
            {
                WorkingDirectory = Path.GetDirectoryName(receiverExe)!,
                UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true
            };
            if (assistantView) start.ArgumentList.Add("--assistant-preview");
            child = Process.Start(start) ?? throw new IOException("Unable to start local receiver");
            child.StandardInput.BaseStream.Write(grant);
            child.StandardInput.Close();
            return child;
        }
        catch
        {
            child?.Dispose();
            Stop("receiver_launch_failed");
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(grant); }
    }

    public async Task<FrameReader> ConnectLocalReaderAsync(CancellationToken cancellation = default)
    {
        byte[] grant = IssueGrant();
        try { return await FrameReader.ConnectAsync(grant, cancellation).ConfigureAwait(false); }
        catch { Stop("receiver_connect_failed"); throw; }
        finally { CryptographicOperations.ZeroMemory(grant); }
    }

    private byte[] IssueGrant()
    {
        lock (gate)
        {
            if (reason != null || readerGranted) throw new InvalidOperationException("Session or invitation unavailable");
            readerGranted = true;
            connectDeadline = new Timer(_ => Stop("receiver_connect_failed"), null,
                TimeSpan.FromSeconds(8), Timeout.InfiniteTimeSpan);
            var grant = new byte[48];
            id.TryWriteBytes(grant);
            key.CopyTo(grant, 16);
            return grant;
        }
    }

    private async Task ServeAsync(CancellationToken stop)
    {
        var proof = new byte[32];
        var request = new byte[8];
        bool authenticated = false;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(stop);
                handshake.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    await pipe.ReadExactlyAsync(proof, handshake.Token).ConfigureAwait(false);
                    lock (gate)
                    {
                        authenticated = reason == null && readerGranted && CryptographicOperations.FixedTimeEquals(proof, key);
                        if (authenticated) connectDeadline?.Dispose();
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                finally { CryptographicOperations.ZeroMemory(proof); }
                if (authenticated) break;
                if (!stop.IsCancellationRequested) pipe.Disconnect();
            }
            if (!authenticated) return;
            await pipe.WriteAsync(new byte[] { 1 }, stop).ConfigureAwait(false);
            while (!stop.IsCancellationRequested)
            {
                using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(stop);
                heartbeat.CancelAfter(TimeSpan.FromSeconds(12));
                await pipe.ReadExactlyAsync(request, heartbeat.Token).ConfigureAwait(false);
                await SendLatestAsync(BitConverter.ToInt64(request), heartbeat.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            if (!stop.IsCancellationRequested) Stop(authenticated ? "receiver_disconnected" : "channel_failed");
        }
    }

    private async Task SendLatestAsync(long request, CancellationToken stop)
    {
        // Nonnegative requests retain the existing full-frame wire format. A negative request
        // is the bitwise complement of the base version and opts into the extended crop header.
        bool regions = request < 0;
        long since = regions ? ~request : request;
        var header = new byte[regions ? 32 : 16];
        if (regions && since == HeartbeatVersion)
        {
            // Fixed header only; a heartbeat never borrows or encodes pixels.
            BitConverter.TryWriteBytes(header.AsSpan(), HeartbeatVersion);
            await pipe.WriteAsync(header, stop).ConfigureAwait(false);
            return;
        }
        long sending;
        int length = 0, stride = 0, rowBytes = 0;
        PixelRegion region = default;
        bool cropped = false;
        lock (gate)
        {
            sending = pixels == null ? 0 : version;
            BitConverter.TryWriteBytes(header.AsSpan(), sending);
            if (sending != since && pixels != null)
            {
                var full = new PixelRegion(0, 0, width, height);
                region = regions && since == changeBaseVersion && latestChange is { } changed ? changed : full;
                cropped = region != full;
                stride = checked(width * 4);
                rowBytes = checked(region.Width * 4);
                length = checked(rowBytes * region.Height);
                BitConverter.TryWriteBytes(header.AsSpan(8), region.Width);
                BitConverter.TryWriteBytes(header.AsSpan(12), region.Height);
                if (regions)
                {
                    BitConverter.TryWriteBytes(header.AsSpan(16), region.X);
                    BitConverter.TryWriteBytes(header.AsSpan(20), region.Y);
                    BitConverter.TryWriteBytes(header.AsSpan(24), width);
                    BitConverter.TryWriteBytes(header.AsSpan(28), height);
                }
            }
        }
        await pipe.WriteAsync(header, stop).ConfigureAwait(false);
        if (length == 0) return;

        // Only a short piece is copied for asynchronous I/O. Replacement or revocation invalidates the transfer.
        var chunk = new byte[sizeof(int) + Math.Min(ChunkBytes, length)];
        try
        {
            int offset = 0;
            while (true)
            {
                int count;
                lock (gate)
                {
                    count = pixels == null || version != sending ? -1 : Math.Min(chunk.Length - 4, length - offset);
                    if (count > 0)
                    {
                        if (!cropped) pixels!.AsSpan(offset, count).CopyTo(chunk.AsSpan(4));
                        else
                        {
                            int written = 0;
                            while (written < count)
                            {
                                int pos = offset + written, row = pos / rowBytes, column = pos % rowBytes;
                                int segment = Math.Min(rowBytes - column, count - written);
                                int from = checked((region.Y + row) * stride + region.X * 4 + column);
                                pixels!.AsSpan(from, segment).CopyTo(chunk.AsSpan(4 + written));
                                written += segment;
                            }
                        }
                    }
                }
                BitConverter.TryWriteBytes(chunk.AsSpan(), count);
                await pipe.WriteAsync(chunk.AsMemory(0, 4 + Math.Max(0, count)), stop).ConfigureAwait(false);
                if (count <= 0) break;
                offset += count;
            }
        }
        finally { CryptographicOperations.ZeroMemory(chunk); }
    }
}
