using System.Text.Json;
using OpsDock.VoiceActions;

if(args is ["--ram-proof",var probeId] && Guid.TryParseExact(probeId,"N",out _))
{
    var h=FileHandoff.Create();
    var request=new Request(probeId,Operation.AppSessionFrame,DateTimeOffset.UtcNow.AddSeconds(50).ToUnixTimeMilliseconds(),SessionId:"synthetic");
    byte[] data=Enumerable.Range(0,60013).Select(i=>(byte)(i%251)).ToArray();
    var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    if(h.Enqueue(request)!=OfferStatus.Available||h.Claim(request)!=request||
       !FrameBuffer.Publish(probeId,data,ok=>done.TrySetResult(ok))||
       !h.Complete(request,"confirmed",new("synthetic_ram_frame_ready")))
        throw new InvalidOperationException("Failed to prepare RAM frame proof");
    if(!await done.Task.WaitAsync(TimeSpan.FromSeconds(50))||data.Any(b=>b!=0))
        throw new InvalidOperationException("RAM frame failed to transfer or clear");
    return;
}
int total=0;void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("OK "+name);total++;}
var time=new FakeClock();var calc=new FakeCalc();var replay=new Replay();var r=new Router(calc,replay,time);
string Request(string id,string op,long expiry)=>JsonSerializer.Serialize(new{version=1,id,operation=op,expires_unix_ms=expiry});
long now=time.GetUtcNow().ToUnixTimeMilliseconds();long valid=now+10000;
var caps=r.Run(Request("one","bridge.capabilities",valid));
Check(caps.status=="ok"&&caps.result!.operations!.Length==40&&JsonSerializer.Serialize(caps).Contains("\"schema\":\"opsdock.voiceactions.response.v1\""),"capabilities and fixed JSON shape");
Check(r.Run(Request("one","calculator.open",valid)).status=="duplicate"&&calc.Opens==0,"duplicate ID rejected across operations");
Check(r.Run(Request("tooLate","calculator.open",now)).status=="expired"&&calc.Opens==0,"expired launch rejected");
Check(r.Run(Request("tooFar","calculator.open",now+120001)).status=="bad_deadline","future deadline bounded");
Check(r.Run(Request("read","calculator.status",valid)).status=="ok"&&calc.Inspects==1&&calc.Opens==0,"read-only direct state");
Check(r.Run(Request("open","calculator.open",valid)).result is {launched:true,verified_window:true}&&calc.Opens==1,"verified launch contract");
Check(r.Run(Request("unsafe","calculator.keypad.seven",valid)).status=="needs_local_confirmation"&&calc.Opens==1,"JSON cannot remotely authorize keypad");
foreach(string j in new[]{Request("a","powershell",valid),Request("../escape","calculator.open",valid),Request("a","calculator.open",valid)[..^1]+",\"path\":\"a\"}",Request("a","calculator.open",valid)[..^1]+",\"id\":\"b\"}",new string('x',513),"[]"})Check(r.Run(j).status=="bad_request","strict request rejection");
replay.Fail=true;Check(r.Run(Request("store","calculator.open",valid)).status=="unavailable"&&calc.Opens==1,"replay store failure blocks launch");
var app=new CalcId(100,10,1,101,20,2);var state=new KeyState(app,50,144,new(-2560,180,0,1620),new(-1700,220,-1000,725),new(-1600,450,-1450,540),"1,2",true,true,true,true);
var permit=new DigitLease(time);
Check(!permit.Arm(state,false),"local consent required separately");
Check(permit.Arm(state,true)&&permit.Consume(state)&&!permit.Consume(state),"one-use negative-X mixed DPI geometry");
foreach(var changed in new[]{state with{Foreground=false},state with{Pristine=false},state with{Dpi=96},state with{Monitor=51},state with{Key=new(-1510,450,-1360,540)},state with{App=app with{AppBorn=25}},state with{RuntimeId="9,9"},state with{DirectInvoke=false}})
{Check(permit.Arm(state,true)&&!permit.Consume(changed)&&!permit.Consume(state),"changed foreground, app, geometry, DPI, or exact key invalidates");}
Check(!permit.Arm(state with{MonitorArea=new(-1500,180,0,1620)},true),"window straddling monitor refused");
Check(permit.Arm(state,true),"fresh permit");
time.Tick+=4000;Check(!permit.Consume(state),"four-second permit expires");
var shell=new FakeShell();var routerShell=new Router(calc,new Replay(),time,shell);
Check(routerShell.Run(Request("settings","windows.settings.status",time.GetUtcNow().ToUnixTimeMilliseconds()+1000)).result?.verified_window==true&&shell.LastSettings,"typed Settings status");
Check(routerShell.Run(Request("explorer","windows.explorer.status",time.GetUtcNow().ToUnixTimeMilliseconds()+1000)).result?.verified_window==true&&!shell.LastSettings,"typed Explorer status");
Check(routerShell.Run(Request("start","windows.start.secondary",time.GetUtcNow().ToUnixTimeMilliseconds()+1000)).status=="needs_local_confirmation"&&shell.Reads==2,"no Start invocation over CLI");
Check(routerShell.Run(Request("launch","windows.settings.open",time.GetUtcNow().ToUnixTimeMilliseconds()+1000)).status=="needs_local_confirmation"&&shell.Reads==2,"settings launch stays local");
var handoffRoot=Path.Combine(AppContext.BaseDirectory,"handoff-fixtures",Guid.NewGuid().ToString("N"));
var handoff=new FileHandoff(handoffRoot,time);
var v=new Router(calc,new Replay(),time,shell,handoff);
long now2=time.GetUtcNow().ToUnixTimeMilliseconds();long until=now2+10000;
var offer=v.Run(Request("lab","lab.editor.type",until));
Check(offer.status=="needs_local_confirmation" && handoff.Peek() is {Operation:Operation.LabEditorType},"typed request stages exactly one consent");
Check(v.Run(Request("unrelated","windows.start.primary",until)).status=="busy"&&handoff.Peek()?.Id=="lab","busy queue cannot overwrite shown request");
Check(v.Run(Request("lab","bridge.result",until)).status=="needs_local_confirmation","read-only polling sees selected request");
var pending=handoff.Peek()!.Value;
Check(handoff.Claim(pending with { Operation=Operation.LabEditorClick }) is null,"changed operation cannot claim");
Check(handoff.Claim(pending with { Id="other" }) is null,"changed ID cannot claim");
Check(handoff.Claim(pending)==pending&&handoff.Claim(pending) is null,"only one local consume");
Check(handoff.Complete(pending,"confirmed",new("own_test_ok",verified_window:true,action_sent:true)),"receipt saved only in fixed scope");
var received=v.Run(Request("lab","bridge.result",until));
Check(received.status=="confirmed"&&received.result?.action_sent==true,"same request status and fixed evidence returned");
Check(v.Run(Request("lab","lab.editor.type",until)).status=="duplicate","old network-free command ID stays consumed");
Check(v.Run(Request("new","lab.scroll.down",until)).status=="needs_local_confirmation","new local handoff after consumed one");
time.Tick+=10001;
Check(handoff.Peek() is null&&handoff.Claim(new("new",Operation.LabScrollDown,until)) is null,"expired handoff not visible or runnable");
Check(handoff.Enqueue(new("evil",Operation.Open,time.GetUtcNow().ToUnixTimeMilliseconds()+1000))==OfferStatus.Unavailable,"direct commands cannot masquerade as approval");
Check(HandoffPolicy.Explain(Operation.LabPhysicalClick)?.Contains("разрешения",StringComparison.Ordinal)==true,"physical action needs in-window consent");

