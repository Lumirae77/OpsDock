using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace OpsDock.ScreenView.Capture;

public sealed record CapturePixels(int Width, int Height, byte[] Bgra);

// No new frame is not a capture failure: the caller may retain the prior published frame.
public readonly record struct CapturePoll(CapturePixels? Pixels, bool Unchanged = false);

public static class WindowCapture
{
    public static async Task<CaptureSelection?> PickAsync(nint ownerHwnd, bool preferNativePacing = true)
    {
        if (ownerHwnd == 0) throw new ArgumentException("Для выбора требуется открытое окно.", nameof(ownerHwnd));
        if (!GraphicsCaptureSession.IsSupported())
            throw new NotSupportedException("Windows Graphics Capture недоступен.");
        var picker = new GraphicsCapturePicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, ownerHwnd);
        var item = await picker.PickSingleItemAsync();
        return item is null ? null : new CaptureSelection(item, preferNativePacing: preferNativePacing);
    }
}

public sealed class CaptureSelection : IDisposable
{
    private readonly GraphicsCaptureItem item;
    private readonly Func<bool>? stillAuthorized;
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken ended;
    private readonly SemaphoreSlim sampling = new(1, 1);
    private readonly SemaphoreSlim arrived = new(0, 1);
    private IDirect3DDevice? device;
    private Direct3D11CaptureFramePool? pool;
    private GraphicsCaptureSession? nativeSession;
    private SizeInt32 poolSize;
    private bool delivered;
    // Compatibility only for one-shot fixture/API callers. Streaming polls do not copy old pixels.
    private CapturePixels? lastSnapshot;
    private int closed;
    private readonly bool preferNativePacing;
    private int nativeArrivals, readbacks;
    public static bool NativePacingSupported =>
#if OPSDOCK_MODERN_CAPTURE
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100);
#else
        false;
