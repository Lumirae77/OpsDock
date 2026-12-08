using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using OpsDock.WindowsShell;

namespace OpsDock.WindowsShell.Desktop;

// One local deliberate button click from OpsDock. No remote interface, coordinates as input or keyboard fallback.
public sealed class DesktopShell(Func<nint> knownOwnWindow):IWindowsShell
{
    private static readonly string WinDir=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly int CurrentSession=Process.GetCurrentProcess().SessionId;
    public nint Foreground=>N.GetForegroundWindow();
    public bool HostForeground=>N.Pid(Foreground)==Environment.ProcessId;
    public bool DefaultDesktop
    {
        get
        {
            if(!Environment.UserInteractive||CurrentSession==0)return false;
            var desktop=N.OpenInputDesktop(0,false,1);
            if(desktop==0)return false;
            try
            {
                var name=new StringBuilder(160);
                return N.GetUserObjectInformation(desktop,2,name,(uint)(name.Capacity*2),out _)&&name.ToString()=="Default";
            }
            finally{N.CloseDesktop(desktop);}
        }
    }

    public Surface? Find(Role role)
    {
        if(!DefaultDesktop)return null;
        if(role==Role.Own)
        {
            nint hwnd=knownOwnWindow();
            return N.Pid(hwnd)==Environment.ProcessId?Describe(hwnd,N.Pid(hwnd)):null;
        }
        var matches = Candidates(role);
        return matches.Count == 1 ? matches[0] : null;
    }