Check(handoff.Read("new")?.Status=="expired","expired request has a terminal receipt");
var next = new Request("next",Operation.ExplorerFocus,time.GetUtcNow().ToUnixTimeMilliseconds()+10000);
Check(handoff.Enqueue(next)==OfferStatus.Available && handoff.Claim(next)==next,"claim second action");
Check(handoff.Read("next")?.Status=="claimed","poll during action does not lose the request");
Check(handoff.Complete(next,"cancelled",new("local_cancel")) && handoff.Read("lab")?.Status=="confirmed","independent terminal receipts");
Check(!handoff.Complete(next,"confirmed",new("late")),"terminal receipt is immutable");
var deadline=time.GetUtcNow().AddSeconds(10).ToUnixTimeMilliseconds();
var scoped=Request("sequence","lab.window.sequence",deadline);
Check(LocalControl.Submit(scoped,v,handoff).status=="needs_local_confirmation","sequence waits for a shown local request");
var sequence=handoff.Peek()!.Value;
Check(handoff.Claim(sequence)==sequence&&handoff.Complete(sequence,"executing",new("step_3_input")),"sequence step persisted before dispatch");
Check(LocalControl.Submit(scoped,v,handoff) is {status:"executing",result.state:"step_3_input"}&&handoff.Peek()==null,
    "disconnected caller recovers current step without repeating input");