#endif

    internal bool NativePacingActive { get; private set; }
    internal int NativeArrivals => Volatile.Read(ref nativeArrivals);
    internal int Readbacks => Volatile.Read(ref readbacks);

    internal CaptureSelection(GraphicsCaptureItem item, Func<bool>? stillAuthorized = null, BoundWindowIdentity? window = null, bool preferNativePacing = true)
    {
        this.item = item;
        this.stillAuthorized = stillAuthorized;
        this.preferNativePacing = preferNativePacing;
        BoundWindow = window;
        ended = lifetime.Token;
        DisplayName = item.DisplayName;
        item.Closed += OnClosed;
    }

    internal BoundWindowIdentity? BoundWindow { get; }

    internal WindowControlGrant? IssueControlGrant(bool explicitlyAllowed, Func<bool> sessionIsCurrent)
    {
        if (!explicitlyAllowed || BoundWindow is not { } target || !SessionAndSelectionAreCurrent() || !target.IsCurrent())
            return null;
        return new WindowControlGrant(target, SessionAndSelectionAreCurrent, target.IsCurrent);

        bool SessionAndSelectionAreCurrent() =>
            !IsClosed && sessionIsCurrent() && stillAuthorized is not null && stillAuthorized();
    }

    public string DisplayName { get; }
    public bool IsClosed => Volatile.Read(ref closed) != 0;
    public event EventHandler? Closed;

    // Keep the OS capture indicator and capture resources for the lifetime of
    // this approved selection. A timer poll does not restart Windows capture.
    public async Task<CapturePixels?> ReadAsync(CancellationToken cancellationToken) =>
        (await PollAsync(cancellationToken, repeatLast: true).ConfigureAwait(false)).Pixels;

    public Task<CapturePoll> PollAsync(CancellationToken cancellationToken) =>
        PollAsync(cancellationToken, repeatLast: false);

    public Task<CapturePoll> PollFreshAsync(CancellationToken cancellationToken) =>
        PollAsync(cancellationToken, repeatLast: false, waitForNew: true);

    // The persistent capture can be silent on a static window. Ask Windows for a
    // first sample of the same approved item without stopping the existing show.
    public async Task<CapturePoll> PollFirstFrameOfSameWindowAsync(CancellationToken token)
    {
        if (BoundWindow is null || IsClosed || !EnsureAuthorized()) return default;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ended, token);
        using var snapshot = new CaptureSelection(item,
            () => !IsClosed && (stillAuthorized?.Invoke() ?? false), BoundWindow, preferNativePacing: false);
        try { return await snapshot.PollAsync(request.Token).ConfigureAwait(false); }
        catch (COMException) { return new(null, Unchanged: true); }
        catch (InvalidOperationException) { return new(null, Unchanged: true); }
    }

    private async Task<CapturePoll> PollAsync(CancellationToken cancellationToken, bool repeatLast, bool waitForNew = false)
    {
        if (!EnsureAuthorized()) return default;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ended, cancellationToken);
        var token = request.Token;
        await sampling.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => SampleAsync(token, repeatLast, waitForNew), token).ConfigureAwait(false); }
        finally
        {
            sampling.Release();
            if (IsClosed) ReleaseAfterEnd();
        }
    }

    private async Task<CapturePoll> SampleAsync(CancellationToken token, bool repeatLast, bool waitForNew)
    {
        token.ThrowIfCancellationRequested();
        if (!EnsureAuthorized()) return default;
        if (pool is null && !TryStart(token)) return default;

        var activePool = pool!;
        var frame = TakeLatest(activePool);
        if (waitForNew)
        {
            // Discard the buffered sample; only another native arrival can certify input.
            frame?.Dispose();
            frame = null;
        }
        if (frame is null && (!delivered || waitForNew))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(waitForNew ? 200 : 1500));
            try
            {
                do
                {
                    await arrived.WaitAsync(timeout.Token).ConfigureAwait(false);
                    frame = TakeLatest(activePool);
                } while (frame is null);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(null, Unchanged: waitForNew); }
        }

        if (frame is null)
        {
            token.ThrowIfCancellationRequested();
            if (!EnsureAuthorized()) return default;
            if (repeatLast && lastSnapshot is not null)
                return new(lastSnapshot with { Bgra = (byte[])lastSnapshot.Bgra.Clone() });
            return new(null, Unchanged: true);
        }
        SizeInt32 contentSize = frame.ContentSize;
        if (!SameSize(poolSize, contentSize))
        {
            // Resizing discards the old pool contents without stopping the native
            // capture session. Never display undefined edges from a mismatched texture.
            frame.Dispose();
            delivered = false;
            ClearSnapshot();
            if (ValidSize(contentSize))
            {
                activePool.Recreate(device!, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, contentSize);
                poolSize = contentSize;
            }
            return default;
        }

        using (frame)
        using (var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask(token).ConfigureAwait(false))
        {
            if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8 || bitmap.PixelWidth != contentSize.Width ||
                bitmap.PixelHeight != contentSize.Height)
            {
                delivered = false;
                ClearSnapshot();
                return default;
            }

            var bytes = GC.AllocateUninitializedArray<byte>(checked(contentSize.Width * contentSize.Height * 4));
            try
            {
                bitmap.CopyToBuffer(bytes.AsBuffer());
                Interlocked.Increment(ref readbacks);
                if (!EnsureAuthorized())
                {
                    delivered = false;
                    ClearSnapshot();
                    CryptographicOperations.ZeroMemory(bytes);
                    return default;
                }
                token.ThrowIfCancellationRequested();
                var pixels = new CapturePixels(contentSize.Width, contentSize.Height, bytes);
                ClearSnapshot();
                if (repeatLast) lastSnapshot = pixels with { Bgra = (byte[])bytes.Clone() };
                delivered = true;
                return new(pixels);
            }
            catch
            {
                CryptographicOperations.ZeroMemory(bytes);
                throw;
            }
        }
    }

    private bool EnsureAuthorized()
    {
        if (stillAuthorized is null || stillAuthorized()) return true;
        End();
        return false;
    }

    private bool TryStart(CancellationToken token)
    {
        var size = item.Size;
        if (!ValidSize(size)) return false;
        try
        {
            device = GraphicsDevice.Create();
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
            poolSize = size;
            pool.FrameArrived += OnFrameArrived;
            nativeSession = pool.CreateCaptureSession(item);
            nativeSession.IsCursorCaptureEnabled = false;
#if OPSDOCK_MODERN_CAPTURE
            if (preferNativePacing && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            {
                try
                {
                    // Let the compositor pace its dirty updates. Keep full pixels; never
                    // discard the latest frame merely because an intermediate rect was empty.
                    nativeSession.DirtyRegionMode = GraphicsCaptureDirtyRegionMode.ReportOnly;
                    nativeSession.MinUpdateInterval = TimeSpan.FromMilliseconds(500);
                    NativePacingActive = true;
                }
                catch (COMException) { NativePacingActive = false; }
                catch (NotSupportedException) { NativePacingActive = false; }
            }
#endif
            token.ThrowIfCancellationRequested();
            nativeSession.StartCapture();
            return true;
        }
        catch
        {
            ReleaseCapture();
            throw;
        }
    }

    private static Direct3D11CaptureFrame? TakeLatest(Direct3D11CaptureFramePool activePool)
    {
        var frame = activePool.TryGetNextFrame();
        if (frame is null) return null;
        try
        {
            // The pool holds two surfaces. Prefer the newer buffered frame.
            var newer = activePool.TryGetNextFrame();
            if (newer is null) return frame;
            frame.Dispose();
            return newer;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool _, object __)
    {
        Interlocked.Increment(ref nativeArrivals);
        if (IsClosed || arrived.CurrentCount != 0) return;
        try { arrived.Release(); }
        catch (SemaphoreFullException) { }
    }

    private static bool SameSize(SizeInt32 first, SizeInt32 second) =>
        first.Width == second.Width && first.Height == second.Height;

    private void ReleaseAfterEnd()
    {
        if (!sampling.Wait(0)) return; // the in-flight sampler releases promptly on cancellation
        try { ReleaseCapture(); }
        finally { sampling.Release(); }
    }

    private void ClearSnapshot()
    {
        if (lastSnapshot is not null) CryptographicOperations.ZeroMemory(lastSnapshot.Bgra);
        lastSnapshot = null;
    }

    private void ReleaseCapture()
    {
        ClearSnapshot();
        var session = nativeSession;
        var activePool = pool;
        var activeDevice = device;
        nativeSession = null;
        pool = null;
        device = null;
        delivered = false;
        try { session?.Dispose(); }
        finally
        {
            try
            {
                if (activePool is not null)
                {
                    try { activePool.FrameArrived -= OnFrameArrived; }
                    finally { activePool.Dispose(); }
                }
            }
            finally { activeDevice?.Dispose(); }
        }
    }

    private static bool ValidSize(SizeInt32 size) => size.Width > 1 && size.Height > 1
        && (long)size.Width * size.Height <= 16_777_216;

    private void OnClosed(GraphicsCaptureItem _, object __)
    {
        if (End()) Closed?.Invoke(this, EventArgs.Empty);
    }

    private bool End()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return false;
        lifetime.Cancel();
        try { item.Closed -= OnClosed; }
        finally { ReleaseAfterEnd(); }
        return true;
    }

    public void Dispose() => End();
}

internal static class GraphicsDevice
{
    private static readonly Guid DxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");

    public static IDirect3DDevice Create()
    {
        const uint hardware = 1, bgraSupport = 0x20, sdk = 7;
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, hardware, 0, bgraSupport, 0, 0, sdk,
            out var device, out _, out var context));
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in DxgiDevice, out var dxgi));
            try
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var projected));
                try { return MarshalInterface<IDirect3DDevice>.FromAbi(projected); }
                finally { Marshal.Release(projected); }
            }
            finally { Marshal.Release(dxgi); }
        }
        finally { Marshal.Release(context); Marshal.Release(device); }
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(nint adapter, uint type, nint software, uint flags,
        nint levels, uint levelCount, uint sdkVersion, out nint device, out uint selectedLevel, out nint context);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device, out nint projectedDevice);
}
