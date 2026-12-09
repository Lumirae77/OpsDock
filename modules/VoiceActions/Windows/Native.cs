using System.Runtime.InteropServices;
using System.Text;
using OpsDock.VoiceActions;

namespace OpsDock.VoiceActions.Windows;

internal static class Native
{
    internal delegate bool Visit(nint handle,nint data);
    [StructLayout(LayoutKind.Sequential)] internal struct Pos {public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] private struct Rect {public int L,T,R,B;public readonly Region Area=>new(L,T,R,B);}
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo {public uint Size;public Rect Monitor,Work;public uint Flags;}
    [StructLayout(LayoutKind.Sequential)] private struct FlashInfo {public uint Size;public nint Window;public uint Flags,Count,Timeout;}
    [DllImport("kernel32.dll")] internal static extern nint OpenProcess(uint rights,bool inherit,uint pid);
    [DllImport("kernel32.dll")] internal static extern bool CloseHandle(nint p);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern int GetPackageFamilyName(nint p,ref uint n,StringBuilder name);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(Visit cb,nint data);
    [DllImport("user32.dll")] internal static extern bool EnumChildWindows(nint h,Visit cb,nint data);
    [DllImport("user32.dll")] internal static extern nint GetAncestor(nint h,uint flag);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(nint h,int cmd);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] internal static extern nint WindowFromPoint(Pos p);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll",EntryPoint="GetClassNameW",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint h,StringBuilder name,int cap);
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint h);
    [DllImport("user32.dll")] private static extern nint GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(nint a,nint b);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint h,out Rect r);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint h,ref Pos p);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint h,uint how);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint h,ref MonitorInfo info);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint h,uint attribute,out uint value,uint n);
    internal static bool ChildVisible(nint h)=>h!=0&&IsWindow(h)&&IsWindowVisible(h);
    internal static bool Visible(nint h)=>h!=0&&IsWindow(h)&&IsWindowVisible(h)&&!IsIconic(h)&&
        DwmGetWindowAttribute(h,14,out var cloaked,4)==0&&cloaked==0;
    internal static bool Pid(nint handle,out uint pid)=>GetWindowThreadProcessId(handle,out pid)!=0&&pid!=0;
    internal static string Class(nint h){var s=new StringBuilder(160);return GetClassName(h,s,s.Capacity)>0?s.ToString():"";}
    internal static void Flash(nint h){var f=new FlashInfo{Size=(uint)Marshal.SizeOf<FlashInfo>(),Window=h,Flags=3,Count=3};FlashWindowEx(ref f);}
    internal static bool Layout(nint handle,out (nint Monitor,uint Dpi,Region Area,Region Client) frame)
    {
        frame=default;
        if(!AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(),new nint(-4))||!GetClientRect(handle,out var c))return false;
        var a=new Pos {X=c.L,Y=c.T};var b=new Pos{X=c.R,Y=c.B};
        if(!ClientToScreen(handle,ref a)||!ClientToScreen(handle,ref b))return false;
        nint m=MonitorFromWindow(handle,0);uint dpi=GetDpiForWindow(handle);
        var mi=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>()};
        if(m==0||dpi==0||!GetMonitorInfo(m,ref mi))return false;
        var client=new Region(a.X,a.Y,b.X,b.Y);
        if(!mi.Monitor.Area.Covers(client))return false;
        frame=(m,dpi,mi.Monitor.Area,client);return true;
    }
}