    public IReadOnlyList<Surface> Candidates(Role role)
    {
        if (!DefaultDesktop) return [];
        var tray=role is Role.PrimaryTaskbar or Role.SecondaryTaskbar;
        uint shellPid=tray?N.Pid(N.GetShellWindow()):0;
        var list=new List<Surface>();
        N.Enum callback=(h,unused)=>{
            uint pid=N.Pid(h);if(pid==0)return true;
            var cls=N.Class(h);
            if(tray)
            {
                if(pid!=shellPid||!Image(pid,"explorer.exe",out _)||cls is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd"))return true;
            }
            else if(role==Role.Explorer)
            {
                if(cls is not ("CabinetWClass" or "ExploreWClass")||!Image(pid,"explorer.exe",out _))return true;
            }
            else if(role==Role.Settings)
            {
                if(!Image(pid,@"ImmersiveControlPanel\SystemSettings.exe",out _) && !SettingsFrame(h,pid,cls))return true;
            }
            else return true;
            if(Describe(h,pid) is not {} surface)return true;
            if(tray)
            {
                bool? primary=N.Primary(surface.Monitor);
                if(primary is null||primary!=(role==Role.PrimaryTaskbar))return true;
            }
            list.Add(surface);return true;
        };
        bool all=N.EnumWindows(callback,0);GC.KeepAlive(callback);
        return all ? list : [];
    }

    private static bool SettingsFrame(nint handle, uint pid, string className)
    {
        if (className != "ApplicationFrameWindow" || !Image(pid,@"System32\ApplicationFrameHost.exe",out _)) return false;
        var child = N.FindWindowEx(handle,0,"Windows.UI.Core.CoreWindow",null);
        return child != 0 && Image(N.Pid(child),@"ImmersiveControlPanel\SystemSettings.exe",out _);
    }

    public bool WaitForOpened(Role role)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            if (!DefaultDesktop) return false;
            if (Candidates(role).Any(s => s.Window == Foreground)) return true;
            Thread.Sleep(80);
        } while (watch.ElapsedMilliseconds < 3500);
        return false;
    }

    public bool RequestOpen(Role role)
    {
        if(!DefaultDesktop||!HostForeground||string.IsNullOrEmpty(WinDir))return false;
        ProcessStartInfo? info=role switch
        {
            Role.Settings=>new("ms-settings:"){UseShellExecute=true},
            Role.Explorer when File.Exists(Path.Combine(WinDir,"explorer.exe"))=>new(Path.Combine(WinDir,"explorer.exe")){UseShellExecute=false},
            _=>null
        };
        if(info is null)return false;
        try{using var p=Process.Start(info);return true;}
        catch(System.ComponentModel.Win32Exception){return false;}catch(InvalidOperationException){return false;}
    }

    public bool Focus(Role role,Surface exact)
    {
        if(role is Role.PrimaryTaskbar or Role.SecondaryTaskbar||!DefaultDesktop||!HostForeground||!Matches(role,exact))return false;
        if(N.IsIconic(exact.Window))
        {
            N.ShowWindowAsync(exact.Window,9);
            for(int i=0;i<6&&N.IsIconic(exact.Window);i++)Thread.Sleep(16);
        }
        if(!Matches(role,exact,geometry:false))return false;
        if(Foreground==exact.Window)return true;
        return DefaultDesktop&&HostForeground&&!N.IsIconic(exact.Window)&&N.SetForegroundWindow(exact.Window);
    }
    public bool Matches(Role role,Surface target,bool geometry=true) => role==Role.Own ?
        Find(role) is {} own && (geometry ? own==target : SameWindow(own,target)) :
        Candidates(role).Any(s=>geometry ? s==target : SameWindow(s,target));

    public void Flash(Role role,Surface exact)
    {
        if(!DefaultDesktop||!Matches(role,exact,geometry:false))return;
        N.Flash(exact.Window);
    }
    public bool StartVisibleOn(nint monitor)
    {
        // UI Automation notifies the shell asynchronously. Read only; never retry the action.
        for(int i=0;i<10;i++)
        {
            if(!DefaultDesktop)return false;
            nint hwnd=Foreground;uint pid=N.Pid(hwnd);
            if(StartProcess(pid)&&N.MonitorFromWindow(hwnd,0)==monitor&&N.Visible(hwnd))return true;
            Thread.Sleep(45);
        }
        return false;
    }

    public bool RequestStart(Role role,Surface exact)
    {
        if(role is not (Role.PrimaryTaskbar or Role.SecondaryTaskbar)||!DefaultDesktop||!HostForeground||!N.PerMonitorV2()||Find(role)!=exact)return false;
        bool attempted=false;
        try
        {
            var first=StartControl(role,exact);if(first is not {} a)return false;
            var second=StartControl(role,exact);
            if(second is not {} b||b.Bounds!=a.Bounds||b.Mode!=a.Mode||!b.Runtime.SequenceEqual(a.Runtime)||
                !DefaultDesktop||!HostForeground||Find(role)!=exact)return false;
            if(b.Mode==StartMode.ToggleOn && b.Pattern is TogglePattern toggle)
            {
                if(toggle.Current.ToggleState!=ToggleState.Off)return false;
                attempted=true;toggle.Toggle();return true;
            }
            if(b.Mode==StartMode.Invoke && b.Pattern is InvokePattern invoke)
            {attempted=true;invoke.Invoke();return true;}
            return false;
        }
        catch(Exception ex) when(ex is ElementNotAvailableException or InvalidOperationException or COMException)
        {return attempted;}
    }

    // One exact, visible, enabled Start control in the same verified Explorer taskbar.
    private static (System.Windows.Rect Bounds,int[] Runtime,StartMode Mode,BasePattern Pattern)? StartControl(Role role,Surface target)
    {
        var root=AutomationElement.FromHandle(target.Window);
        var selector=new OrCondition(new PropertyCondition(AutomationElement.AutomationIdProperty,"StartButton"),
                                      new PropertyCondition(AutomationElement.AutomationIdProperty,"Start"));
        var matches=root.FindAll(TreeScope.Descendants,selector).Cast<AutomationElement>().Where(a=>
            a.Current.ProcessId==(int)target.Pid&&a.Current.ControlType==ControlType.Button&&a.Current.IsEnabled&&!a.Current.IsOffscreen).Take(2).ToArray();
        if(matches.Length!=1)return null;
        var key=matches[0];var r=key.Current.BoundingRectangle;
        if(r.IsEmpty||r.Width<2||r.Height<2||r.Left<target.Left||r.Top<target.Top||r.Right>target.Right||r.Bottom>target.Bottom)return null;
        if(key.TryGetCurrentPattern(TogglePattern.Pattern,out object t) && t is TogglePattern toggle)
        {
            var state=toggle.Current.ToggleState switch{ToggleState.Off=>StartToggleState.Off,ToggleState.On=>StartToggleState.On,_=>StartToggleState.Indeterminate};
            var mode=StartPolicy.Select(role,key.Current.AutomationId,state,false);
            return mode==StartMode.ToggleOn?(r,key.GetRuntimeId(),mode,toggle):null;
        }
        if(key.TryGetCurrentPattern(InvokePattern.Pattern,out object p)&&p is InvokePattern invoke&&
            StartPolicy.Select(role,key.Current.AutomationId,StartToggleState.Unsupported,true)==StartMode.Invoke)
            return(r,key.GetRuntimeId(),StartMode.Invoke,invoke);
        return null;
    }
    private static bool StartProcess(uint pid)=>Image(pid,@"SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe",out _);
    private static bool Image(uint pid,string rel,out long born)
    {
        born=0;if(pid==0||string.IsNullOrEmpty(WinDir))return false;
        try
        {
            using var p=Process.GetProcessById((int)pid);
            if(p.SessionId!=CurrentSession||!string.Equals(p.MainModule?.FileName,Path.Combine(WinDir,rel),StringComparison.OrdinalIgnoreCase))return false;
            born=p.StartTime.ToUniversalTime().Ticks;return true;
        }
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException){return false;}
    }
    private static Surface? Describe(nint hwnd,uint pid)
    {
        if(pid==0||!N.Visible(hwnd)||N.Pid(hwnd)!=pid||!N.GetWindowRect(hwnd,out var r))return null;
        try
        {
            using var p=Process.GetProcessById((int)pid);
            if(p.SessionId!=CurrentSession)return null;
            var s=new Surface(hwnd,pid,p.StartTime.ToUniversalTime().Ticks,N.MonitorFromWindow(hwnd,0),r.L,r.T,r.R,r.B,N.GetDpiForWindow(hwnd));
            return s.Valid?s:null;
        }
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException){return null;}
    }
    private static bool SameWindow(Surface a,Surface b)=>a.Window==b.Window&&a.Pid==b.Pid&&a.Born==b.Born;
}

