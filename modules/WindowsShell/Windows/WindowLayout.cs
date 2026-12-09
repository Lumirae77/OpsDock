using System.Diagnostics;
using System.Runtime.InteropServices;
using OpsDock.WindowsShell;

namespace OpsDock.WindowsShell.Desktop;

public readonly record struct WindowIdentity(nint Handle,int Pid,long ProcessBirth);
public enum LayoutResult { Confirmed, Rejected, RequestedUnverified }

public static class WindowLayout
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect
    {
        public int L,T,R,B;
        public readonly PixelBox? Box=>R>L&&B>T&&(long)R-L<=int.MaxValue&&(long)B-T<=int.MaxValue
            ?new PixelBox(L,T,R-L,B-T):null;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct MonitorInfo
    {
        public uint Size; public Rect Rect,Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
    }
    private delegate bool MonitorCallback(nint monitor,nint dc,nint rect,nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc,nint bounds,MonitorCallback callback,nint data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor,int type,out uint x,out uint y);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out Rect box);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd,int action);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);

    public static WindowIdentity? Identify(nint hwnd)
    {
        if(hwnd==0||GetAncestor(hwnd,2)!=hwnd||!IsWindowVisible(hwnd)||GetWindowThreadProcessId(hwnd,out uint pid)==0||pid>int.MaxValue)return null;
        try
        {
            using var p=Process.GetProcessById((int)pid);
            using var self=Process.GetCurrentProcess();
            if(p.SessionId!=self.SessionId||p.HasExited)return null;
            return new(hwnd,(int)pid,p.StartTime.ToUniversalTime().Ticks);
        }
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return null;}
    }
    private static DisplaySpace? Monitor(nint hwnd)
    {
        var info=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>(),Name=string.Empty};
        if(hwnd==0||!GetMonitorInfo(hwnd,ref info)||info.Work.Box is not {} work||
           GetDpiForMonitor(hwnd,0,out uint dpi,out _)!=0||dpi==0)return null;
        return new(info.Name,work,dpi,(info.Flags&1)!=0);
    }
    public static DisplaySpace[] Displays()
    {
        var found=new List<DisplaySpace>();
        MonitorCallback visit=(monitor,_,_,_)=>{if(Monitor(monitor) is {} item)found.Add(item);return true;};
        if(!EnumDisplayMonitors(0,0,visit,0))return [];
        GC.KeepAlive(visit);return [..found];
    }
    public static WindowMode ReadMode(WindowIdentity id)=>IsIconic(id.Handle)?WindowMode.Minimized:IsZoomed(id.Handle)?WindowMode.Maximized:WindowMode.Normal;
    public static PixelBox? ReadBounds(WindowIdentity id)=>Identify(id.Handle)==id&&GetWindowRect(id.Handle,out var box)?box.Box:null;

    public static LayoutResult Run(WindowIdentity id,WindowPlacementAction kind,Func<bool> approved,
        string? monitorName=null,int? x=null,int? y=null)
    {
        var desktop=new DesktopShell(()=>0);
        bool Bound()=>approved()&&desktop.DefaultDesktop&&Identify(id.Handle)==id;
        if(!Bound())return LayoutResult.Rejected;
        LayoutResult Wait(Func<bool> done)
        {
            for(int i=0;i<20;i++){if(!Bound())return LayoutResult.RequestedUnverified;if(done())return LayoutResult.Confirmed;Thread.Sleep(35);}
            return LayoutResult.RequestedUnverified;
        }
        if(kind is WindowPlacementAction.Minimize or WindowPlacementAction.Maximize or WindowPlacementAction.Restore)
        {
            if(monitorName is not null||x is not null||y is not null)return LayoutResult.Rejected;
            var want=kind switch{WindowPlacementAction.Minimize=>WindowMode.Minimized,WindowPlacementAction.Maximize=>WindowMode.Maximized,_=>WindowMode.Normal};
            if(ReadMode(id)==want)return LayoutResult.Confirmed;
            int value=want switch{WindowMode.Minimized=>6,WindowMode.Maximized=>3,_=>9};
            return ShowWindowAsync(id.Handle,value)?Wait(()=>ReadMode(id)==want):LayoutResult.RequestedUnverified;
        }
        if(kind is not (WindowPlacementAction.MoveWithin or WindowPlacementAction.MoveAcross) || ReadMode(id)!=WindowMode.Normal)
            return LayoutResult.Rejected;
        if(Monitor(MonitorFromWindow(id.Handle,0)) is not {} from||ReadBounds(id) is not {} bounds)return LayoutResult.Rejected;
        DisplaySpace to=from;
        if(kind==WindowPlacementAction.MoveAcross)
        {
            var selected=Displays().Where(s=>s.Name==monitorName).ToArray();
            if(selected is not [var monitor])return LayoutResult.Rejected;
            to=monitor;
        }
        else if(monitorName is not null&&monitorName!=from.Name)return LayoutResult.Rejected;
        if(Placement.Destination(bounds,from,to,kind,x,y) is not {} target||!Bound()||
            !Displays().Contains(to)||Monitor(MonitorFromWindow(id.Handle,0))!=from)return LayoutResult.Rejected;
        if(!SetWindowPos(id.Handle,0,target.X,target.Y,target.Width,target.Height,0x14))
            return LayoutResult.RequestedUnverified; // no activation or z-order changes
        return Wait(()=>Monitor(MonitorFromWindow(id.Handle,0))==to&&ReadBounds(id) is {} actual&&
            Math.Abs((long)actual.X-target.X)<=12&&Math.Abs((long)actual.Y-target.Y)<=12&&
            actual.X>=to.Work.X-12&&actual.Y>=to.Work.Y-12&&actual.Right<=to.Work.Right+12&&actual.Bottom<=to.Work.Bottom+12);
    }
}