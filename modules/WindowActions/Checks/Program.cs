using OpsDock.WindowActions;
var w=new Fixture();var clock=new Clock();var s=new Session(w,clock);
int count=0;void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("OK "+name);count++;}
Guid Token()=>s.SnapshotFromUserGesture()!.Value.Id;
Input.Click Click(int x=0,int y=0)=>new(x,y);
Input.Type Type(string? text="Привет")=>new(text);
Input.Scroll Scroll(int rows=1,Direction direction=Direction.Down,int x=1,int y=1)=>new(x,y,direction,rows);
Check(s.Dispatch(new(Named.Open,Target.Editor))&&s.Dispatch(new(Named.Focus,Target.Editor))&&s.Dispatch(new(Named.Status,Target.Editor)),"named routes");
Check(!s.Dispatch(new((Named)987,Target.Editor)),"unknown command never dispatched");
Check(!s.Dispatch(new(Named.Open,(Target)42))&&w.Opens==1,"unknown targets never dispatched");
Check(!s.Dispatch(new(Named.Focus,Target.ScrollLab))&&s.Status(Target.ScrollLab) is null&&w.Focuses==1,"not selected not focused");
var t=Token();Check(s.Apply(t,Click())&&!s.Apply(t,Click()),"click single use");
t=Token();Check(!s.Apply(t,Click(100))&&!s.Apply(t,Click(99)),"bounds and consume");
t=Token();var newer=Token();Check(!s.Apply(t,Type())&&!s.Apply(newer,Type()),"stale token invalidates pending capability");
t=Token();clock.Advance(5);Check(!s.Apply(t,Click()),"expiration");
var a=w.Value;
State[] changes=[a with{Instance=Guid.NewGuid()},a with{Pid=7},a with{ProcessStart=8},a with{Handle=77},a with{X=42},a with{Y=42},a with{Width=42},a with{Height=42},a with{ScaleX=2},a with{ScaleY=2},a with{Foreground=false},a with{Revision=55},a with{Target=Target.ScrollLab}];
foreach(var state in changes){w.Value=a;t=Token();w.Value=state;Check(!s.Apply(t,Type()),"target mismatch "+Array.IndexOf(changes,state));}
w.Value=a with{Foreground=false};Check(s.SnapshotFromUserGesture() is null,"no passive background capture");
w.Value=a with{Target=(Target)654};Check(s.SnapshotFromUserGesture() is null,"no capture of unknown target");
w.Value=a;w.OnRender=()=>w.Value=a with{Width=5};Check(s.SnapshotFromUserGesture() is null,"geometry changed during render");w.OnRender=null;w.Value=a;
Check(!s.Apply(Token(),Type("bad\n")),"no control chars");
Check(!s.Apply(Token(),Type(new string('a',97))),"short text only");
Check(s.Apply(Token(),Type()),"verified insert");
Check(!s.Apply(Token(),Scroll()),"scroll disallowed for editor");
t=Token();s.Cancel();Check(!s.Apply(t,Click()),"cancel");
t=Token();Check(s.Dispatch(new(Named.Focus,Target.Editor))&&!s.Apply(t,Type()),"command invalidates previous frame");
w.Value=a with{Target=Target.ScrollLab};
Check(s.Dispatch(new(Named.Status,Target.ScrollLab)),"second allowlisted target");
Check(!s.Apply(Token(),Click())&&!s.Apply(Token(),Type()),"second app cannot type or click");
Check(!s.Apply(Token(),Scroll(4))&&!s.Apply(Token(),Scroll(0))&&!s.Apply(Token(),Scroll(-1)),"scroll rows bound 1–3");
Check(!s.Apply(Token(),Scroll(1,(Direction)7)),"scroll direction bound");
Check(!s.Apply(Token(),Scroll(1,Direction.Up,-1,50))&&!s.Apply(Token(),Scroll(1,Direction.Up,50,100)),"scroll coordinates bound");
t=Token();Check(s.Apply(t,Scroll(3))&&!s.Apply(t,Scroll()),"scroll consumes fresh frame");
Check(s.Apply(Token(),Scroll(2,Direction.Up))&&w.LastScroll==(Direction.Up,2),"scroll direction and rows delivered");
t=Token();w.Value=w.Value with { Foreground=false };Check(!s.Apply(t,Scroll()),"no scroll after focus loss");
Check(w.Clicks==1&&w.Types==1&&w.Scrolls==2,"no rejected input dispatched");
var visual=new VisualRound(clock);
var mon=new MonitorStamp("left",-1920,-120,1920,1080,144);
var win=new VisualTarget(31,2,1,-1800,0,500,500,true);
VisualClick Offer()=>new(visual.Arm(mon,win),150,150);
var act=Offer();
Check(visual.Consume(act,mon,win,31,true,true,true)==(-1770,30),"visual monitor coordinates include negative origin");
Check(visual.Consume(act,mon,win,31,true,true,true) is null,"visual cannot replay");
act=Offer();
Check(visual.Consume(act with{Frame=Guid.NewGuid()},mon,win,31,true,true,true) is null,"visual wrong frame rejected");
Check(visual.Consume(act,mon,win,31,true,true,true) is not null,"unrelated ID did not consume current frame");
Check(visual.Consume(Offer(),mon,win,31,false,true,true) is null,"visual chat cannot supply local consent");
Check(visual.Consume(Offer(),mon,win,31,true,false,true) is null,"visual secure desktop excluded");
Check(visual.Consume(Offer(),mon,win,31,true,true,false) is null,"visual monitor color witness changed");
Check(visual.Consume(Offer(),mon with{Dpi=96},win,31,true,true,true) is null,"visual monitor DPI changed");
Check(visual.Consume(Offer(),mon,win with{ProcessBirth=8},31,true,true,true) is null,"visual window identity changed");
Check(visual.Consume(Offer(),mon,win,77,true,true,true) is null,"visual point is occluded");
Check(visual.Consume(Offer() with{X=5},mon,win,31,true,true,true) is null,"visual point outside selected window");
act=Offer();clock.Advance(75);
Check(visual.Consume(act,mon,win,31,true,true,true) is null,"visual frame expires");
FramePoint pa=new(150,150),pb=new(170,170);
bool Allowed(VisualGesture input)=>VisualGesture.InScope(input,mon,win);
Check(Allowed(new VisualGesture.Move(pa)),"gestures pointer move");
Check(Allowed(new VisualGesture.Click(pa,MouseSide.Left))&&Allowed(new VisualGesture.Click(pa,MouseSide.Right)),"gestures left/right buttons");
Check(Allowed(new VisualGesture.Drag(pa,pb,MouseSide.Left))&&!Allowed(new VisualGesture.Drag(pa,new(0,0),MouseSide.Left)),"gestures drag stays in authorized window");
Check(Allowed(new VisualGesture.Scroll(pa,-2))&&!Allowed(new VisualGesture.Scroll(pa,0)),"gestures signed bounded wheel");
Check(Allowed(new VisualGesture.Text("sample\nline"))&&!Allowed(new VisualGesture.Text("sample\0")),"gestures text control codes limited");
Check(Allowed(new VisualGesture.Key(0x0D))&&Allowed(new VisualGesture.Chord([0x11,0x41])),"gestures keys and keyboard shortcuts");
Check(!Allowed(new VisualGesture.Chord([0x11,0x12,0x2E]))&&!Allowed(new VisualGesture.Chord([0x5B,0x52])),"gestures no secure/system chords");
var glide=CursorGlide.Plan(new FramePoint(-1700,-45),new FramePoint(-1580,65));
Check(glide.Length==8&&glide[^1]==new FramePoint(-1580,65),"glide includes exact target and supports negative monitor coordinates");
Check(glide[0].X+1700<glide[3].X-glide[2].X,"glide accelerates smoothly");
Check(glide.Zip(glide.Skip(1),(x,y)=>x.X<=y.X&&x.Y<=y.Y).All(x=>x),"glide does not overshoot or reverse");
Check(CursorGlide.Plan(new FramePoint(2,2),new FramePoint(2,2)).SequenceEqual([new FramePoint(2,2)]),"stationary pointer yields no duplicate path");