var recovered=new FileHandoff(handoffRoot,time);
Check(recovered.Claim(sequence)==null,"host restart cannot reclaim input");
time.Tick+=10001;
Check(LocalControl.Submit(scoped,v,recovered) is {status:"requested_unverified",result.state:"step_3_input"}&&recovered.Peek()==null,
    "interrupted sequence stops with its exact step after deadline");
var later=time.GetUtcNow().AddSeconds(10).ToUnixTimeMilliseconds();
Check(LocalControl.Submit(Request("sequence","windows.explorer.open",later),v,recovered).status=="duplicate","changed operation cannot inherit a receipt");
Check(LocalControl.Submit(Request("sequence","bridge.result",later),v,recovered).result?.state=="step_3_input","same ID read only reconciliation");
Check(LocalControl.Submit(Request("no-hidden-capture","desktop.screen.primary",later),v,recovered).status=="local_action_unavailable"&&recovered.Peek()==null,"unapproved monitor operation cannot leave a pending queue");
string reviewed=Request("accepted-layout","lab.window.sequence",later);
Check(LocalControl.Submit(reviewed,v,recovered).status=="needs_local_confirmation" && recovered.Peek() is {} one &&
    recovered.Claim(one)==one&&recovered.Complete(one,"confirmed",new("final_step", display_verified:true)),
    "portable command executed once");
Check(LocalControl.Submit(reviewed,v,recovered) is {status:"confirmed",result.display_verified:true}&&recovered.Peek()==null,
    "reconnect after lost reply reports verified result without another action");
const string visualRequest = """{"version":1,"id":"next","operation":"desktop.screen.calculator.click","expires_unix_ms":123,"frame_id":"frame","x":10,"y":20}""";
Check(Router.TryParse(visualRequest,out var visualParsed) && visualParsed.FrameId=="frame" && visualParsed.X==10 && visualParsed.Y==20,"visual accepts exact scoped reference");
Check(!Router.TryParse(visualRequest.Replace("\"frame\",","\"../other\","),out _),"visual rejects path-like frame");
Check(!Router.TryParse(visualRequest.Replace("\"x\":10","\"x\":-10"),out _),"visual rejects negative local pixels");
Check(!Router.TryParse(visualRequest.Replace("desktop.screen.calculator.click","calculator.open"),out _),"visual fields are not accepted by ordinary actions");
const string g = """{"version":1,"id":"next","operation":"desktop.screen.gesture","expires_unix_ms":123,"gesture":{"frame":"frame","kind":"drag","x":10,"y":20,"to_x":50,"to_y":40,"button":"right"}}""";
Check(Router.TryParse(g,out var item) && item.Gesture is {Kind:"drag",Button:"right",ToX:50},"gestures use structured data");
Check(!Router.TryParse(g.Replace("\"right\"","\"execute\""),out _),"gesture disallows unknown buttons");
Check(!Router.TryParse(g.Replace("\"to_x\":50","\"filename\":\"x\""),out _),"gesture disallows paths");
var safe=new Router(calc,new Replay(),time);
Check(safe.Run(g.Replace("123",(time.GetUtcNow().ToUnixTimeMilliseconds()+10000).ToString(System.Globalization.CultureInfo.InvariantCulture))).status=="bad_request","gesture parser never dispatches input by itself");
const string layoutCmd = """{"version":1,"id":"next","operation":"desktop.window.layout","expires_unix_ms":123,"layout":{"frame":"frame","mode":"move-monitor","display":"secondary"}}""";
Check(Router.TryParse(layoutCmd,out var parsedLayout) && parsedLayout.Layout is {Mode:"move-monitor",Display:"secondary"},"layout names secondary monitor");
Check(!Router.TryParse(layoutCmd.Replace("\"secondary\"","\"DISPLAY999\""),out _),"layout rejects arbitrary monitor labels");
Check(!Router.TryParse(layoutCmd.Replace("\"move-monitor\"","\"maximize\""),out _),"layout rejects stray arguments for maximize");
var audioRouter=new Router(calc,new Replay(),time,audioLevel:()=>42);
var audioReply=audioRouter.Run(Request("audio","desktop.audio.status",time.GetUtcNow().ToUnixTimeMilliseconds()+10000));
Check(audioReply.status=="ok"&&audioReply.result?.state=="default_output_volume_42","read audio requires no visual frame");
const string vcmd = """{"version":1,"id":"next","operation":"desktop.audio.set","expires_unix_ms":123,"volume":{"delta":-5}}""";
Check(Router.TryParse(vcmd,out var volumeReq)&&volumeReq.Volume is {Delta:-5,Level:null},"audio request accepts signed delta");
Check(!Router.TryParse(vcmd.Replace("-5","-101"),out _),"audio request rejects out of range");
Check(!Router.TryParse(vcmd.Replace("\"delta\":-5","\"delta\":-5,\"level\":20"),out _),"audio request rejects ambiguous level and delta");
var memoryId=Guid.NewGuid().ToString("N");
var memoryBytes=Enumerable.Range(1,63).Select(i=>(byte)i).ToArray();
Check(FrameBuffer.Publish(memoryId,memoryBytes),"RAM frame accepted");
Check(await FrameBuffer.Read(memoryId,1,16) is null,"RAM frame rejects skipped offsets");
await Task.Delay(45);
var m1=await FrameBuffer.Read(memoryId,0,16);
await Task.Delay(45);
var m2=await FrameBuffer.Read(memoryId,16,47);
Check(m1 is {Offset:0,Total:63}&&m2 is {Offset:16,Total:63}&&
      m1.Value.Data.Concat(m2.Value.Data).SequenceEqual(Enumerable.Range(1,63).Select(i=>(byte)i)),
      "RAM frame delivers exact bytes");
