using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;

namespace OpsDock.ScreenView.Capture;

// This identity can be paired with an input grant. A title alone never identifies an input target.
public readonly record struct BoundWindowIdentity(nint Handle, int Pid, long StartTimeUtcTicks)
{
    public static BoundWindowIdentity? Read(nint window)
    {
        if (window == 0 || !IsWindow(window) || !IsWindowVisible(window) || IsIconic(window)) return null;
        GetWindowThreadProcessId(window, out uint raw);
        if (raw is 0 or > int.MaxValue) return null;
        try
        {
            using var process = Process.GetProcessById((int)raw);
            var identity = new BoundWindowIdentity(window, (int)raw, process.StartTime.ToUniversalTime().Ticks);
            GetWindowThreadProcessId(window, out var rechecked);
            return rechecked == raw && IsWindow(window) ? identity : null;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    public bool IsCurrent() => Read(Handle) == this;

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}

public static class BoundWindowCapture
{
    // Only call after a user has explicitly selected and approved this exact HWND.
    public static CaptureSelection OpenAfterConsent(BoundWindowIdentity window, Func<bool> consent, bool preferNativePacing = true)
    {
        if (!consent() || !window.IsCurrent()) throw new UnauthorizedAccessException("Window consent is absent or stale");
        if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("Windows Graphics Capture unavailable");
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        Guid iid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        var abi = interop.CreateForWindow(window.Handle, in iid);
        try
        {
            if (!consent() || !window.IsCurrent()) throw new UnauthorizedAccessException("Window identity changed");
            return new CaptureSelection(GraphicsCaptureItem.FromAbi(abi), () => consent() && window.IsCurrent(), window, preferNativePacing);
        }
        finally { Marshal.Release(abi); }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint hwnd, in Guid iid);
    }
}
