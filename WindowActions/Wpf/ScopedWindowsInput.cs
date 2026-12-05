using System.Diagnostics;
using System.Runtime.InteropServices;
using OpsDock.WindowActions;

namespace OpsDock.WindowActions.Wpf;

// An adapter for an already-authorized normal foreground window. This type does not grant authorization,
// choose processes, run in the background, change focus, elevate, or fall back to another window.
public sealed class ScopedWindowsInput(VisualTarget target,MonitorStamp stamp,Func<bool> approved) : IVisualInputBackend
{
    [StructLayout(LayoutKind.Sequential)] private struct Keyboard
        { public ushort Vk,Scan; public uint Flags,Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct Payload
    {
        [FieldOffset(0)] public CursorNative.MouseInput Mouse;
        [FieldOffset(0)] public Keyboard Key;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Entry { public uint Type; public Payload Data; }
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out CursorNative.Rect box);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count,Entry[] input,int size);
    private static readonly int EntrySize=Marshal.SizeOf<Entry>();
    private const uint Up=2,Unicode=4;
    private static bool Send(params Entry[] ev)=>SendInput((uint)ev.Length,ev,EntrySize)==ev.Length;
    private static Entry Mouse(uint flags,int data=0)=>new(){Data=new(){Mouse=new(){Flags=flags,Data=unchecked((uint)data)}}};
    private static Entry Key(ushort vk,ushort scan,uint flags)=>new(){Type=1,Data=new(){Key=new(){Vk=vk,Scan=scan,Flags=flags}}};
    public bool StillAuthorized()
    {
        if(!approved()||!target.Foreground||target.Handle==0||CursorNative.GetForegroundWindow()!=target.Handle||
            CursorNative.GetWindowThreadProcessId(target.Handle,out uint pid)==0||pid!=target.Pid||
            CursorNative.GetDpiForWindow(target.Handle)!=stamp.Dpi||!GetWindowRect(target.Handle,out var box)||
            box.L!=target.X||box.T!=target.Y||(long)box.R-box.L!=target.Width||(long)box.B-box.T!=target.Height)
            return false;
        nint monitor=CursorNative.MonitorFromWindow(target.Handle,0);
        var info=new CursorNative.MonitorInfo{Size=(uint)Marshal.SizeOf<CursorNative.MonitorInfo>()};
        if(monitor==0||!CursorNative.GetMonitorInfo(monitor,ref info)||info.Monitor.L!=stamp.X||info.Monitor.T!=stamp.Y||
           (long)info.Monitor.R-info.Monitor.L!=stamp.Width||(long)info.Monitor.B-info.Monitor.T!=stamp.Height)
            return false;
        try
        {
            using var p=Process.GetProcessById(target.Pid);
            return p.StartTime.ToUniversalTime().Ticks==target.ProcessBirth;
        }
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
    public bool HitsTarget(int x,int y)
    {
        var hit=CursorNative.WindowFromPoint(new(){X=x,Y=y});
        return hit==target.Handle||hit!=0&&GetAncestor(hit,2)==target.Handle;
    }

    private (int X,int Y)? ownedCursor;
    public FramePoint? LastPointer=>ownedCursor is {} p?new(p.X,p.Y):null;
    public bool MoveTo(int x,int y)
    {
        if(!StillAuthorized()||!HitsTarget(x,y)||!CursorNative.GetCursorPos(out var prev)||
           ownedCursor is {} anchor && (anchor.X!=prev.X||anchor.Y!=prev.Y))return false;
        if(!CursorNative.SetCursorPos(x,y)||!CursorNative.GetCursorPos(out var now)||now.X!=x||now.Y!=y)return false;
        ownedCursor=(x,y);return true;
    }
    private bool PointerValid()=>StillAuthorized()&&ownedCursor is {} p&&CursorNative.GetCursorPos(out var cursor)&&
        cursor.X==p.X&&cursor.Y==p.Y&&HitsTarget(p.X,p.Y);
    public bool MouseDown(MouseSide button)=>button is MouseSide.Left or MouseSide.Right&&PointerValid()&&CursorNative.ButtonsUp()&&Send(Mouse(button==MouseSide.Left?2u:8u));
    public bool MouseUp(MouseSide button)=>button is MouseSide.Left or MouseSide.Right&&Send(Mouse(button==MouseSide.Left?4u:16u));
    public bool Wheel(int steps)=>steps is >=-6 and <=6 and not 0&&PointerValid()&&CursorNative.ButtonsUp()&&Send(Mouse(0x800,steps*120));
    public bool KeyDown(int key)=>StillAuthorized()&&(CursorNative.GetAsyncKeyState(key)&0x8000)==0&&Send(Key((ushort)key,0,0));
    public bool KeyUp(int key)=>Send(Key((ushort)key,0,Up));
    public bool SendUnicode(string value)
    {
        if(!StillAuthorized()||!CursorNative.ButtonsUp()||value.Length is <1 or >512)return false;
        // Some RichEdit/TSF providers coalesce a large VK_PACKET batch. Submit one UTF-16
        // scalar unit at a time, keeping each down/up pair together and rechecking the target.
        foreach(char ch in value)
        {
            if(!StillAuthorized())return false;
            var up=Key(0,ch,Unicode|Up);
            uint count=SendInput(2,[Key(0,ch,Unicode),up],EntrySize);
            if(count!=2){if(count==1)Send(up);return false;}
            Thread.Sleep(20);
        }
        return true;
    }
}