Check(SpinWait.SpinUntil(()=>memoryBytes.All(b=>b==0),300),"RAM frame zeros buffer after transfer");
var memoryCancel=Enumerable.Repeat((byte)19,40).ToArray();
Check(FrameBuffer.Publish(Guid.NewGuid().ToString("N"),memoryCancel),"RAM frame cancel fixture");
FrameBuffer.Cancel();
Check(SpinWait.SpinUntil(()=>memoryCancel.All(b=>b==0),500),"RAM frame zeros buffer after cancel");
var diagnostic=ExecutionTrace.Render("some-test-request",Operation.VisualGestureProposal,TracePhase.Input,TraceResult.Unverified,TraceCause.Unknown,321);
using var diagnosticJson=JsonDocument.Parse(diagnostic);
var traceNames=diagnosticJson.RootElement.EnumerateObject().Select(x=>x.Name).ToArray();
Check(traceNames.SequenceEqual(["utc","correlation","operation","stage","outcome","cause","ms"])&&
      !diagnostic.Contains("some-test-request")&&diagnosticJson.RootElement.GetProperty("ms").GetInt64()==321,"trace stores timing only with opaque correlation");
Check(ExecutionTrace.Classify("unsafe arbitrary payload")==TraceCause.Unknown,"trace never uses arbitrary reason as raw text");
const string mCapture="""{"version":1,"id":"next","operation":"desktop.screen.secondary","expires_unix_ms":123,"session":"known-session"}""";
Check(Router.TryParse(mCapture,out var staged)&&staged.SessionId=="known-session","multi-step protocol binds next capture");
Check(!Router.TryParse(mCapture.Replace("desktop.screen.secondary","calculator.open"),out _),"ordinary launch cannot claim a visual session");
const string mClick="""{"version":1,"id":"next","operation":"desktop.screen.gesture","expires_unix_ms":123,"session":"known-session","gesture":{"frame":"frame","kind":"click","button":"left","x":10,"y":20,"expect_calc":"789"}}""";
Check(Router.TryParse(mClick,out var m)&&m.SessionId=="known-session"&&m.Gesture?.ExpectedCalcDisplay=="789","multi-step click requires an exact verifier");
Check(!Router.TryParse(mClick.Replace("789","not a number"),out _),"multi-step verifier cannot carry raw text");
const string opn="""{"version":1,"id":"new","operation":"pult.session.open","expires_unix_ms":123,"app":"thorium","monitor":"secondary"}""";
Check(Router.TryParse(opn,out var openedApp)&&openedApp.App=="thorium"&&openedApp.Monitor=="secondary","ordinary startup accepts one allowed application and display");
Check(!Router.TryParse(opn.Replace("thorium","cmd.exe"),out _),"ordinary startup rejects arbitrary executable");
const string verify="""{"version":1,"id":"new","operation":"pult.session.verify","expires_unix_ms":123,"session":"known","frame_id":"seen","verification":"confirmed"}""";
Check(Router.TryParse(verify,out var parsedReview)&&parsedReview.FrameId=="seen"&&parsedReview.Verification=="confirmed","visual reply can be inspected before next action");
Check(!Router.TryParse(verify.Replace("confirmed","retry-blind"),out _),"verification does not accept automatic retries");
const string wall="""{"version":1,"id":"next","operation":"desktop.wallpaper.set","expires_unix_ms":123,"image_path":"E:\\Art\\wall.jpg"}""";
Check(Router.TryParse(wall,out var img)&&img.ImagePath is not null,"wallpaper command requires a selected local image");
Check(!Router.TryParse(wall.Replace("E:\\\\Art\\\\wall.jpg","https://example.test/guess.jpg"),out _),"wallpaper command rejects loading from network");
var wallpaperRouter=new Router(calc,new Replay(),time,wallpaperStatus:()=>true);
Check(wallpaperRouter.Run(Request("wall-read","desktop.wallpaper.status",time.GetUtcNow().ToUnixTimeMilliseconds()+10000)).result?.state=="wallpaper_configured","wallpaper status does not need a capture");
const string steamCmd="""{"version":1,"id":"next","operation":"steam.game.open","expires_unix_ms":123,"game":"Example Game"}""";
Check(Router.TryParse(steamCmd,out var steamReq)&&steamReq.GameName=="Example Game","Steam command takes an exact game name");
Check(!Router.TryParse(steamCmd.Replace("Example Game","Example\\nGame"),out _),"Steam command rejects control characters");
var steamRouter=new Router(calc,new Replay(),time,steamLibrary:()=>13);
Check(steamRouter.Run(Request("steam-read","steam.library.status",time.GetUtcNow().ToUnixTimeMilliseconds()+10000)).result?.state=="steam_installed_games_13","Steam library check needs no UI action");
var bootStore=new FileHandoff(Path.Combine(Path.GetTempPath(),"OpsDock-Boot-"+Guid.NewGuid().ToString("N")),time);
var bt=time.GetUtcNow().ToUnixTimeMilliseconds();
var bootReq=new Request("last-session",Operation.AppSessionOpen,bt+10000,App:"thorium",Monitor:"primary");
Check(bootStore.Enqueue(bootReq)==OfferStatus.Available&&bootStore.QueuedSince(bootReq,bt)&&
      !bootStore.QueuedSince(bootReq,bt+1),"cold-start gate rejects request queued before this application instance");
