using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpsDock.WindowsShell.Desktop;
using Forms = System.Windows.Forms;

namespace OpsDock.App;

internal static class NotepadProof
{
    internal record Evidence(string State, bool Launched, bool Window, bool Input, bool Verified);
    private static readonly string Sample = string.Join("\r\n",Enumerable.Range(1,160).Select(i=>$"OpsDock {i:000}"));
    private const uint TimeoutFlags = 0x22;
    private static nint Message(nint hwnd,uint msg,nint w=0,nint l=0)
    {
        if(SendMessageTimeout(hwnd,msg,w,l,TimeoutFlags,400,out var result)==0)
            throw new IOException("control_timeout");
        return result;
    }

    // Only the fresh classic inbox executable and its one native Edit child qualify.
    // Packaged Notepad redirects to another process and may restore personal tabs.
    internal static Evidence Run(Forms.Screen screen,Func<bool> fresh)
    {
        var shell = new DesktopShell(()=>0);
        bool launched=false, window=false, input=false, cleaned=false;
        Evidence Stop(string step)=>new(step,launched,window,input,false);
        string path=Path.Combine(Environment.SystemDirectory,"notepad.exe");
        if(!fresh() || !shell.DefaultDesktop || !shell.HostForeground) return Stop("local_foreground_required");
        using var process=Process.Start(new ProcessStartInfo(path){UseShellExecute=false});
        if(process is null) return Stop("launch_failed");
        launched=true;
        nint frame=0,edit=0;
        var watch=Stopwatch.StartNew();
        while(!process.HasExited && watch.ElapsedMilliseconds<4500 && fresh())
        {
            process.Refresh();
            frame=process.MainWindowHandle;
            if(frame!=0 && (edit=FindWindowEx(frame,0,"Edit",null))!=0) break;
            Thread.Sleep(50);
        }
        bool Owned()=>frame!=0 && edit!=0 && !process.HasExited && IsWindowVisible(frame) &&
            GetWindowThreadProcessId(frame,out var p)!=0 && p==process.Id &&
            GetWindowThreadProcessId(edit,out var e)!=0 && e==p &&
            GetParent(edit)==frame && FindWindowEx(frame,0,"Edit",null)==edit && FindWindowEx(frame,edit,"Edit",null)==0;
        if(!Owned() || !string.Equals(process.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase))
            return Stop("fresh_classic_notepad_required");
        window=true;
        bool Active()=>fresh() && Owned() && shell.DefaultDesktop && shell.Foreground==frame;
        if(shell.Foreground!=frame && shell.HostForeground) SetForegroundWindow(frame);
        if(!Active()) return Stop("fresh_notepad_needs_focus");
        if(Message(edit,14)!=0) return Stop("editor_not_empty");
        var area=screen.WorkingArea;
        if(!SetWindowPos(frame,0,area.Left+24,area.Top+24,Math.Min(800,area.Width-48),Math.Min(500,area.Height-48),0x14))
            return Stop("placement_failed");
        if(!GetWindowRect(frame,out var box) || box.Left<area.Left || box.Top<area.Top || box.Right>area.Right || box.Bottom>area.Bottom)
            return Stop("monitor_bounds_changed");
        uint dpi=GetDpiForWindow(frame);
        bool Stable()=>Active() && GetDpiForWindow(frame)==dpi && GetWindowRect(frame,out var live) && live.Equals(box);
        string ReadSample()
        {
            if(Message(edit,14)!=Sample.Length) return string.Empty;
            var buffer=new StringBuilder(Sample.Length+1);
            if(ReadText(edit,13,buffer.Capacity,buffer,TimeoutFlags,400,out var count)==0 || count!=Sample.Length)
                return string.Empty;
            return buffer.ToString();
        }
        bool ContainsOnlySample()=>Owned() && ReadSample()==Sample;
        void SetText(string text)
        {
            if(WriteText(edit,12,0,text,TimeoutFlags,400,out var result)==0 || result==0)
                throw new IOException("edit_did_not_accept_text");
        }
        string step="input_unverified";
        bool verified=false;
        try
        {
            if(!Stable() || Message(edit,14)!=0) return Stop("target_changed_before_input");
            input=true;
            SetText(Sample);
            if(Stable() && ContainsOnlySample())
            {
                Message(edit,0xB1,0,0); // EM_SETSEL
                Message(edit,0xB7); // EM_SCROLLCARET
                int before=(int)Message(edit,0xCE);
                if(!Stable()) return Stop("target_changed_before_scroll");
                Message(edit,0xB6,0,5); // EM_LINESCROLL
                int after=(int)Message(edit,0xCE);
                step="scroll_unverified";
                if(after>before && Stable() && ContainsOnlySample())
                {
                    const int point=12|(12<<16); // edit-client pixels, independent of desktop origin
                    int character=(int)Message(edit,0xD7,0,point)&0xffff;
                    if(!Stable() || character<=0) return Stop("caret_target_changed");
                    Message(edit,0x201,1,point);
                    if(Owned()) Message(edit,0x202,0,point);
                    int selection=(int)Message(edit,0xB0);
                    verified=Stable() && (selection&0xffff)==character && (selection>>16)==character;
                    step=verified?$"notepad_verified_{dpi}dpi_rows_{before}_to_{after}_caret_{character}":"caret_unverified";
                }
            }
        }
        finally
        {
            // Preserve any content the user added. Never issue Save, Close or a global key.
            if(input && shell.DefaultDesktop && ContainsOnlySample())
            {
                SetText(string.Empty);
                cleaned=Message(edit,14)==0;
            }
        }
        return new(cleaned?step+"_cleared":step+"_cleanup_unverified",launched,window,input,verified&&cleaned);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern nint FindWindowEx(nint parent,nint after,string cls,string? title);
    [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW")] private static extern nint SendMessageTimeout(nint hwnd,uint msg,nint w,nint l,uint flags,uint timeout,out nint result);
    [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW",CharSet=CharSet.Unicode)] private static extern nint WriteText(nint hwnd,uint msg,nint w,string text,uint flags,uint timeout,out nint result);
    [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW",CharSet=CharSet.Unicode)] private static extern nint ReadText(nint hwnd,uint msg,nint w,StringBuilder text,uint flags,uint timeout,out nint result);
}