var backend=new VisualTestBackend();
var runner=new VisualGestureRunner(backend);
Check(runner.Run(new VisualGesture.Click(pa,MouseSide.Right),mon,win)==GestureOutcome.DispatchedUnverified && backend.Events.SequenceEqual(["move","down:Right","up:Right"]),"runner right click dispatch honest");
backend.Events.Clear();backend.FailMovesAfter=2;
Check(runner.Run(new VisualGesture.Drag(pa,pb,MouseSide.Left),mon,win)==GestureOutcome.DispatchFailed && backend.Events.Last()=="up:Left","runner drag releases after interrupted move");
backend.Events.Clear();backend.FailMovesAfter=int.MaxValue;
Check(runner.Run(new VisualGesture.Scroll(pa,-2),mon,win)==GestureOutcome.DispatchedUnverified && backend.Events.Last()=="wheel:-2","runner wheel dispatch");
backend.Events.Clear();
Check(runner.Run(new VisualGesture.Chord([0x11,0x41]),mon,win)==GestureOutcome.DispatchedUnverified && backend.Events.SequenceEqual(["key+:17","key+:65","key-:65","key-:17"]),"runner releases chord in reverse order");
backend.Events.Clear();
Check(runner.Run(new VisualGesture.Text("Привет"),mon,win)==GestureOutcome.DispatchedUnverified && backend.Events.SequenceEqual(["text:Привет"]),"runner Unicode text");
backend.Events.Clear();backend.Authorized=false;
Check(runner.Run(new VisualGesture.Key(0x0D),mon,win)==GestureOutcome.Rejected && backend.Events.Count==0,"runner no key after focus loss");
var vsClock=new Clock();
var surface=new SessionSurface(win.Handle,win.Pid,win.ProcessBirth,mon);
var visualSession=new VisualSession(vsClock,surface,3);
Check(visualSession.Capture(Guid.NewGuid(),surface,true) is null,"multi-step rejects foreign session");
Check(visualSession.Capture(visualSession.Id,surface,false) is null,"multi-step no implicit capture");
var f1=visualSession.Capture(visualSession.Id,surface,true)!.Value;
var a1=visualSession.Begin(visualSession.Id,f1.Id,surface,true)!.Value;
Check(!visualSession.CanCapture&&visualSession.Begin(visualSession.Id,f1.Id,surface,true) is null,"multi-step one live input at a time");
Check(visualSession.Finish(a1,VisualSessionOutcome.Confirmed),"multi-step finishes expected round");
var f2=visualSession.Capture(visualSession.Id,surface,true)!.Value;
Check(f2.Id!=f1.Id&&visualSession.Begin(visualSession.Id,f1.Id,surface,true) is null,"multi-step rejects old frame");
var a2=visualSession.Begin(visualSession.Id,f2.Id,surface,true)!.Value;
Check(visualSession.Finish(a2,VisualSessionOutcome.InputOutcomeUnknown)&&!visualSession.CanCapture,"multi-step no blind repeat after uncertain input");
var staleSession=new VisualSession(vsClock,surface);
var staleFrame=staleSession.Capture(staleSession.Id,surface,true)!.Value;
vsClock.Advance(40);
Check(staleSession.Begin(staleSession.Id,staleFrame.Id,surface,true) is null,"multi-step expires frame without consuming next attempt");
var newFrame=staleSession.Capture(staleSession.Id,surface,true)!.Value;
Check(staleSession.Begin(staleSession.Id,newFrame.Id,surface with{Pid=902},true) is null&&!staleSession.CanCapture,"multi-step closes on target substitution");
var capped=new VisualSession(vsClock,surface,1);
var cappedFrame=capped.Capture(capped.Id,surface,true)!.Value;
var cappedAction=capped.Begin(capped.Id,cappedFrame.Id,surface,true)!.Value;
Check(capped.Finish(cappedAction,VisualSessionOutcome.Confirmed)&&!capped.CanCapture,"multi-step action limit");
var checkedApp=new AppTarget(UserApp.Thorium,@"C:\Apps\Thorium\thorium.exe",19,37,42,true);
Check(AppTargetPolicy.Select([checkedApp],UserApp.Thorium,@"c:\apps\thorium\thorium.exe")==checkedApp,"verified app matches exact installed executable");
Check(AppTargetPolicy.Select([checkedApp],UserApp.YandexMusic,checkedApp.Executable) is null,"verified app rejects different target kind");
Check(AppTargetPolicy.Select([checkedApp with{Executable=@"C:\Temp\thorium.exe"}],UserApp.Thorium,checkedApp.Executable) is null,"verified app ignores matching executable name from another directory");
Check(AppTargetPolicy.Select([checkedApp,checkedApp with{Handle=99}],UserApp.Thorium,checkedApp.Executable) is null,"verified app rejects ambiguous windows");
Check(AppTargetPolicy.Select([checkedApp with{Visible=false}],UserApp.Thorium,checkedApp.Executable) is null,"verified app rejects hidden window");
Check(AppTargetPolicy.SelectActive([checkedApp,checkedApp with{Handle=99}],UserApp.Thorium,checkedApp.Executable,99)?.Handle==99,"ambiguous browser selects only the verified foreground window");
Check(AppTargetPolicy.SelectActive([checkedApp,checkedApp with{Handle=99}],UserApp.Thorium,checkedApp.Executable,3) is null,"ambiguous browser refuses unrelated foreground window");
Check(AppTargetPolicy.SelectActive([checkedApp,checkedApp with{Handle=99,Executable=@"C:\Temp\thorium.exe"}],UserApp.Thorium,checkedApp.Executable,99)==checkedApp,"unverified executable never becomes the selected target");
Check(AppTargetPolicy.FullScreenToggle(UserApp.Thorium)?.VirtualKey==0x7A&&AppTargetPolicy.FullScreenToggle(UserApp.YandexMusic) is null,"only known app fullscreen shortcut");
{
    var rk=new Clock();var rs=new VisualSession(rk,surface);
    var firstR=rs.Capture(rs.Id,surface,true)!.Value;
    var activeR=rs.Begin(rs.Id,firstR.Id,surface,true)!.Value;
    Check(rs.PromoteReviewed(rs.Id,surface,rk.GetTimestamp(),true) is null,"no reuse while action in flight");
    Check(rs.Finish(activeR,VisualSessionOutcome.Confirmed),"review round completed");
    var tickR=rk.GetTimestamp();
    Check(rs.PromoteReviewed(rs.Id,surface,tickR,false) is null,"undelivered frame never reused");
    Check(rs.PromoteReviewed(rs.Id,surface with{Pid=9999},tickR,true) is null,"different window never reuses frame");
    var promoted=rs.PromoteReviewed(rs.Id,surface,tickR,true)!.Value;
    Check(promoted.Id!=firstR.Id&&rs.Begin(rs.Id,firstR.Id,surface,true) is null,"reuse creates one fresh input lease");
    Check(rs.PromoteReviewed(rs.Id,surface,tickR,true) is null,"cannot issue two leases to a review frame");
    rk.Advance(12);
    Check(rs.Begin(rs.Id,promoted.Id,surface,true) is null,"reuse expiry measured from actual capture, not verification");
    Check(rs.PromoteReviewed(rs.Id,surface,tickR,true) is null,"old review cannot be promoted later");
}
Check(ViewingRoute.WorkScreen(["main","aux"],"main","main",false,false)=="aux","non-video task is routed off the viewing screen");
Check(ViewingRoute.WorkScreen(["main","aux"],"aux","main",false,false)=="aux","already safe window does not move");
Check(ViewingRoute.WorkScreen(["main","aux"],"main","main",true,false) is null,"non-video task cannot take over playing browser window");
Check(ViewingRoute.WorkScreen(["main","aux"],"main","main",true,true)=="main","explicit video task uses viewing window");
Check(ViewingRoute.WorkScreen(["main"],"main","main",false,false) is null,"one monitor stops unsafe navigation");
Check(ViewingRoute.WorkScreen(["main","aux","third"],"main","main",false,false) is null,"ambiguous spare screen does not guess");
Check(ViewingRoute.WorkScreen(["main","aux"],"main","",false,false) is null,"two protected windows fail closed");
Check(ViewingRoute.WorkScreen(["main","aux"],"main",null,false,false)=="main","without fullscreen session current monitor stays");
Check(ViewingRoute.PriorityScreen(["aux"],["main","aux"],"main")=="aux","second-only playback protects the second screen");
Check(ViewingRoute.PriorityScreen(["main","aux"],["main","aux"],"main")=="main","both video displays protect primary by priority");
Check(ViewingRoute.PriorityScreen(["aux","main"],["main","aux"],"main")=="main","priority does not depend on window enumeration");
Check(ViewingRoute.WorkScreen(["main","aux"],"main",ViewingRoute.PriorityScreen(["main","aux"],["main","aux"],"main"),false,false)=="aux","both playing still route ordinary work to secondary");
{
    FramePoint origin=new(600,680), hover=new(-1500,800), click=new(-1400,800);
    var flow=new SessionPointerReturn();
    flow.Begin(origin,10,true);flow.EndMove(hover,hover,11,true);
    flow.Begin(hover,11,true);flow.EndMove(click,click,12,true);
    Check(flow.Restore(click,12,true,true,true)==origin,"multi-step cursor returns once to the first point");
    Check(flow.Restore(click,12,true,true,true) is null,"no second restore");
    var user=new SessionPointerReturn();
    user.Begin(origin,10,true);user.EndMove(hover,hover,11,true);
    Check(user.Restore(hover,12,true,true,true) is null,"user input stamp prevents pointer restore");
    user.Begin(hover,13,true);user.EndMove(click,click,14,true);
    Check(!user.CanContinue,"user intervention cancels following dispatch as well as restore");
    Check(user.Restore(click,14,true,true,true) is null,"user motion between gestures cancels lifetime restore");
    var safety=new SessionPointerReturn();
    safety.Begin(origin,10,true);safety.EndMove(hover,hover,11,true);
    Check(safety.Restore(hover,11,false,true,true) is null&&safety.Restore(hover,11,true,false,true) is null&&safety.Restore(hover,11,true,true,false) is null,
        "held button or changed desktop or monitor forbids pointer restore");
    var keyOnly=new SessionPointerReturn();
    keyOnly.Begin(origin,10,false);keyOnly.EndMove(origin,null,11,false);
    Check(keyOnly.Restore(origin,11,true,true,true) is null,"keyboard-only command never moves pointer");
}
Console.WriteLine($"PASS {count}");
CursorChecks.Run();
class Clock:TimeProvider{long tick;public override long TimestampFrequency=>1000;public override long GetTimestamp()=>tick;public void Advance(int secs)=>tick+=secs*1000;}
class Fixture:ITestWindow{
 public State Value=new(Guid.NewGuid(),1,2,3,0,0,100,100,1,1,0,true); public int Clicks,Types,Scrolls,Opens,Focuses;public Action? OnRender;
 public (Direction,int) LastScroll;
 public bool Open(Target target){Opens++;return true;} public bool Focus(Target target){Focuses++;return true;} public State? Read()=>Value;
 public byte[] Render(){OnRender?.Invoke();return [1];}
 public bool FocusEditorAt(int x,int y){Clicks++;return true;} public bool InsertAndVerify(string text){Types++;return true;}
 public bool ScrollAndVerify(int x,int y,Direction direction,int rows){LastScroll=(direction,rows);Scrolls++;return true;}
}
class VisualTestBackend:IVisualInputBackend
{
 public readonly List<string> Events=[];
 public bool Authorized=true;
 public int FailMovesAfter=int.MaxValue;
 public bool StillAuthorized()=>Authorized;
 public bool HitsTarget(int x,int y)=>Authorized;
 public bool MoveTo(int x,int y){Events.Add("move");return --FailMovesAfter>=0;}
 public bool MouseDown(MouseSide b){Events.Add($"down:{b}");return true;}
 public bool MouseUp(MouseSide b){Events.Add($"up:{b}");return true;}
 public bool Wheel(int steps){Events.Add($"wheel:{steps}");return true;}
 public bool SendUnicode(string s){Events.Add($"text:{s}");return true;}
 public bool KeyDown(int k){Events.Add($"key+:{k}");return true;}
 public bool KeyUp(int k){Events.Add($"key-:{k}");return true;}
}