if(bootStore.Claim(bootReq) is {} pendingBoot)bootStore.Complete(pendingBoot,"cancelled",new("prior_boot"));
{
    string profile=Path.Combine(Path.GetTempPath(),"opsdock-hints-proof-"+Guid.NewGuid().ToString("N"));
    try
    {
        const string hintApp="yandex-music", build="15-caf1", updated="16-caf2";
        var h=new AppHints(profile);
        Check(h.For(hintApp,build).Length==0,"no speculative application hints");
        Check(!h.Observe(hintApp,build,AppHints.VolumeHover,"scroll","click",true),"wrong observed steps do not teach hover");
        Check(!h.Observe("thorium",build,AppHints.VolumeHover,"move","click",true),"recipe bound to correct application");
        Check(h.Observe(hintApp,build,AppHints.VolumeHover,"move","click",true),"successful hover and click learn a recipe");
        Check(new AppHints(profile).For(hintApp,build).SequenceEqual([AppHints.VolumeHover]),"learned hint survives process/profile reload");
        Check(h.For(hintApp,updated).Length==0,"no old hint after changing app build");
        Check(h.Observe(hintApp,build,AppHints.PlaylistScroll,"scroll","click",true)&&h.For(hintApp,build).Length==2,"per-app multiple independent hints");
        Check(h.Observe(hintApp,build,AppHints.VolumeHover,null,null,false)&&h.For(hintApp,build).SequenceEqual([AppHints.PlaylistScroll]),"failed validation invalidates only the failed recipe");
        Check(!h.Observe(hintApp,build,"arbitrary text",null,null,true),"no free-form data in stored hints");
        var json=File.ReadAllText(Path.Combine(profile,"pult-app-hints.v1.json"));
        Check(!json.Contains("x\":")&&!json.Contains("y\":")&&!json.Contains("frame",StringComparison.OrdinalIgnoreCase),"no positions or screenshots in profile");
        File.WriteAllText(Path.Combine(profile,"pult-app-hints.v1.json"),"{broken");
        Check(h.For(hintApp,build).Length==0,"corrupt file is ignored");
    }
    finally{if(Directory.Exists(profile))Directory.Delete(profile,true);}
    const string hintReq="""{"version":1,"id":"verify","operation":"pult.session.verify","expires_unix_ms":123,"session":"known","frame_id":"fresh","verification":"confirmed","hint":"yandex-volume-hover"}""";
    Check(Router.TryParse(hintReq,out var hreq)&&hreq.Hint==AppHints.VolumeHover,"verified request carries a scoped hint");
    Check(!Router.TryParse(hintReq.Replace("yandex-volume-hover","unknown-data"),out _),"unknown hints rejected by protocol");
    Check(!Router.TryParse(hintReq.Replace("pult.session.verify","pult.session.close"),out _),"other commands cannot alter the hints");
}

