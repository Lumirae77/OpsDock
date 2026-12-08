using System.Runtime.InteropServices;
using OpsDock.WindowActions;

namespace OpsDock.WindowActions.Wpf;

internal static class CursorNative
{
    [StructLayout(LayoutKind.Sequential)] internal struct Pos { public int X,Y; public readonly Pixel Pixel=>new(X,Y); }
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int L,T,R,B; public readonly PixelRect Region=>new(L,T,R,B); }
    [StructLayout(LayoutKind.Sequential)] internal struct MonitorInfo { public uint Size; public Rect Monitor,Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] internal struct LastInput { public uint Size,Stamp; }
    [StructLayout(LayoutKind.Sequential)] internal struct MouseInput { public int X,Y; public uint Data,Flags,Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct Input { public uint Type; public MouseInput Mouse; }
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] internal static extern nint GetWindowDpiAwarenessContext(nint hwnd);
    [DllImport("user32.dll")] internal static extern nint GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] internal static extern bool AreDpiAwarenessContextsEqual(nint a,nint b);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] internal static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll")] internal static extern nint MonitorFromPoint(Pos p,uint flags);
    [DllImport("user32.dll", EntryPoint="GetMonitorInfoW")] internal static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo mi);
    [DllImport("user32.dll")] internal static extern nint WindowFromPoint(Pos p);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Pos p);
    [DllImport("user32.dll")] internal static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] internal static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll")] internal static extern nint GetMessageExtraInfo();
    [DllImport("user32.dll")] internal static extern uint SendInput(uint count,Input[] entries,int size);
    internal static Pos At(Pixel p)=>new(){X=p.X,Y=p.Y};
    internal static bool Stamp(out uint value) {
        var input=new LastInput{Size=(uint)Marshal.SizeOf<LastInput>()};
        bool ok=GetLastInputInfo(ref input);value=input.Stamp;return ok;
    }
    internal static bool ButtonsUp() {
        foreach(int b in new[]{1,2,4,5,6,16,17,18}) if((GetAsyncKeyState(b)&0x8000)!=0)return false;
        return true;
    }
    internal static Input Tagged(uint flag,uint token)=>new(){Mouse=new(){Flags=flag,Extra=token}};
}