using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpsDock.WindowActions;
using OpsDock.WindowsShell.Desktop;

namespace OpsDock.App;

// Registration uses an exact installed executable, not text from the window or a requested file path.
// This component reads only application identity, top-level visibility, and system window geometry.
internal static class AppWindowRegistry
{
    private delegate bool Visit(nint hwnd,nint param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visit cb,nint param);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint hwnd,Visit cb,nint param);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd,uint command);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out int result,int size);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd,int action);

    internal static string? KnownPath(UserApp app)
    {
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string? path=app switch
        {
            UserApp.Thorium=>Path.Combine(local,"Thorium","Application","thorium.exe"),
            UserApp.YandexMusic=>Path.Combine(local,"Programs","YandexMusic","Яндекс Музыка.exe"),
            UserApp.WindowsSettings=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"ImmersiveControlPanel","SystemSettings.exe"),
            UserApp.Steam=>Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamExe") as string,
            _=>null
        };
        if(string.IsNullOrWhiteSpace(path))return null;
        try
        {
            string full=Path.GetFullPath(path);
            if(full.StartsWith(@"\\",StringComparison.Ordinal)||!File.Exists(full))return null;
            return full;
        }
        catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException){return null;}
    }
    private static string? VerifiedHostedSettings(nint root,string host)
    {
        if(!string.Equals(host,Path.Combine(Environment.SystemDirectory,"ApplicationFrameHost.exe"),StringComparison.OrdinalIgnoreCase)||
           KnownPath(UserApp.WindowsSettings) is not {} expected)return null;
        var found=new HashSet<uint>();
        Visit child=(hwnd,_)=>{
            if(GetWindowThreadProcessId(hwnd,out uint pid)==0||pid>int.MaxValue)return true;
            try
            {
                using var p=Process.GetProcessById((int)pid);
                if(p.ProcessName.Equals("SystemSettings",StringComparison.OrdinalIgnoreCase)&&
                   string.Equals(p.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase))found.Add(pid);
            }
            catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){}
            return found.Count<=16;
        };
        EnumChildWindows(root,child,0);GC.KeepAlive(child);
        return found.Count==1?expected:null;
    }

    private static AppTarget? Read(UserApp target,nint hwnd)
    {
        if(GetWindow(hwnd,4)!=0||DwmGetWindowAttribute(hwnd,14,out int cloaked,sizeof(int))!=0||cloaked!=0||
           WindowLayout.Identify(hwnd) is not {} id)return null;
        try
        {
            using var p=Process.GetProcessById(id.Pid);
            if(p.MainModule?.FileName is not {} path)return null;
            if(target==UserApp.WindowsSettings&&p.ProcessName.Equals("ApplicationFrameHost",StringComparison.OrdinalIgnoreCase))
                return VerifiedHostedSettings(hwnd,path) is {} package?new(target,package,hwnd,id.Pid,id.ProcessBirth,true):null;
            return new(target,Path.GetFullPath(path),hwnd,id.Pid,id.ProcessBirth,true);
        }
        catch(Exception e) when(e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or IOException){return null;}
    }

    internal static AppTarget? FindUnique(UserApp target)
    {
        if(KnownPath(target) is not {} expected)return null;
        nint foreground=GetForegroundWindow();
        var found=new List<AppTarget>();
        var ids=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(expected)).Select(proc=>{using(proc)return (uint)proc.Id;}).ToHashSet();
        if(target==UserApp.WindowsSettings&&ids.Count>0)
            foreach(var proc in Process.GetProcessesByName("ApplicationFrameHost"))using(proc)ids.Add((uint)proc.Id);
        if(ids.Count==0)return null;
        Visit visit=(hwnd,_)=>{
            if(GetWindowThreadProcessId(hwnd,out uint pid)==0||!ids.Contains(pid))return true;
            if(Read(target,hwnd) is {} c && AppTargetPolicy.Matches(c,target,expected))found.Add(c);
            return found.Count<=16;
        };
        bool all=EnumWindows(visit,0);GC.KeepAlive(visit);
        return all&&GetForegroundWindow()==foreground?AppTargetPolicy.SelectActive(found,target,expected,foreground):null;
    }

    internal static AppTarget[] ForViewingProtection(UserApp target)
    {
        if(KnownPath(target) is not {} expected)return [];
        var found=new List<AppTarget>();
        var ids=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(expected))
            .Select(proc=>{using(proc)return (uint)proc.Id;}).ToHashSet();
        Visit visit=(hwnd,_)=>{
            if(GetWindowThreadProcessId(hwnd,out uint pid)!=0&&ids.Contains(pid)&&
                Read(target,hwnd) is {} item&&AppTargetPolicy.Matches(item,target,expected))found.Add(item);
            return found.Count<=16;
        };
        bool all=EnumWindows(visit,0);GC.KeepAlive(visit);
        return all?[..found]:[default,default];
    }

    internal static bool StillSame(AppTarget target)=>KnownPath(target.App) is {} file&&Read(target.App,target.Handle) is {} latest&&
        AppTargetPolicy.Matches(latest,target.App,file)&&latest==target;

    internal static bool IsForeground(AppTarget target)=>GetForegroundWindow()==target.Handle&&StillSame(target);

    internal static bool Focus(AppTarget target)
    {
        var shell=new DesktopShell(()=>0);
        if(!shell.DefaultDesktop||!StillSame(target))return false;
        if(GetForegroundWindow()==target.Handle)return true;
        if(IsIconic(target.Handle))ShowWindowAsync(target.Handle,9);
        if(!StillSame(target))return false;
        SetForegroundWindow(target.Handle);
        return GetForegroundWindow()==target.Handle&&StillSame(target);
    }
}