{
    string ctxProfile=Path.Combine(Path.GetTempPath(),"opsdock-context-proof-"+Guid.NewGuid().ToString("N"));
    try
    {
        const string ctxApp="yandex-music",ctxBuild="2-abcdef";
        var ctxHints=new AppHints(ctxProfile);
        Check(AppHints.Learn(ctxApp,"volume",null,"click") is null,"plain click never teaches a recipe");
        Check(AppHints.Learn(ctxApp,null,"move","click") is null,"no automatic inference without task context");
        var first=AppHints.Learn(ctxApp,"volume","move","click");
        Check(first==AppHints.VolumeHover,"auto learning chooses canonical volume hint");
        Check(ctxHints.Observe(ctxApp,ctxBuild,first,"move","click",true),"auto learning creates new entry");
        var file=Path.Combine(ctxProfile,"pult-app-hints.v1.json");
        var saved=File.ReadAllText(file);
        Check(ctxHints.Observe(ctxApp,ctxBuild,first,"move","click",true)&&File.ReadAllText(file)==saved,"repeated strategy is not duplicated");
        var updated=AppHints.Learn(ctxApp,"volume",null,"drag");
        Check(updated=="learned:volume:drag-control","new observed approach is encoded without coordinates");
        Check(!ctxHints.Observe(ctxApp,ctxBuild,updated,null,"drag",false)&&ctxHints.For(ctxApp,ctxBuild,"volume").SequenceEqual([AppHints.VolumeHover]),"unconfirmed new method cannot replace a proven method");
        Check(ctxHints.Observe(ctxApp,ctxBuild,updated,null,"drag",true)&&ctxHints.For(ctxApp,ctxBuild,"volume").SequenceEqual([updated!]),"verified change updates existing task entry");
        Check(ctxHints.For(ctxApp,ctxBuild,"choose-track").Length==0&&ctxHints.For("thorium",ctxBuild,"volume").Length==0,"task and app scope never cross");
        const string cmd="""{"version":1,"id":"new","operation":"pult.session.open","expires_unix_ms":123,"app":"yandex-music","monitor":"primary","intent":"volume"}""";
        Check(Router.TryParse(cmd,out var reqCtx)&&reqCtx.Intent=="volume","session carries a typed task context");
        Check(!Router.TryParse(cmd.Replace("\"volume\"","\"arbitrary input\""),out _),"arbitrary text rejected as context");
    }
    finally{if(Directory.Exists(ctxProfile))Directory.Delete(ctxProfile,true);}
}

