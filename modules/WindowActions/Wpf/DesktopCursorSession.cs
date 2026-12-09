using System.Runtime.InteropServices;
using OpsDock.WindowActions;

namespace OpsDock.WindowActions.Wpf;

// Remembers the pointer only for an active explicitly requested multi-step session.
public sealed class DesktopCursorSession
{
    private readonly SessionPointerReturn policy=new();
    private nint originMonitor;
    public bool Moved {get;private set;}
    private CursorNative.MonitorInfo physicalOrigin;
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(CursorNative.Pos point,uint flags);
    private static bool Snapshot(out CursorNative.Pos point,out uint stamp)
    {
        stamp=0;return CursorNative.GetCursorPos(out point)&&CursorNative.Stamp(out stamp);
    }
    private static bool ReadMonitor(nint h,out CursorNative.MonitorInfo info)
    {
        info=new(){Size=(uint)Marshal.SizeOf<CursorNative.MonitorInfo>()};
        return h!=0&&CursorNative.GetMonitorInfo(h,ref info);
    }
    private static bool BoundsMatch(CursorNative.MonitorInfo a,CursorNative.MonitorInfo b)=>
        a.Monitor.L==b.Monitor.L&&a.Monitor.R==b.Monitor.R&&a.Monitor.T==b.Monitor.T&&a.Monitor.B==b.Monitor.B;

    public bool Before(bool pointer)
    {
        if(!Snapshot(out var pt,out var stamp)||!CursorNative.ButtonsUp()){policy.Invalidate();return false;}
        if(pointer&&originMonitor==0)
        {
            originMonitor=MonitorFromPoint(pt,0);
            if(!ReadMonitor(originMonitor,out physicalOrigin)){policy.Invalidate();return false;}
        }
        policy.Begin(new(pt.X,pt.Y),stamp,pointer);
        return policy.CanContinue;
    }
    public void After(bool pointer,FramePoint? sent)
    {
        if(!Snapshot(out var pt,out var stamp)||!CursorNative.ButtonsUp()){policy.Invalidate();return;}
        if(pointer&&sent is not null)Moved=true;
        policy.EndMove(new(pt.X,pt.Y),sent,stamp,pointer);
    }
    public bool Finish(bool desktopOK)
    {
        if(!Snapshot(out var last,out var stamp))return false;
        bool originalDisplay=ReadMonitor(originMonitor,out var finalOrigin)&&BoundsMatch(physicalOrigin,finalOrigin);
        if(policy.Restore(new(last.X,last.Y),stamp,CursorNative.ButtonsUp(),desktopOK,originalDisplay) is not {} start)
            return false;
        return Snapshot(out var current,out var currentStamp)&&current.X==last.X&&current.Y==last.Y&&currentStamp==stamp&&
            CursorNative.ButtonsUp()&&MonitorFromPoint(new(){X=start.X,Y=start.Y},0)==originMonitor&&
            CursorNative.SetCursorPos(start.X,start.Y)&&CursorNative.GetCursorPos(out var end)&&end.X==start.X&&end.Y==start.Y;
    }
}
