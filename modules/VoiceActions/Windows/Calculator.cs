using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using OpsDock.VoiceActions;

namespace OpsDock.VoiceActions.Windows;

public sealed class Calculator : ICalculator
{
    private const string Family="Microsoft.WindowsCalculator_8wekyb3d8bbwe";
    private static readonly string SystemDir=Environment.GetFolderPath(Environment.SpecialFolder.System);
    private static readonly int SessionId=Process.GetCurrentProcess().SessionId;
    private static bool Interactive=>SessionId>0&&Environment.UserInteractive;
    private CalcId? fresh;
    private long opened;
    private readonly DigitLease lease=new(TimeProvider.System);
    public (string Status,Result Data) Inspect()
    {
        if(!Interactive)return ("unavailable",new("interactive_session_required"));
        var apps=FindApps();
        if(apps.Count==0)return ("ok",new("not_running"));
        var id=Unique(apps);
        return id is null?("unavailable",new("existing_process_unmodified")):("ok",new("verified_window",verified_window:true));
    }
    public (string Status,Result Data) Open()
    {
        fresh=null;
        if(!Interactive || string.IsNullOrEmpty(SystemDir))return ("unavailable",new("interactive_session_required"));
        using var gate=new Mutex(false,@"Local\OpsDock.VoiceActions.FixedCalculator");
        bool held;
        try{held=gate.WaitOne(0);}catch(AbandonedMutexException){held=true;}
        if(!held)return ("busy",new("another_request_in_progress"));
        try
        {
            var apps=FindApps();
            if(apps.Count!=0)
            {
                bool exact=Unique(apps) is not null;
                return (exact?"already_open":"existing_process_unmodified",new(exact?"verified_window":"existing_process_unmodified",verified_window:exact));
            }
            string calc=Path.Combine(SystemDir,"calc.exe");
            if(!File.Exists(calc))return ("unavailable",new("fixed_launcher_missing"));
            long threshold=DateTime.UtcNow.Ticks;
            using var launch=Process.Start(new ProcessStartInfo(calc){UseShellExecute=false});
            if(launch is null)return ("launch_failed",new("windows_launch_not_started"));
            for(int i=0;i<32;i++)
            {
                Thread.Sleep(125);apps=FindApps().Where(a=>a.Pid!=(uint)launch.Id||a.Verified).ToList();
                if(apps.Count>1)return ("launch_requested_ambiguous",new("multiple_candidates",launched:true));
                if(Unique(apps) is {} id && id.AppBorn>=threshold-TimeSpan.TicksPerMillisecond*150)
                {
                    fresh=id;opened=Stopwatch.GetTimestamp();
                    return ("launched_and_verified",new("verified_window",launched:true,verified_window:true));
                }
            }
            return ("launch_requested_unverified",new("no_exact_window",launched:true));
        }
        finally{gate.ReleaseMutex();}
    }

