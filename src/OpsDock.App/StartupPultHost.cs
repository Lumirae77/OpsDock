using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using OpsDock.VoiceActions;
using OpsDock.WindowActions;
using OpsDock.WindowActions.Wpf;
using OpsDock.WindowsShell;
using OpsDock.WindowsShell.Desktop;
using Draw=System.Drawing;
using Forms=System.Windows.Forms;

namespace OpsDock.App;

// Runs as part of normal application startup. No polling of pixels or input without a scoped request.
internal sealed class StartupPultHost : IDisposable
{
    private sealed class Flow(string id,AppTarget app,SessionSurface surface,string appKey,string? build,string? intent,bool automaticMonitor)
    {
        public readonly string Id=id;
        public readonly AppTarget App=app;
        public readonly string AppKey=appKey;
        public readonly string? Build=build;
        public readonly string? Intent=intent;
        public readonly bool AutomaticMonitor=automaticMonitor;
        public string? LastVerifiedKind,ReviewKind;
        public readonly SessionSurface Surface=surface;
        public readonly DesktopCursorSession Cursor=new();
        public readonly VisualSession Rounds=new(TimeProvider.System,surface);
        public readonly long Deadline=DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeMilliseconds();
        public string? CaptureId,ReviewFrame,DeliveredReview;
        public long ReviewTick;
        public RoundFrame? Pending;
        public RoundAction? Reviewing;
        public Draw.Bitmap? Witness;
        public void Clear(){Witness?.Dispose();Witness=null;CaptureId=null;Pending=null;}
        public void End(){Clear();Rounds.Cancel();}
    }
    private readonly FileHandoff store=FileHandoff.Create();
    private readonly PultActionSummaryStore userSummary=new(global::OpsDock.Infrastructure.AppPaths.RootDirectory);
    private readonly AppHints hints=new(global::OpsDock.Infrastructure.AppPaths.RootDirectory);
    private readonly DesktopShell desktop=new(()=>0);
    private readonly ExecutionTrace log=new(global::OpsDock.Infrastructure.AppPaths.RootDirectory);
    private readonly System.Windows.Threading.DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(850)};
    private Flow? current;
    // Old requests must not run when the host resumes after screen viewing.
    private readonly long bootTime=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+1;
    internal bool CanSuspend=>!busy&&current is null;
    internal bool IsBusy=>busy;
    private bool busy;
    private readonly FileSystemWatcher? inbox;
    private int wakeQueued;
    private volatile bool stopped;
    private static long Now=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);

    public StartupPultHost()
    {
        timer.Tick+=Tick;timer.Start();
        inbox=store.WatchInbox(Wake);
    }
    private void Wake()
    {
        if(stopped||Interlocked.Exchange(ref wakeQueued,1)!=0)return;
        _=timer.Dispatcher.BeginInvoke(new System.Action(()=>{
            Interlocked.Exchange(ref wakeQueued,0);
            Tick(null,EventArgs.Empty);
        }));
    }
    private string End()
    {
        string cursor="not_moved";
        if(current is {} flow)
        {
            bool restored=flow.Cursor.Finish(desktop.DefaultDesktop);
            cursor=restored?"restored":flow.Cursor.Moved?"left_under_user_control":"not_moved";
            flow.End();
        }
        current=null;MonitorFrame.Clear();return cursor;
    }
    public void Dispose(){stopped=true;inbox?.Dispose();timer.Stop();End();}
    private bool Own(Request r)=>r.Operation is Operation.AppSessionOpen or Operation.AppSessionClose or
        Operation.AppSessionFrame or Operation.AppSessionVerify ||
        (r.Operation is Operation.VisualGestureProposal or Operation.VisualLayoutProposal) && current is {} f && r.SessionId==f.Id;

    private async void Tick(object? sender,EventArgs args)
    {
        if(busy||stopped)return;
        if(current is {} e&&e.Deadline<=Now)End();
        if(!desktop.DefaultDesktop||store.Peek() is not {} offered||!Own(offered))return;
        bool fresh=store.QueuedSince(offered,bootTime);
        if(store.Claim(offered) is not {} r)return;
        if(!fresh){store.Complete(r,"cancelled",new("pult_request_predates_startup"));return;}
        busy=true;
        long start=Stopwatch.GetTimestamp();
        log.Add(r,TracePhase.Accepted,TraceResult.Started,start);
        string status;Result result;
        try{(status,result)=await Run(r);}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or ArgumentException or ExternalException)
        {End();(status,result)=("requested_unverified",new("host_exception_no_retry"));}
        try
        {
            if(store.Complete(r,status,result))userSummary.Observe(r.Operation,status,result);
            log.Add(r,TracePhase.Complete,status=="confirmed"?TraceResult.Ok:status=="rejected"?TraceResult.Refused:TraceResult.Unverified,
                start,status=="confirmed"?TraceCause.None:ExecutionTrace.Classify(result.state));
        }
        finally{busy=false;}
    }

    private static SessionSurface? Surface(AppTarget selected)
    {
        if(!AppWindowRegistry.StillSame(selected))return null;
        var s=Forms.Screen.FromHandle(selected.Handle);var b=s.Bounds;
        uint dpi=GetDpiForWindow(selected.Handle);if(dpi==0)return null;
        return new(selected.Handle,selected.Pid,selected.ProcessBirth,new(s.DeviceName,b.Left,b.Top,b.Width,b.Height,dpi));
    }
    private bool Safe(Flow f,Request r)=>!stopped&&r.ExpiryMs>Now&&f.Deadline>Now&&desktop.DefaultDesktop&&Surface(f.App)==f.Surface&&RouteStillSafe(f);

    private static bool RouteStillSafe(Flow f)
    {
        if(!f.AutomaticMonitor||ViewingProtection.Snapshot() is not {} reserved)return true;
        if(string.IsNullOrEmpty(reserved.Screen))return ViewingRoute.Video(f.Intent)&&AppWindowRegistry.IsForeground(f.App)&&ViewingProtection.ForWindow(f.App) is not null;
        return reserved.App.Handle==f.App.Handle?ViewingRoute.Video(f.Intent):reserved.Screen!=f.Surface.Monitor.Name;
    }
    private async Task<(string,Result)> Run(Request r)
    {
        if(r.Operation==Operation.AppSessionOpen)
        {
            if(current is not null)return ("rejected",new("pult_session_busy"));
            UserApp? name=r.App switch{"thorium"=>UserApp.Thorium,"yandex-music"=>UserApp.YandexMusic,"steam"=>UserApp.Steam,"windows-settings"=>UserApp.WindowsSettings,_=>null};
            if(name is null||AppWindowRegistry.FindUnique(name.Value) is not {} app||Surface(app) is not {} scope)
                return ("rejected",new("pult_unique_allowed_window_required"));
            var display=Forms.Screen.FromHandle(app.Handle);
            bool auto=r.Monitor=="auto";
            ViewingProtection.Reserved? reserved=auto?ViewingProtection.Snapshot():null;
            if(auto)
            {
                if(reserved is {} all&&string.IsNullOrEmpty(all.Screen)&&ViewingRoute.Video(r.Intent)&&AppWindowRegistry.IsForeground(app))
                    reserved=ViewingProtection.ForWindow(app)??reserved;
                if(name==UserApp.Thorium&&!ViewingRoute.Video(r.Intent)&&reserved is {} watched&&watched.App.Handle==app.Handle)
                {
                    var others=AppWindowRegistry.ForViewingProtection(UserApp.Thorium).Where(x=>x.Handle!=0&&x.Handle!=watched.App.Handle&&
                            Forms.Screen.FromHandle(x.Handle).DeviceName!=watched.Screen)
                        .Take(2).ToArray();
                    if(others is [var sibling]&&Surface(sibling) is {} siblingSurface)
                    {
                        app=sibling;scope=siblingSurface;display=Forms.Screen.FromHandle(app.Handle);
                    }
                }
                var wanted=ViewingRoute.WorkScreen(Forms.Screen.AllScreens.Select(x=>x.DeviceName),display.DeviceName,
                    reserved?.Screen,reserved?.App.Handle==app.Handle,ViewingRoute.Video(r.Intent));
                if(wanted is null)return ("rejected",new("pult_viewing_monitor_protected"));
                if(wanted!=display.DeviceName)
                {
                    bool Allowed()=>!stopped&&r.ExpiryMs>Now&&desktop.DefaultDesktop&&AppWindowRegistry.StillSame(app)&&
                        ViewingProtection.Snapshot()==reserved;
                    if(!await ViewingProtection.MoveWithoutFocus(app,wanted,Allowed)||Surface(app) is not {} moved)
                        return ("rejected",new("pult_could_not_route_to_free_monitor"));
                    scope=moved;display=Forms.Screen.FromHandle(app.Handle);
                }
            }
            else if(display.Primary!=(r.Monitor=="primary")||
               (!display.Primary&&Forms.Screen.AllScreens.Count(x=>!x.Primary)!=1))
                return ("rejected",new("pult_app_not_on_requested_monitor"));
            var binary=new FileInfo(app.Executable);
            string build=$"{binary.Length:x}-{binary.LastWriteTimeUtc.Ticks:x}";
            current=new(r.Id,app,scope,r.App!,build,r.Intent,auto);
            var applicable=hints.For(r.App!,build,r.Intent);
            var plan=r.Intent is not null&&applicable is [var exact]?AppHints.Plan(exact):null;
            return ("confirmed",new("pult_session_open",verified_window:true,hints:applicable,hint_plan:plan,protected_screen:reserved?.Screen,work_screen:display.DeviceName));
        }
        if(current is not {} f||r.SessionId!=f.Id)return ("rejected",new("pult_session_not_current"));
        if(r.Operation==Operation.AppSessionClose){var cursor=End();return ("confirmed",new("pult_session_closed",cursor_state:cursor));}
        if(!Safe(f,r)){End();return ("rejected",new("pult_window_or_monitor_changed"));}
        if(r.Operation==Operation.VisualLayoutProposal)
        {
            if(r.Layout is not {} place||place.FrameId!=f.Id||f.Reviewing is not null)
                return ("rejected",new("pult_layout_scope_or_pending_review"));
            f.Clear();MonitorFrame.Clear();
            if(place.Mode is "fullscreen-on" or "fullscreen-off")
            {
                var full=await AppFullScreen.Set(f.App,f.Surface.Monitor,place.Mode=="fullscreen-on",()=>Safe(f,r));
                return LayoutReply(full);
            }
            WindowPlacementAction? action=place.Mode switch
            {
                "move"=>WindowPlacementAction.MoveWithin,"move-monitor"=>WindowPlacementAction.MoveAcross,
                "minimize"=>WindowPlacementAction.Minimize,"maximize"=>WindowPlacementAction.Maximize,
                "restore"=>WindowPlacementAction.Restore,_=>null
            };
            if(action is null)return ("rejected",new("pult_layout_unknown_action"));
            string? layoutMonitor=null;
            if(action==WindowPlacementAction.MoveAcross)
            {
                var displays=WindowLayout.Displays().Where(x=>x.Primary==(place.Display=="primary")).ToArray();
                if(displays is not [var to])return ("rejected",new("pult_target_monitor_ambiguous"));
                layoutMonitor=to.Name;
            }
            // During an intentional transfer the original monitor can change; still pin the exact app and window.
            bool LayoutAuthorized()=>!stopped&&r.ExpiryMs>Now&&f.Deadline>Now&&desktop.DefaultDesktop&&AppWindowRegistry.StillSame(f.App);
            var layoutOutcome=await Task.Run(()=>WindowLayout.Run(new(f.App.Handle,f.App.Pid,f.App.ProcessBirth),action.Value,
                LayoutAuthorized,layoutMonitor,place.X,place.Y));
            if(action==WindowPlacementAction.MoveAcross)End();
            return LayoutReply(layoutOutcome);
        }
        if(r.Operation==Operation.AppSessionFrame)return Frame(f,r);
        if(r.Operation==Operation.AppSessionVerify)
        {
            if(f.Reviewing is not {} reviewed||r.FrameId!=f.ReviewFrame)
                return ("rejected",new("pult_verification_frame_required"));
            f.Reviewing=null;
            string reviewId=f.ReviewFrame!;
            f.ReviewFrame=null;
            bool verified=r.Verification=="confirmed";
            f.Rounds.Finish(reviewed,verified?VisualSessionOutcome.Confirmed:VisualSessionOutcome.InputOutcomeUnknown);
            string? hint=r.Hint??(verified?AppHints.Learn(f.AppKey,f.Intent,f.LastVerifiedKind,f.ReviewKind,r.Milestone):null);
            if(hint is not null)hints.Observe(f.AppKey,f.Build,hint,f.LastVerifiedKind,f.ReviewKind,verified,r.Milestone);
            f.LastVerifiedKind=verified?(f.Intent=="pinterest-download-image"&&r.Milestone=="menu-opened"&&f.ReviewKind=="click"?"menu-opened":f.ReviewKind):null;f.ReviewKind=null;
            string? nextFrame=null;
            if(verified&&r.ReuseFrame&&f.Witness is not null&&AppWindowRegistry.IsForeground(f.App)&&
               f.Rounds.PromoteReviewed(f.Rounds.Id,f.Surface,f.ReviewTick,Volatile.Read(ref f.DeliveredReview)==reviewId) is {} next)
            {
                f.Pending=next;f.CaptureId=reviewId;nextFrame=reviewId;
            }
            else f.Clear();
            string? cursorState=verified?null:End();
            log.Add(r,TracePhase.Verification,verified?TraceResult.Ok:TraceResult.Unverified,Stopwatch.GetTimestamp());
            return (verified?"confirmed":"requested_unverified",new(verified?"pult_result_reviewed":"pult_stopped_without_repeat",
                verified_window:true,display_verified:verified,next_frame:nextFrame,cursor_state:cursorState));
        }
        if(r.Gesture is not {} gesture||f.Pending is not {} offered||gesture.FrameId!=f.CaptureId||
           f.Witness is not {} witness||f.Reviewing is not null)
            return ("rejected",new("pult_fresh_frame_required"));
        if(!AppWindowRegistry.Focus(f.App)||!Safe(f,r))
            return ("needs_user_focus",new("pult_windows_focus_denied"));
        if(f.Rounds.Begin(f.Rounds.Id,offered.Id,f.Surface,true) is not {} round)
        {f.Clear();return ("rejected",new("pult_frame_expired"));}
        var a=ConvertGesture(gesture);
        var bounds=WindowLayout.ReadBounds(new(f.App.Handle,f.App.Pid,f.App.ProcessBirth));
        if(a is null||bounds is null)
        {f.Clear();f.Rounds.Finish(round,VisualSessionOutcome.RejectedBeforeInput);return ("rejected",new("pult_input_not_supported"));}
        var rect=bounds.Value;var monitor=f.Surface.Monitor;
        bool Patch(FramePoint at)
        {
            const int d=3;
            if(at.X<d||at.Y<d||at.X+d>=witness.Width||at.Y+d>=witness.Height)return false;
            using var patch=new Draw.Bitmap(d*2+1,d*2+1,Draw.Imaging.PixelFormat.Format24bppRgb);
            using(var g=Draw.Graphics.FromImage(patch))
                g.CopyFromScreen(monitor.X+at.X-d,monitor.Y+at.Y-d,0,0,patch.Size,Draw.CopyPixelOperation.SourceCopy);
            for(int y=0;y<patch.Height;y++)for(int x=0;x<patch.Width;x++)
                if(patch.GetPixel(x,y).ToArgb()!=witness.GetPixel(at.X-d+x,at.Y-d+y).ToArgb())return false;
            return true;
        }
        bool unchanged=a switch
        {
            VisualGesture.Move move=>Patch(move.To),VisualGesture.Click click=>Patch(click.At),VisualGesture.Scroll wheel=>Patch(wheel.At),
            VisualGesture.Drag drag=>Patch(drag.From)&&Patch(drag.To),_=>true
        };
        f.Clear();
        if(!unchanged)
        {f.Rounds.Finish(round,VisualSessionOutcome.RejectedBeforeInput);return ("rejected",new("pult_target_pixels_changed"));}
        var vt=new VisualTarget(f.App.Handle,f.App.Pid,f.App.ProcessBirth,rect.X,rect.Y,rect.Width,rect.Height,true);
        var adapter=new ScopedWindowsInput(vt,monitor,()=>Safe(f,r));
        long input=Stopwatch.GetTimestamp();
        bool pointer=a is VisualGesture.Move or VisualGesture.Click or VisualGesture.Scroll or VisualGesture.Drag;
        if(!f.Cursor.Before(pointer))
        {
            string cursor=End();
            return ("cancelled",new("user_input_interrupted_gesture",cursor_state:cursor));
        }
        var outcome=await Task.Run(()=>new VisualGestureRunner(adapter).Run(a,monitor,vt));
        f.Cursor.After(pointer,adapter.LastPointer);
        log.Add(r,TracePhase.Input,outcome==GestureOutcome.DispatchedUnverified?TraceResult.Ok:TraceResult.Unverified,input);
        if(outcome==GestureOutcome.Rejected)
        {f.Rounds.Finish(round,VisualSessionOutcome.RejectedBeforeInput);return ("rejected",new("pult_rejected_before_input"));}
        f.Reviewing=round;
        f.ReviewKind=outcome==GestureOutcome.DispatchedUnverified?(gesture is {Kind:"click",Button:"right"}?"right-click":gesture.Kind):null;
        return ("requested_unverified",new("pult_capture_for_outcome_review",verified_window:true,
            action_sent:outcome==GestureOutcome.DispatchedUnverified));
    }

    private (string,Result) Frame(Flow f,Request r)
    {
        long focus=Stopwatch.GetTimestamp();
        if(!AppWindowRegistry.Focus(f.App)||!Safe(f,r))
        {
            log.Add(r,TracePhase.Focus,TraceResult.Refused,focus,TraceCause.FocusDenied);
            return ("needs_user_focus",new("pult_windows_focus_denied"));
        }
        log.Add(r,TracePhase.Focus,TraceResult.Ok,focus);
        var m=f.Surface.Monitor;
        if(m.Width<=0||m.Height<=0||(long)m.Width*m.Height>16_000_000)
            return ("rejected",new("pult_monitor_frame_too_large"));
        long start=Stopwatch.GetTimestamp();
        f.Clear();
        long capturedAt=TimeProvider.System.GetTimestamp();
        using var img=new Draw.Bitmap(m.Width,m.Height,Draw.Imaging.PixelFormat.Format24bppRgb);
        using(var gfx=Draw.Graphics.FromImage(img))
            gfx.CopyFromScreen(m.X,m.Y,0,0,img.Size,Draw.CopyPixelOperation.SourceCopy);
        if(!Safe(f,r))return ("rejected",new("pult_window_changed_during_frame"));
        using var buffer=new MemoryStream();
        var codec=Draw.Imaging.ImageCodecInfo.GetImageEncoders().Single(c=>c.FormatID==Draw.Imaging.ImageFormat.Jpeg.Guid);
        using(var opts=new Draw.Imaging.EncoderParameters(1))
        {opts.Param[0]=new(Draw.Imaging.Encoder.Quality,70L);img.Save(buffer,codec,opts);}
        bool review=f.Reviewing is not null;
        if(review)
        {
            f.ReviewFrame=r.Id;f.ReviewTick=capturedAt;Volatile.Write(ref f.DeliveredReview,null);
            f.Witness=(Draw.Bitmap)img.Clone();
        }
        else
        {
            if(f.Rounds.Capture(f.Rounds.Id,f.Surface,true) is not {} frame)
                return ("rejected",new("pult_round_limit_or_expired"));
            f.Pending=frame;f.CaptureId=r.Id;f.Witness=(Draw.Bitmap)img.Clone();
        }
        long transfer=Stopwatch.GetTimestamp();
        if(!MonitorFrame.Drop(r.Id,buffer.ToArray(),ok=>{if(review&&ok)Volatile.Write(ref f.DeliveredReview,r.Id);log.Add(r,TracePhase.Transfer,ok?TraceResult.Ok:TraceResult.Unverified,transfer,ok?TraceCause.None:TraceCause.Transport);}))
        {f.Clear();if(review)f.ReviewFrame=null;return ("rejected",new("could_not_store_authorized_frame"));}
        log.Add(r,TracePhase.Capture,TraceResult.Ok,start);
        return ("confirmed",new($"pult_frame_ready_{m.Width}x{m.Height}",verified_window:true));
    }

    private static (string,Result) LayoutReply(LayoutResult answer) =>
        (answer switch{LayoutResult.Confirmed=>"confirmed",LayoutResult.Rejected=>"rejected",_=>"requested_unverified"},
         new(answer.ToString(),verified_window:answer==LayoutResult.Confirmed,action_sent:answer==LayoutResult.Confirmed));
    private static VisualGesture? ConvertGesture(GestureProposal p)
    {
        var at=new FramePoint(p.X??-1,p.Y??-1);var side=p.Button=="right"?MouseSide.Right:MouseSide.Left;
        return p.Kind switch
        {
            "move"=>new VisualGesture.Move(at),"click"=>new VisualGesture.Click(at,side),
            "scroll"=>new VisualGesture.Scroll(at,p.Steps??0),"drag"=>new VisualGesture.Drag(at,new(p.ToX??-1,p.ToY??-1),side),
            "text" when p.Text is {} t=>new VisualGesture.Text(t),
            "keys" when p.Keys is {} k=>Keys(k),_=>null
        };
    }
    private static VisualGesture? Keys(string keys)
    {
        var parts=keys.Split(',');var parsed=new int[parts.Length];
        if(parts.Length is <1 or >4)return null;
        for(int i=0;i<parts.Length;i++)if(!int.TryParse(parts[i],out parsed[i]))return null;
        return parsed.Length==1?new VisualGesture.Key(parsed[0]):new VisualGesture.Chord(parsed);
    }
}