internal static class N
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern nint FindWindowEx(nint parent,nint after,string cls,string? title);
    internal delegate bool Enum(nint h,nint arg);
    [StructLayout(LayoutKind.Sequential)] internal struct Rect {public int L,T,R,B;}
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo {public uint Size;public Rect Monitor,Work;public uint Flags;}
    [StructLayout(LayoutKind.Sequential)] private struct FlashInfo {public uint Size;public nint Window;public uint Flags,Count,Timeout;}
    [DllImport("user32.dll")] internal static extern nint OpenInputDesktop(uint f,bool inherit,uint access);
    [DllImport("user32.dll")] internal static extern bool CloseDesktop(nint h);
    [DllImport("user32.dll",EntryPoint="GetUserObjectInformationW",CharSet=CharSet.Unicode,ExactSpelling=true)] internal static extern bool GetUserObjectInformation(nint h,int index,StringBuilder buffer,uint size,out uint needed);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern nint GetShellWindow();
    [DllImport("user32.dll")] internal static extern bool EnumWindows(Enum cb,nint arg);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint h,out Rect r);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint h);
    [DllImport("user32.dll")] internal static extern nint MonitorFromWindow(nint h,uint flags);
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(nint h,int cmd);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll",EntryPoint="GetClassNameW",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int GetClassName(nint h,StringBuilder name,int cap);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW",ExactSpelling=true)] private static extern bool GetMonitorInfo(nint h,ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint h,uint property,out uint val,uint cb);
    [DllImport("user32.dll")] private static extern nint GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(nint a,nint b);
    internal static bool PerMonitorV2()=>AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(),new nint(-4));
    internal static uint Pid(nint h)=>GetWindowThreadProcessId(h,out var p)==0?0:p;
    internal static string Class(nint h){var s=new StringBuilder(160);return GetClassName(h,s,s.Capacity)>0?s.ToString():"";}
    internal static bool Visible(nint h)=>h!=0&&IsWindow(h)&&IsWindowVisible(h)&&DwmGetWindowAttribute(h,14,out var cloaked,4)==0&&cloaked==0;
    internal static bool? Primary(nint monitor){var m=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>()};return GetMonitorInfo(monitor,ref m)?(m.Flags&1)!=0:null;}
    internal static void Flash(nint h){var f=new FlashInfo{Size=(uint)Marshal.SizeOf<FlashInfo>(),Window=h,Flags=3,Count=3};FlashWindowEx(ref f);}
}