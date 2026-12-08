using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpsDock.ScreenView.Capture;
using OpsDock.WindowActions;
using OpsDock.WindowActions.Wpf;
using OpsDock.WindowsShell.Desktop;

namespace OpsDock.App;

// One explicitly approved left click based on one trusted whole-window WGC frame.
// No transport, window activation, keyboard, clipboard, or capture-source selection.
internal static class BoundScreenClick
{
    private static readonly DesktopShell Desktop = new(() => 0);
    private static readonly TimeProvider Time = TimeProvider.System;
    private static readonly TimeSpan WitnessLifetime = TimeSpan.FromSeconds(60);
    private const int PixelLimit = 3_900_000;

    internal readonly record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        internal long Width => (long)Right - Left;
        internal long Height => (long)Bottom - Top;
        internal bool IsSane => Width is > 0 and <= int.MaxValue && Height is > 0 and <= int.MaxValue;
        internal bool Holds(Rect other) => IsSane && other.IsSane && other.Left >= Left && other.Top >= Top &&
            other.Right <= Right && other.Bottom <= Bottom;
        internal bool Holds(long x, long y) => IsSane && x >= Left && x < Right && y >= Top && y < Bottom;
    }

    internal readonly record struct Geometry(
        BoundWindowIdentity Identity, Rect Capture, Rect Window, Rect Client, Rect Monitor,
        string MonitorName, uint Dpi);

    internal sealed class Snapshot
    {
        // Used only by the local capture frontend; callers cannot get a Snapshot from RPC data.
        internal Snapshot(Geometry geometry, long capturedAt)
        {
            Geometry = geometry;
            Timestamp = capturedAt;
        }
        internal Geometry Geometry { get; }
        internal long Timestamp { get; }
    }

    internal sealed class Witness
    {
        private int taken;
        internal Witness(BoundScreenControl.Target target, Snapshot snapshot, long frameVersion,
            int width, int height, string frameHash)
        {
            Target = target;
            Snapshot = snapshot;
            Version = frameVersion;
            Width = width;
            Height = height;
            FrameSha256 = frameHash;
        }
        internal Guid Id { get; } = Guid.NewGuid();
        internal long Version { get; }
        internal int Width { get; }
        internal int Height { get; }
        internal string FrameSha256 { get; }
        internal BoundScreenControl.Target Target { get; }
        internal Snapshot Snapshot { get; }
        internal bool ActiveInTime => Time.GetElapsedTime(Snapshot.Timestamp) < WitnessLifetime;
        internal bool Take() => Interlocked.Exchange(ref taken, 1) == 0;
    }

    // Call immediately before requesting a fresh, uncropped WGC frame from the
    // approved BoundWindowCapture for exactly this selected HWND. If the bound
    // window is not foreground, wait for the user rather than activating it.
    internal static Snapshot? TrySnapshot(BoundScreenControl.Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var started = Time.GetTimestamp();
        return InPhysicalDpi(() => ReadGeometry(target)) is { } geometry ? new Snapshot(geometry, started) : null;
    }

    // Local capture API only. Never construct a witness from the remote crop,
    // a file, an already cached frame, or partially rendered pixels.
    internal static Witness? TryFreeze(BoundScreenControl.Target target, Snapshot snapshot,
        CapturePixels fullFrame, long frameVersion)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(fullFrame);
        if (snapshot.Geometry.Identity != target.Identity || frameVersion <= 0 ||
            Time.GetElapsedTime(snapshot.Timestamp) >= WitnessLifetime ||
            fullFrame.Width <= 0 || fullFrame.Height <= 0 ||
            (long)fullFrame.Width * fullFrame.Height > PixelLimit ||
            fullFrame.Bgra.LongLength != (long)fullFrame.Width * fullFrame.Height * 4 ||
            !HasExactFrameSize(snapshot.Geometry, fullFrame.Width, fullFrame.Height) ||
            InPhysicalDpi(() => ReadGeometry(target)) != snapshot.Geometry)
            return null;

        var hash = Convert.ToHexString(SHA256.HashData(fullFrame.Bgra));
        return Time.GetElapsedTime(snapshot.Timestamp) < WitnessLifetime && InPhysicalDpi(() => ReadGeometry(target)) == snapshot.Geometry
            ? new Witness(target, snapshot, frameVersion, fullFrame.Width, fullFrame.Height, hash)
            : null;
    }

    // consumeLocalApproval must atomically consume approval of this version/witness
    // and exact point. stillAllowed must verify the live local selection/grant
    // AND the current full-frame version+fingerprint on every invocation. Neither
    // may infer approval from a request, a tool response, or a stale UI state.
    internal static GestureOutcome Run(Witness witness, long version, int x, int y,
        Func<Witness, FramePoint, bool> consumeLocalApproval, Func<Witness, bool> stillAllowed, int wheel = 0, bool right = false, string? text = null, bool copy = false, FramePoint? dragEnd = null, string? navigationKey = null, nint navigationFocus = 0)
    {
        ArgumentNullException.ThrowIfNull(witness);
        ArgumentNullException.ThrowIfNull(consumeLocalApproval);
        ArgumentNullException.ThrowIfNull(stillAllowed);
        return InPhysicalDpi<GestureOutcome>(() => RunAtPhysicalDpi(witness, version, x, y, consumeLocalApproval, stillAllowed, wheel, right, text, copy, dragEnd, navigationKey, navigationFocus))
            ?? GestureOutcome.Rejected;
    }

    private static GestureOutcome RunAtPhysicalDpi(Witness witness, long version, int x, int y,
        Func<Witness, FramePoint, bool> consumeLocalApproval, Func<Witness, bool> stillAllowed, int wheel, bool right, string? text, bool copy, FramePoint? dragEnd, string? navigationKey, nint navigationFocus)
    {
        if ((copy && text is null) || (text is not null && (right || wheel != 0 ||
            !(copy ? BoundScreenCommandPipe.IsCopyText(text) : BoundScreenCommandPipe.IsPlainText(text)))) || wheel is < -3 or > 3 || (right && wheel != 0) || !witness.Take() || witness.Version != version || !witness.ActiveInTime ||
            !TryMap(witness.Snapshot.Geometry, witness.Width, witness.Height, x, y, out var point))
            return GestureOutcome.Rejected;

        ushort vk = BoundScreenCommandPipe.NavigationVirtualKey(navigationKey);
        if (navigationKey is not null && (vk == 0 || navigationFocus == 0 || dragEnd is not null ||
            copy || text is not null || right || wheel != 0))
            return GestureOutcome.Rejected;
        var geometry = witness.Snapshot.Geometry;
        FramePoint destination = default;
        if (dragEnd is { } end && (copy || text is not null || right || wheel != 0 ||
            !BoundScreenCommandPipe.ValidDragDistance(x, y, end.X, end.Y) ||
            !TryMap(geometry, witness.Width, witness.Height, end.X, end.Y, out destination)))
            return GestureOutcome.Rejected;
        var field = text is null || copy ? null : BoundTextField.Find(geometry.Identity.Pid, point.X, point.Y);
        if (text is not null && !copy && field is null) return GestureOutcome.Rejected;
        bool ApprovedNow() =>
            witness.ActiveInTime && ReadGeometry(witness.Target) == geometry &&
            Safe(() => stillAllowed(witness)) &&
            (text is null || copy || BoundTextField.StillFocused(field!, geometry.Identity.Pid, point.X, point.Y));
        if (!ApprovedNow()) return GestureOutcome.Rejected;
        var monitor = new MonitorStamp(geometry.MonitorName, geometry.Monitor.Left, geometry.Monitor.Top,
            (int)geometry.Monitor.Width, (int)geometry.Monitor.Height, geometry.Dpi);
        var visual = new VisualTarget(geometry.Identity.Handle, geometry.Identity.Pid,
            geometry.Identity.StartTimeUtcTicks, geometry.Window.Left, geometry.Window.Top,
            (int)geometry.Window.Width, (int)geometry.Window.Height, Foreground: true);

        var backend = new ScopedWindowsInput(visual, monitor, ApprovedNow);
        if (!backend.StillAuthorized() || !backend.HitsTarget(point.X, point.Y) ||
            (dragEnd is not null && !backend.HitsTarget(destination.X, destination.Y)) ||
            !Safe(() => consumeLocalApproval(witness, new FramePoint(x, y))))
            return GestureOutcome.Rejected;

        if (navigationKey is not null)
            return backend.TapNavigation(vk, navigationFocus) ? GestureOutcome.DispatchedUnverified : GestureOutcome.Rejected;

        if (copy && text is not null)
        {
            if (!ApprovedNow()) return GestureOutcome.Rejected;
            return BoundClipboard.TryCopy(text) ? GestureOutcome.DispatchedUnverified : GestureOutcome.DispatchFailed;
        }

        var relative = new FramePoint(point.X - monitor.X, point.Y - monitor.Y);
        VisualGesture gesture = dragEnd is not null
            ? new VisualGesture.Drag(relative,
                new FramePoint(destination.X - monitor.X, destination.Y - monitor.Y), MouseSide.Left)
            : text is not null ? new VisualGesture.Text(text) : wheel == 0 ? new VisualGesture.Click(relative, right ? MouseSide.Right : MouseSide.Left) :
            new VisualGesture.Scroll(relative, wheel);
        return new VisualGestureRunner(backend).Run(gesture, monitor, visual);
    }

    private static T? InPhysicalDpi<T>(Func<T?> action) where T : struct
    {
        nint required = (nint)(-4);
        if (AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), required)) return action();
        nint previous = SetThreadDpiAwarenessContext(required);
        if (previous == 0) return null;
        try { return AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), required) ? action() : null; }
        finally { _ = SetThreadDpiAwarenessContext(previous); }
    }

    private static bool Safe(Func<bool> callback)
    {
        try { return callback(); }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static bool HasExactFrameSize(Geometry snapshot, int width, int height) =>
        snapshot.Capture.IsSane && snapshot.Window.Holds(snapshot.Capture) &&
        snapshot.Capture.Holds(snapshot.Client) && snapshot.Monitor.Holds(snapshot.Capture) &&
        snapshot.Capture.Width == width && snapshot.Capture.Height == height;

    internal static bool TryMap(Geometry snapshot, int width, int height, int x, int y, out FramePoint physical)
    {
        physical = default;
        if (!HasExactFrameSize(snapshot, width, height) || x < 0 || y < 0 || x >= width || y >= height)
            return false;
        long px = (long)snapshot.Capture.Left + x, py = (long)snapshot.Capture.Top + y;
        if (!snapshot.Client.Holds(px, py) || !snapshot.Window.Holds(px, py) ||
            !snapshot.Monitor.Holds(px, py) || px is < int.MinValue or > int.MaxValue ||
            py is < int.MinValue or > int.MaxValue)
            return false;
        physical = new FramePoint((int)px, (int)py);
        return true;
    }

    private static Geometry? ReadGeometry(BoundScreenControl.Target target)
    {
        var handle = target.Identity.Handle;
        // GetWindowRect is DPI-virtualized except in a per-monitor aware context;
        // DWM extended frame bounds are physical on the other hand. Never mix them.
        if (handle == 0 || !AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), (nint)(-4)) ||
            !Desktop.DefaultDesktop || GetForegroundWindow() != handle || !target.IsCurrent() ||
            DwmGetWindowAttribute(handle, 9, out var capture, Marshal.SizeOf<NativeRect>()) != 0 ||
            !GetWindowRect(handle, out var window) || !GetClientRect(handle, out var client))
            return null;

        var clientStart = new NativePoint { X = client.Left, Y = client.Top };
        var clientEnd = new NativePoint { X = client.Right, Y = client.Bottom };
        if (!ClientToScreen(handle, ref clientStart) || !ClientToScreen(handle, ref clientEnd)) return null;
        var dpi = GetDpiForWindow(handle);
        var monitor = MonitorFromWindow(handle, 0);
        if (dpi == 0 || monitor == 0) return null;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Name = string.Empty };
        if (!GetMonitorInfo(monitor, ref info) || string.IsNullOrWhiteSpace(info.Name) ||
            GetForegroundWindow() != handle || !target.Identity.IsCurrent()) return null;

        var clientBox = new Rect(clientStart.X, clientStart.Y, clientEnd.X, clientEnd.Y);
        var result = new Geometry(target.Identity, capture.Geometry, window.Geometry, clientBox,
            info.Bounds.Geometry, info.Name, dpi);
        // Reject spanning/offscreen windows: no inferred monitor origin and
        // no mapping through a cropped desktop frame.
        return result.Window.Holds(result.Capture) && result.Capture.Holds(result.Client) &&
            result.Monitor.Holds(result.Capture) ? result : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        internal readonly Rect Geometry => new(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Bounds, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out NativeRect result, int size);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint value);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AreDpiAwarenessContextsEqual(nint first, nint second);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect result);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hwnd, out NativeRect result);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint hwnd, ref NativePoint point);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo result);
}

