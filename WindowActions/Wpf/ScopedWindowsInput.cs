using Microsoft.Win32.SafeHandles;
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
    [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public CursorNative.Rect CaretRect;
    }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    // Refuse separate popups, menu loops, move/resize and mouse capture.
    public static nint NavigationFocus(nint window)
    {
        if (window == 0 || CursorNative.GetForegroundWindow() != window) return 0;
        var thread = CursorNative.GetWindowThreadProcessId(window, out uint pid);
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info) || info.Active != window ||
            (info.Flags & ~1u) != 0 || info.Capture != 0 || info.MenuOwner != 0 || info.Focus == 0 ||
            CursorNative.GetWindowThreadProcessId(info.Focus, out var focusPid) == 0 || focusPid != pid ||
            (info.Focus != window && GetAncestor(info.Focus, 2) != window))
            return 0;
        return info.Focus;
    }

    public bool TapNavigation(ushort vk, nint focus)
    {
        if (vk is not (0x09 or 0x1B or >= 0x25 and <= 0x28) || focus == 0 ||
            !StillAuthorized() || !CursorNative.ButtonsUp() || NavigationFocus(target.Handle) != focus)
            return false;
        foreach (int key in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, (int)vk })
            if ((CursorNative.GetAsyncKeyState(key) & 0x8000) != 0) return false;
        if (CursorNative.GetForegroundWindow() != target.Handle) return false;
        uint flags = vk is >= 0x25 and <= 0x28 ? 1u : 0u;
        var up = Key(vk, 0, flags | Up);
        uint count = SendInput(2, [Key(vk, 0, flags), up], EntrySize);
        if (count == 1) Send(up);
        return count == 2;
    }

    private static readonly int EntrySize=Marshal.SizeOf<Entry>();
    private const uint Up=2,Unicode=4;
    private static bool Send(params Entry[] ev)=>SendInput((uint)ev.Length,ev,EntrySize)==ev.Length;
    private static Entry Mouse(uint flags,int data=0)=>new(){Data=new(){Mouse=new(){Flags=flags,Data=unchecked((uint)data)}}};
    private static Entry Key(ushort vk,ushort scan,uint flags)=>new(){Type=1,Data=new(){Key=new(){Vk=vk,Scan=scan,Flags=flags}}};
    private static FramePoint? CursorPosition() =>
        CursorNative.GetCursorPos(out var point) ? new(point.X, point.Y) : null;
    private FramePoint? expectedCursor=CursorPosition();
    private bool cancelled;
    private bool CursorUnchanged()
    {
        if (expectedCursor is null || CursorPosition()!=expectedCursor) cancelled=true;
        return !cancelled;
    }
    public string? FirstRejection { get; private set; }
    private bool Reject(string reason) { FirstRejection ??= reason; return false; }
    public bool StillAuthorized()
    {
        if(!CursorUnchanged())return Reject("cursor_changed");
        if(!approved())return Reject("scope_inactive");
        if(!target.Foreground||target.Handle==0||CursorNative.GetForegroundWindow()!=target.Handle)
            return Reject("focus_changed");
        if(CursorNative.GetWindowThreadProcessId(target.Handle,out uint pid)==0||pid!=target.Pid)
            return Reject("window_process_changed");
        if(CursorNative.GetDpiForWindow(target.Handle)!=stamp.Dpi)return Reject("dpi_changed");
        if(!GetWindowRect(target.Handle,out var box)||
            box.L!=target.X||box.T!=target.Y||(long)box.R-box.L!=target.Width||(long)box.B-box.T!=target.Height)
            return Reject("window_bounds_changed");
        nint monitor=CursorNative.MonitorFromWindow(target.Handle,0);
        var info=new CursorNative.MonitorInfo{Size=(uint)Marshal.SizeOf<CursorNative.MonitorInfo>()};
        if(monitor==0||!CursorNative.GetMonitorInfo(monitor,ref info)||info.Monitor.L!=stamp.X||info.Monitor.T!=stamp.Y||
           (long)info.Monitor.R-info.Monitor.L!=stamp.Width||(long)info.Monitor.B-info.Monitor.T!=stamp.Height)
            return Reject("monitor_bounds_changed");
        try
        {
            using var p=Process.GetProcessById(target.Pid);
            return p.StartTime.ToUniversalTime().Ticks==target.ProcessBirth||Reject("process_birth_changed");
        }
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {return Reject("process_identity_unavailable");}
    }
    public bool HitsTarget(int x,int y)
    {
        var hit=CursorNative.WindowFromPoint(new(){X=x,Y=y});
        return hit==target.Handle||hit!=0&&GetAncestor(hit,2)==target.Handle;
    }

    private (int X,int Y)? ownedCursor;
    public FramePoint? LastPointer=>ownedCursor is {} p?new(p.X,p.Y):null;
    private MouseSide? pressedHere;
    public bool MoveTo(int x,int y)
    {
        if(!StillAuthorized()||!HitsTarget(x,y)||expectedCursor is not {} start) return false;
        var targetPoint = new FramePoint(x,y);
        // Drag is eased by VisualGestureRunner. Do not introduce nested delays while holding a button.
        if (pressedHere is not null) return Step(targetPoint);
        if (!CursorNative.ButtonsUp()) return Reject("pointer_button_held");
        var path = CursorGlide.TimedPlan(start, targetPoint);
        int startAt = 0;
        // Never glide over unrelated windows. If the cursor starts outside, enter at the first
        // point of the final contiguous segment belonging to the authorized window.
        for(int i=0;i<path.Length;i++)
            if (!HitsTarget(path[i].Point.X,path[i].Point.Y)) startAt=i+1;
        if (startAt >= path.Length) return Reject("cursor_target_obscured");
        using var timer = TryHighResolutionTimer();
        var clock = Stopwatch.StartNew();
        int offset = startAt == 0 ? 0 : path[startAt].OffsetMilliseconds;
        for (int i=startAt;i<path.Length;i++)
        {
            WaitForSample(clock, path[i].OffsetMilliseconds - offset, timer);
            if (!CursorNative.ButtonsUp()) return Reject("pointer_button_held");
            if (!Step(path[i].Point)) return false;
        }
        return true;
    }

    // Timer granularity is per movement, not a global Windows timer setting. The
    // old Sleep could land several requested positions on one OS timer tick.
    private static SafeWaitHandle? TryHighResolutionTimer()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134)) return null;
        var timer = CreateWaitableTimerExW(0, null, 2, 0x00100002);
        if (!timer.IsInvalid) return timer;
        timer.Dispose();
        return null;
    }

    private static void WaitForSample(Stopwatch clock, int offset, SafeWaitHandle? timer)
    {
        double remaining = offset - clock.Elapsed.TotalMilliseconds;
        if (remaining <= 0) return;
        if (timer is not null)
        {
            long relative = -(long)Math.Ceiling(remaining * 10_000);
            if (SetWaitableTimer(timer, ref relative, 0, 0, 0, false) &&
                WaitForSingleObject(timer, (uint)Math.Ceiling(remaining) + 32) == 0) return;
            remaining = offset - clock.Elapsed.TotalMilliseconds;
        }
        if (remaining > 0) Thread.Sleep((int)Math.Ceiling(remaining));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, nint completion, nint argument,
        [MarshalAs(UnmanagedType.Bool)] bool resume);

    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint timeout);

    private bool Step(FramePoint destination)
    {
        if (!StillAuthorized() || !HitsTarget(destination.X,destination.Y))
            return Reject("cursor_target_changed");
        if (!CursorNative.SetCursorPos(destination.X,destination.Y) ||
            !CursorNative.GetCursorPos(out var now) || now.X!=destination.X || now.Y!=destination.Y)
            return Reject("cursor_move_failed");
        expectedCursor=destination; ownedCursor=(destination.X,destination.Y);
        return true;
    }
    private bool PointerValid()=>StillAuthorized()&&ownedCursor is {} p&&CursorNative.GetCursorPos(out var cursor)&&
        cursor.X==p.X&&cursor.Y==p.Y&&HitsTarget(p.X,p.Y);
    public bool MouseDown(MouseSide button)
    {
        if (button is not (MouseSide.Left or MouseSide.Right) || !PointerValid() ||
            !CursorNative.ButtonsUp() || !Send(Mouse(button==MouseSide.Left?2u:8u))) return false;
        pressedHere=button;
        return true;
    }
    public bool MouseUp(MouseSide button)
    {
        if (pressedHere != button) return false;
        bool sent=Send(Mouse(button==MouseSide.Left?4u:16u));
        if (sent) pressedHere=null;
        return sent;
    }
    public bool Wheel(int steps)=>steps is >=-6 and <=6 and not 0&&PointerValid()&&CursorNative.ButtonsUp()&&Send(Mouse(0x800,steps*120));
    public bool KeyDown(int key)=>StillAuthorized()&&(CursorNative.GetAsyncKeyState(key)&0x8000)==0&&Send(Key((ushort)key,0,0));
    public bool KeyUp(int key)=>Send(Key((ushort)key,0,Up));
    public bool SendUnicode(string value)
    {
        if(!StillAuthorized())return false;
        if(!CursorNative.ButtonsUp())return Reject("pointer_button_held");
        if(value.Length is <1 or >512)return Reject("invalid_text_length");
        // Some RichEdit/TSF providers coalesce a large VK_PACKET batch. Submit one UTF-16
        // scalar unit at a time, keeping each down/up pair together and rechecking the target.
        foreach(char ch in value)
        {
            if(!StillAuthorized())return false;
            var up=Key(0,ch,Unicode|Up);
            uint count=SendInput(2,[Key(0,ch,Unicode),up],EntrySize);
            if(count!=2){if(count==1)Send(up);return Reject(count==0?"unicode_input_rejected":"unicode_input_incomplete");}
            Thread.Sleep(20);
        }
        return true;
    }
}
