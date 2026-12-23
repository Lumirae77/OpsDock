using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using OpsDock.ScreenView.Capture;

namespace OpsDock.App;

// The Windows shell may host a packaged app in a separate process. Only a
// single visible CoreWindow under the exact user-selected system frame may
// serve as the semantic root; never enumerate/interact with sibling frames.
internal static class HostedWindowRoot
{
    internal static BoundWindowIdentity? TryBind(BoundWindowIdentity host)
    {
        try
        {
            if (Class(host.Handle) != "ApplicationFrameWindow" || !host.IsCurrent() ||
                GetAncestor(host.Handle, 2) != host.Handle ||
                !IsSystemHost(host.Pid) || !SemanticWindowBackend.HasNormalInteractiveToken(host.Pid))
                return null;

            nint candidate = 0;
            int visited = 0;
            bool ambiguous = false;
            EnumChild callback = (hwnd, _) =>
            {
                if (++visited > 256) { ambiguous = true; return false; }
                if (!IsWindowVisible(hwnd) || GetAncestor(hwnd, 2) != host.Handle ||
                    Class(hwnd) != "Windows.UI.Core.CoreWindow") return true;
                if (candidate != 0) { ambiguous = true; return false; }
                candidate = hwnd;
                return true;
            };
            // EnumChildWindows's return value is not a useful success signal.
            _ = EnumChildWindows(host.Handle, callback, 0);
            GC.KeepAlive(callback);
            if (ambiguous || candidate == 0 || !IsChild(host.Handle, candidate) ||
                BoundWindowIdentity.Read(candidate) is not { } child ||
                child.Pid == host.Pid || child.Pid == Environment.ProcessId)
                return null;

            using var owner = Process.GetProcessById(host.Pid);
            using var app = Process.GetProcessById(child.Pid);
            if (owner.SessionId == 0 || app.SessionId != owner.SessionId ||
                !HasPackageIdentity(child.Pid) ||
                !SemanticWindowBackend.HasNormalInteractiveToken(child.Pid, requirePackagedAppContainer: true))
                return null;

            return host.IsCurrent() && child.IsCurrent() &&
                IsChild(host.Handle, child.Handle) && GetAncestor(child.Handle, 2) == host.Handle &&
                Class(child.Handle) == "Windows.UI.Core.CoreWindow" ? child : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception or
            System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    internal static bool IsCurrent(BoundWindowIdentity host, BoundWindowIdentity expected) =>
        TryBind(host) == expected;

    private static string Class(nint hwnd)
    {
        var name = new StringBuilder(128);
        return GetClassName(hwnd, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    private static bool IsSystemHost(int pid)
    {
        using var process = OpenProcess(0x1000, false, pid);
        if (process.IsInvalid) return false;
        var path = new StringBuilder(1024);
        int length = path.Capacity;
        return QueryFullProcessImageName(process, 0, path, ref length) &&
            string.Equals(path.ToString(), Path.Combine(Environment.SystemDirectory, "ApplicationFrameHost.exe"),
                StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasPackageIdentity(int pid)
    {
        using var process = OpenProcess(0x1000, false, pid);
        if (process.IsInvalid) return false;
        uint length = 256;
        var family = new StringBuilder((int)length);
        return GetPackageFamilyName(process, ref length, family) == 0 &&
            length is > 1 and <= 256 && family.Length > 0;
    }

    private delegate bool EnumChild(nint hwnd, nint state);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(nint hwnd, EnumChild callback, nint state);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flag);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassName(nint hwnd, StringBuilder name, int count);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern int GetPackageFamilyName(SafeProcessHandle process, ref uint length, StringBuilder family);
}