    private readonly record struct App(uint Pid,long Born,bool Verified);
    private static List<App> FindApps()
    {
        var list=new List<App>();
        foreach(string name in new[]{"CalculatorApp","Calculator","calc"})
        foreach(var p in Process.GetProcessesByName(name))
        using(p)
        {
            try
            {
                if(p.SessionId!=SessionId)continue;
                uint pid=(uint)p.Id;
                long born=p.StartTime.ToUniversalTime().Ticks;
                list.Add(new(pid,born,name=="CalculatorApp"&&Packaged(pid)));
            }
            catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
            {list.Add(new(0,0,false));}
        }
        return list;
    }
    private static bool Packaged(uint pid)
    {
        nint handle=Native.OpenProcess(0x1000,false,pid);
        if(handle==0)return false;
        try
        {
            uint len=256;var b=new StringBuilder(256);
            return Native.GetPackageFamilyName(handle,ref len,b)==0&&string.Equals(b.ToString(),Family,StringComparison.OrdinalIgnoreCase);
        }
        finally{Native.CloseHandle(handle);}
    }
    private static CalcId? Unique(List<App> apps)
    {
        if(apps.Count!=1 || !apps[0].Verified)return null;
        var app=apps[0];var outList=new List<CalcId>();
        Native.Visit outer=(f,_)=>{
            if(!Native.Visible(f)||!Native.Pid(f,out uint owner))return true;
            if(owner==app.Pid){outList.Add(new(f,owner,app.Born,f,app.Pid,app.Born));return true;}
            if(Native.Class(f)!="ApplicationFrameWindow")return true;
            long host=VerifiedSystemHost(owner);
            if(host<=0)return true;
            var children=new List<nint>();
            Native.Visit inner=(c,_)=>{
                if(Native.GetAncestor(c,2)==f && Native.ChildVisible(c) && Native.Class(c)=="Windows.UI.Core.CoreWindow" &&
                   Native.Pid(c,out uint childPid) && childPid==app.Pid)children.Add(c);
                return true;
            };
            Native.EnumChildWindows(f,inner,0);GC.KeepAlive(inner);
            foreach(nint c in children)outList.Add(new(f,owner,host,c,app.Pid,app.Born));
            return true;
        };
        bool all=Native.EnumWindows(outer,0);GC.KeepAlive(outer);
        return all&&outList.Count==1?outList[0]:null;
    }
    private static long VerifiedSystemHost(uint pid)
    {
        try
        {
            using var p=Process.GetProcessById((int)pid);
            string expected=Path.Combine(SystemDir,"ApplicationFrameHost.exe");
            return p.SessionId==SessionId&&string.Equals(p.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase)
                ?p.StartTime.ToUniversalTime().Ticks:0;
        }
        catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException){return 0;}
    }
    private static bool Same(CalcId id)=>Unique(FindApps())==id;
    public CalcId? ReadVisualWindow()=>Unique(FindApps());
    public bool TryFocusVisualCalculator()
    {
        if(Unique(FindApps()) is not {} id || !Same(id))return false;
        if(Native.GetForegroundWindow()==id.Frame)return true;
        if(Native.IsIconic(id.Frame))Native.ShowWindowAsync(id.Frame,9);
        if(!Same(id))return false;
        Native.SetForegroundWindow(id.Frame);
        return Same(id)&&Native.GetForegroundWindow()==id.Frame;
    }

    private static string? ReadNumeric(AutomationElement root,int pid)
    {
        string? value=Single(root,pid,"CalculatorResults")?.Current.Name;
        if(value?.StartsWith("Display is ",StringComparison.Ordinal)==true)value=value[11..];
        else if(value?.StartsWith("Display: ",StringComparison.Ordinal)==true)value=value[9..];
        return value is {Length:>0 and <=12}&&value.All(char.IsAsciiDigit)?value:null;
    }

    public string? ReadScopedNumber(CalcId expected)
    {
        if(!Same(expected)||Native.GetForegroundWindow()!=expected.Frame)return null;
        return ReadNumeric(AutomationElement.FromHandle(expected.Frame),(int)expected.AppPid);
    }
    public KeyState? ReadVisualSeven(bool allowCurrentSeven=false)
    {
        if(Unique(FindApps()) is not {} id)return null;
        return Snapshot(id,requireForeground:false,allowCurrentSeven)?.State;
    }

    public (string Status,Result Data) InvokeVisualSeven(KeyState before,int screenX,int screenY,bool localConfirmed)
    {
        lease.Cancel();
        if(!localConfirmed||screenX<before.Key.Left||screenX>=before.Key.Right||
            screenY<before.Key.Top||screenY>=before.Key.Bottom||!Same(before.App))
            return ("rejected",new("visual_target_not_exact_key"));
        bool dispatched=false;
        try
        {
            if(Snapshot(before.App) is not {} a || a.State!=before || !lease.Arm(a.State,true) ||
                Snapshot(before.App) is not {} b || !lease.Consume(b.State))
                return ("rejected",new("visual_target_changed"));
            b.Invoke.Invoke();dispatched=true;
            for(int i=0;i<5;i++)
            {
                if(!Same(before.App)||Native.GetForegroundWindow()!=before.App.Frame)break;
                if(Display(AutomationElement.FromHandle(before.App.Frame),(int)before.App.AppPid,7))
                    return ("verified",new("display_seven_from_visual_frame",verified_window:true,action_sent:true,display_verified:true));
                Thread.Sleep(50);
            }
            return ("outcome_unverified",new("no_blind_retry",action_sent:true));
        }
        catch(Exception e) when(e is ElementNotAvailableException or InvalidOperationException or COMException)
        {return ("outcome_unverified",new("no_blind_retry",action_sent:dispatched));}
        finally{lease.Cancel();}
    }

    public (string Status,Result Data) AuthorizeAndInvokeSeven(bool localConfirmed)
    {
        lease.Cancel();
        var id=fresh;fresh=null; // No second send, even after failure or changed focus.
        if(!localConfirmed||id is not {} target||Stopwatch.GetElapsedTime(opened)>TimeSpan.FromSeconds(60)||!Same(target))
            return ("rejected",new("fresh_local_launch_required"));
        if(Native.GetForegroundWindow()!=target.Frame)
        {
            // Call this on the interactive WPF dispatcher from the local confirmation button only.
            nint owner=Native.GetForegroundWindow();
            if(Native.Pid(owner,out uint pid)&&pid==Environment.ProcessId&&Same(target))
            {
                if(Native.IsIconic(target.Frame))Native.ShowWindowAsync(target.Frame,9);
                if(Same(target)&&Native.Pid(Native.GetForegroundWindow(),out var current)&&current==Environment.ProcessId)
                    Native.SetForegroundWindow(target.Frame);
            }
            if(Native.GetForegroundWindow()!=target.Frame)
            {
                if(Same(target))Native.Flash(target.Frame);
                return ("needs_user_focus",new("focus_denied_no_input"));
            }
        }
        bool dispatched=false;
        try
        {
            var a=Snapshot(target);
            if(a is not {} current||!lease.Arm(current.State,true))return ("rejected",new("exact_standard_zero_keypad_not_proven"));
            var b=Snapshot(target);
            if(b is not {} next||!lease.Consume(next.State)||Native.GetForegroundWindow()!=target.Frame||!Same(target))
                return ("rejected",new("consent_invalidated"));
            next.Invoke.Invoke();dispatched=true;
            // The input has already been dispatched: if verification fails, report unknown, not retry.
            for(int i=0;i<5;i++)
            {
                if(!Same(target)||Native.GetForegroundWindow()!=target.Frame)break;
                if(Display(AutomationElement.FromHandle(target.Frame),(int)target.AppPid,7))
                    return ("verified",new("display_seven",verified_window:true,action_sent:true,display_verified:true));
                Thread.Sleep(50);
            }
            return ("outcome_unverified",new("no_blind_retry",action_sent:true));
        }
        catch(Exception e) when(e is ElementNotAvailableException or InvalidOperationException or COMException)
        {return ("outcome_unverified",new("no_blind_retry",action_sent:dispatched));}
        finally{lease.Cancel();}
    }
    private static (KeyState State,InvokePattern Invoke)? Snapshot(CalcId id,bool requireForeground=true,bool allowCurrentSeven=false)
    {
        if(!Same(id)||(requireForeground&&Native.GetForegroundWindow()!=id.Frame)||!Native.Layout(id.Frame,out var layout))return null;
        int pid=(int)id.AppPid;
        var root=AutomationElement.FromHandle(id.Frame);
        var head=Single(root,pid,"Header");
        string[] labels=["Standard","Standard Calculator","Standard mode","Standard Calculator mode"];
        if(head is null||!labels.Contains(head.Current.Name,StringComparer.Ordinal)||(!Display(root,pid,0)&&!(allowCurrentSeven&&ReadNumeric(root,pid) is not null)))return null;
        foreach(string known in new[]{"HistoryListView","HistoryPanel","HistoryList","MemoryListView"})
            if(Visible(root,pid,known).Any())return null;
        var key=Single(root,pid,"num7Button");
        if(key is null||!key.Current.IsEnabled||key.Current.ControlType!=ControlType.Button||
            !key.TryGetCurrentPattern(InvokePattern.Pattern,out var pattern)||pattern is not InvokePattern invoke)return null;
        var rect=key.Current.BoundingRectangle;
        if(rect.IsEmpty||!double.IsFinite(rect.X)||!double.IsFinite(rect.Y)||!double.IsFinite(rect.Right)||!double.IsFinite(rect.Bottom))return null;
        var bounds=new Region((int)Math.Ceiling(rect.Left),(int)Math.Ceiling(rect.Top),(int)Math.Floor(rect.Right),(int)Math.Floor(rect.Bottom));
        // Recent Calculator exposes its ordinary M+/MR button strip as MemoryPanel.
        // Never allow an expanded memory surface overlapping the keypad.
        foreach(var memory in Visible(root,pid,"MemoryPanel"))
        {
            var strip=memory.Current.BoundingRectangle;
            if(strip.IsEmpty||!double.IsFinite(strip.Top)||!double.IsFinite(strip.Bottom)||
                strip.Height>layout.Dpi*0.8||strip.Bottom>bounds.Top)return null;
        }
        int[] runtime=key.GetRuntimeId();
        int x=bounds.Left+(int)(bounds.Width/2),y=bounds.Top+(int)(bounds.Height/2);
        nint cover=Native.WindowFromPoint(new(){X=x,Y=y});
        if(cover!=id.Frame && Native.GetAncestor(cover,2)!=id.Frame)return null;
        var match=AutomationElement.FromPoint(new Point(x,y));
        bool hit=false;
        for(int i=0;i<5&&match is not null;i++,match=TreeWalker.RawViewWalker.GetParent(match))
            if(match.Current.ProcessId==pid&&match.GetRuntimeId().SequenceEqual(runtime)){hit=true;break;}
        if(!hit)return null;
        return (new(id,layout.Monitor,layout.Dpi,layout.Area,layout.Client,bounds,string.Join(",",runtime),true,true,true,true),invoke);
    }
    private static IEnumerable<AutomationElement> Visible(AutomationElement root,int pid,string automationId)
    {
        var condition=new PropertyCondition(AutomationElement.AutomationIdProperty,automationId);
        return root.FindAll(TreeScope.Descendants,condition).Cast<AutomationElement>()
            .Where(a=>a.Current.ProcessId==pid&&!a.Current.IsOffscreen).Take(2).ToArray();
    }
    private static AutomationElement? Single(AutomationElement root,int pid,string id)
    {var items=Visible(root,pid,id).ToArray();return items.Length==1?items[0]:null;}
    private static bool Display(AutomationElement root,int pid,int n)
    {
        string? text=Single(root,pid,"CalculatorResults")?.Current.Name;
        return text==n.ToString(System.Globalization.CultureInfo.InvariantCulture)||text==$"Display is {n}"||text==$"Display: {n}";
    }
}