{
    const string pselect="pinterest-choose-image",pdown="pinterest-download-image";
    Check(AppHints.Learn("thorium",pselect,null,"click") is null,"Pinterest selection requires confirmed pin result");
    Check(AppHints.Learn("thorium",pselect,null,"click","pin-opened")=="learned:pinterest-choose-image:feed-item-opened","Pinterest selection learns its own scoped recipe");
    Check(AppHints.Learn("thorium",pdown,"click","click","image-file-verified") is null,"undescribed clicks cannot teach Pinterest download");
    Check(AppHints.Learn("thorium",pdown,"menu-opened","click","image-file-verified")=="learned:pinterest-download-image:menu-download-verified","Pinterest download requires menu and a verified file");
    Check(AppHints.Learn("steam",pdown,"menu-opened","click","image-file-verified") is null,"same shape in another app cannot become Pinterest recipe");
    const string reqPin="""{"version":1,"id":"verify","operation":"pult.session.verify","expires_unix_ms":123,"session":"known","frame_id":"fresh","verification":"confirmed","milestone":"pin-opened"}""";
    Check(Router.TryParse(reqPin,out var validatedPin)&&validatedPin.Milestone=="pin-opened","browser outcomes use typed milestones");
    Check(!Router.TryParse(reqPin.Replace("pin-opened","anything else"),out _),"unknown browser outcomes never become memory");
}
{
    string wp=Path.Combine(Path.GetTempPath(),"opsdock-inbox-proof-"+Guid.NewGuid().ToString("N"));
    try
    {
        var wt=new FakeClock();var wh=new FileHandoff(wp,wt);
        using var wake=new ManualResetEventSlim();
        using var watcher=wh.WatchInbox(wake.Set);
        var reqWake=new Request("fastWake",Operation.AppSessionOpen,wt.GetUtcNow().ToUnixTimeMilliseconds()+25000,
            App:"yandex-music",Monitor:"primary");
        Check(watcher is not null&&wh.Enqueue(reqWake)==OfferStatus.Available&&wake.Wait(TimeSpan.FromSeconds(4)),"watcher wakes on real pending offer");
        Check(wh.Peek()==reqWake&&wh.Claim(reqWake)==reqWake&&wh.Claim(reqWake) is null,"wake does not bypass claim or allow replay");
        Check(wh.Complete(reqWake,"confirmed",new("proof")),"event-driven receipt confirmed");
    }
    finally{if(Directory.Exists(wp))Directory.Delete(wp,true);}
    const string reuseReq="""{"version":1,"id":"verify","operation":"pult.session.verify","expires_unix_ms":123,"session":"known","frame_id":"fresh","verification":"confirmed","reuse_frame":true}""";
    Check(Router.TryParse(reuseReq,out var rw)&&rw.ReuseFrame,"only explicit request can reuse frame");
    Check(!Router.TryParse(reuseReq.Replace("pult.session.verify","pult.session.open"),out _),"frame reuse restricted to verification");
}
Check(AppHints.Plan(AppHints.VolumeHover).SequenceEqual(["locate-player-volume","hover-volume-icon","wait-for-slider",
    "capture-fresh-frame","adjust-player-slider","verify-player-volume","leave-system-volume"]),"music recipe actually describes what to do");
Check(AppHints.Plan(AppHints.RevealControls).Contains("if-hidden-move-pointer-only")&&
    AppHints.Plan(AppHints.RevealControls).Contains("capture-fresh-frame"),"fullscreen recipe never clicks invisible controls");
