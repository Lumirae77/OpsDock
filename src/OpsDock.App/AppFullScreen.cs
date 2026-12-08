using System.Runtime.InteropServices;
using OpsDock.WindowActions;
using OpsDock.WindowActions.Wpf;
using OpsDock.WindowsShell.Desktop;
using Forms=System.Windows.Forms;

namespace OpsDock.App;

internal static class AppFullScreen
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect {public int L,T,R,B;}
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out Rect frame,int bytes);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd,int index);
    internal static bool? IsFullScreen(AppTarget app,MonitorStamp monitor)
    {
        if(!AppWindowRegistry.StillSame(app)||DwmGetWindowAttribute(app.Handle,9,out var r,16)!=0)return null;
        static bool Near(long a,long b)=>Math.Abs(a-b)<=2;
        return Near(r.L,monitor.X)&&Near(r.T,monitor.Y)&&Near(r.R,(long)monitor.X+monitor.Width)&&
            Near(r.B,(long)monitor.Y+monitor.Height)&&(GetWindowLongW(app.Handle,-16)&0x00C00000)==0;
    }
    internal static async Task<LayoutResult> Set(AppTarget app,MonitorStamp monitor,bool enable,Func<bool> approved)
    {
        if(!approved()||AppTargetPolicy.FullScreenToggle(app.App) is not {} key||IsFullScreen(app,monitor) is not {} current)
            return LayoutResult.Rejected;
        if(current==enable)return LayoutResult.Confirmed;
        if(!AppWindowRegistry.Focus(app)||!approved()||
            WindowLayout.ReadBounds(new(app.Handle,app.Pid,app.ProcessBirth)) is not {} b||
            Forms.Screen.FromHandle(app.Handle).DeviceName!=monitor.Name)return LayoutResult.Rejected;
        var target=new OpsDock.WindowActions.VisualTarget(app.Handle,app.Pid,app.ProcessBirth,b.X,b.Y,b.Width,b.Height,true);
        var backend=new ScopedWindowsInput(target,monitor,approved);
        var sent=await Task.Run(()=>new VisualGestureRunner(backend).Run(key,monitor,target));
        if(sent!=GestureOutcome.DispatchedUnverified)
            return sent==GestureOutcome.Rejected?LayoutResult.Rejected:LayoutResult.RequestedUnverified;
        for(int i=0;i<20;i++)
        {
            if(!approved())break;
            if(IsFullScreen(app,monitor)==enable)return LayoutResult.Confirmed;
            await Task.Delay(45);
        }
        return LayoutResult.RequestedUnverified;
    }
}