Check(AppHints.Plan("learned:pinterest-download-image:menu-download-verified").Last()=="verify-new-image-file","Pinterest recipe verifies the downloaded file");
Check(AppHints.Plan("untyped instructions").Length==0,"no machine action plan for unknown memory");
{
    string oncePath=Path.Combine(Path.GetTempPath(),"opsdock-once-proof-"+Guid.NewGuid().ToString("N"));
    try
    {
        var onceTime=new FakeClock();var once=new FileHandoff(oncePath,onceTime);
        var reqOnce=new Request("bridgeOnce",Operation.AppSessionOpen,onceTime.GetUtcNow().ToUnixTimeMilliseconds()+30000,
            App:"yandex-music",Monitor:"primary");
        Check(once.Enqueue(reqOnce)==OfferStatus.Available&&once.Claim(reqOnce)==reqOnce,"combined request claimed once");
        var waiting=once.ReadUntilAsync(reqOnce.Id,TimeSpan.FromSeconds(3));
        Check(!waiting.IsCompleted,"single call waits past the claim");
        Check(once.Complete(reqOnce,"confirmed",new("proof"))&&waiting.GetAwaiter().GetResult()?.Status=="confirmed","single call receives terminal receipt");
        Check(once.ReadUntilAsync("unknownRequest",TimeSpan.FromMilliseconds(100)).GetAwaiter().GetResult() is null,"wait timeout does not retry or create request");
        Check(once.ReadUntilAsync("../invalid",TimeSpan.FromSeconds(1)).GetAwaiter().GetResult() is null,"invalid receipt id never starts watcher");
    }
    finally{if(Directory.Exists(oncePath))Directory.Delete(oncePath,true);}
}
{
    const string mediaAsk="""{"version":1,"id":"yt-seek","operation":"desktop.media.seek","expires_unix_ms":123,"app":"thorium","offset_seconds":-30}""";
    Check(Router.TryParse(mediaAsk,out var mediaParsed)&&mediaParsed.OffsetSeconds==-30&&mediaParsed.App=="thorium","verified media seconds are typed");
    Check(!Router.TryParse(mediaAsk.Replace("-30","-1801"),out _),"media seek bounded");
    Check(!Router.TryParse(mediaAsk.Replace("-30","0"),out _),"media no-op not accepted as seek");
    Check(!Router.TryParse(mediaAsk.Replace("thorium","steam"),out _),"media target app strictly limited");
    Check(!Router.TryParse(mediaAsk.Replace("desktop.media.seek","desktop.media.pause"),out _),"pause cannot carry a hidden seek");
    var nowMed=time.GetUtcNow().ToUnixTimeMilliseconds();
    var routeMed=new Router(new FakeCalc(),new Replay(),time,media:req=>
        req.Operation==Operation.MediaSeek&&req.OffsetSeconds==-30?("confirmed",new("media_seek_verified_90",display_verified:true)):("rejected",new("proof_mismatch")));
    var medResult=routeMed.Run(mediaAsk.Replace(":123",":"+(nowMed+30000)));
    Check(medResult.status=="confirmed"&&medResult.result is {display_verified:true},"native media sends confirmed result through normal bridge");
}
{
    string rdir=Path.Combine(Path.GetTempPath(),"opsdock-visible-proof-"+Guid.NewGuid().ToString("N"));
    try
    {
        var visible=new PultActionSummaryStore(rdir);
        visible.Observe(Operation.AppSessionOpen,"confirmed",new("not an action"));
        Check(visible.Read() is null,"opening a session is not an action result");
        visible.Observe(Operation.VisualGestureProposal,"requested_unverified",new("private payload",action_sent:true));
        Check(visible.Read()?.State=="awaiting-check","sent input is not a confirmed action");
        visible.Observe(Operation.AppSessionVerify,"confirmed",new("verified",display_verified:true));
        Check(visible.Read()?.State=="confirmed","control frame yields visible confirmation");
        visible.Observe(Operation.AppSessionClose,"confirmed",new("closed",cursor_state:"restored"));
        Check(visible.Read() is {State:"confirmed",Cursor:"restored"},"cursor result accompanies action receipt");
        visible.Observe(Operation.MediaPause,"requested_unverified",new("unverified"));
        Check(visible.Read() is {State:"unverified",Cursor:null},"uncertain direct action cannot reuse an old success");
        Check(!File.ReadAllText(Path.Combine(rdir,"pult-last-action.v1.json")).Contains("private payload"),"UI receipt stores no raw action details");
    }
    finally{if(Directory.Exists(rdir))Directory.Delete(rdir,true);}
}
Console.WriteLine($"PASS {total}");
sealed class FakeClock:TimeProvider{public long Tick;public override long TimestampFrequency=>1000;public override long GetTimestamp()=>Tick;public override DateTimeOffset GetUtcNow()=>DateTimeOffset.FromUnixTimeMilliseconds(1700000000000+Tick);}
sealed class FakeCalc:ICalculator{public int Inspects,Opens;public (string,Result) Inspect(){Inspects++;return("ok",new("verified_window"));} public (string,Result) Open(){Opens++;return("launched_and_verified",new("verified_window",true,true));}}
sealed class Replay:IReplay{private HashSet<string> ids=[];public bool Fail;public Claim Reserve(string id,long expiryMs,long n)=>Fail?Claim.Unavailable:ids.Add(id)?Claim.Accepted:Claim.Duplicate;}
sealed class FakeShell:IWindowsBridge {public bool LastSettings;public int Reads;public (string,Result) Inspect(bool settings){LastSettings=settings;Reads++;return("ok",new("verified_window",verified_window:true));}}
