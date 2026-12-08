using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using OpsDock.VoiceActions;
using OpsDock.VoiceActions.Windows;
using OpsDock.WindowActions;
using OpsDock.WindowActions.Wpf;
using OpsDock.WindowsShell;
using OpsDock.WindowsShell.Desktop;
using WinCmd=OpsDock.WindowsShell.Action;
using Operation=OpsDock.VoiceActions.Operation;
using WindowInput=OpsDock.WindowActions.Input;
using WpfButton=System.Windows.Controls.Button;
using WpfImage=System.Windows.Controls.Image;

namespace OpsDock.App;
public partial class ShellWindow
{
    private Window? _computerControl;
    internal void OpenComputerControl(Window owner,string? authorizedCalculatorFrame=null,bool allowCalculatorGestures=false,bool directLayoutOnly=false,bool modernEditorProof=false,bool multiCalculator=false,bool secondaryScope=false)
    {
        if(_computerControl is {} old){old.Activate();return;}
        var body=new StackPanel{Margin=new Thickness(18)};
        var popup=new Window{Owner=owner,Title="OpsDock | Пульт ПК — сеанс",Width=600,Height=550,Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        popup.SetResourceReference(BackgroundProperty,"AppBackgroundBrush");
        popup.SetResourceReference(ForegroundProperty,"PrimaryTextBrush");
        _computerControl=popup;
        var store=FileHandoff.Create();
        var trace=new ExecutionTrace(global::OpsDock.Infrastructure.AppPaths.RootDirectory);
        long requestStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        var desktop=new DesktopShell(()=>0);
        var shell=new Actions(desktop);
        var targets=new System.Windows.Controls.ComboBox();
        var calc=new Calculator();
        var captureRole=secondaryScope?Operation.ScreenSecondary:Operation.ScreenPrimary;
        VisualSession? runningSession=null; RoundFrame? sessionFrame=null;
        var editorProof=modernEditorProof&&authorizedCalculatorFrame is {} ticket?new ModernEditorProof(ticket):null;
        Request? shown=null, active=null;
        bool busy=false;
        long autoUntil=authorizedCalculatorFrame is null?0:DateTimeOffset.UtcNow.AddSeconds(multiCalculator?170:115).ToUnixTimeMilliseconds();
        string? autoFrame=directLayoutOnly?authorizedCalculatorFrame:null;
        bool autoCaptureUsed=directLayoutOnly;
        CalculatorGestureLease? gestureLease=null;
        (string FrameId, WindowIdentity Target, long Expiry, System.Windows.Forms.Screen Display)? editorLease=null;
        (string FrameId, WindowIdentity Target, long Expiry)? layoutLease=null;
        if(directLayoutOnly && authorizedCalculatorFrame is {} id && calc.ReadVisualWindow() is {} hand && WindowLayout.Identify(hand.Frame) is {} target)
            layoutLease=(id,target,autoUntil);
        var gestureCancellation=new System.Threading.CancellationTokenSource();
        (string Id, long Until, System.Drawing.Rectangle Bounds, string Device, KeyState Key)? visual=null;
        var summary=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)};
        var image=new WpfImage{Height=180};
        body.Children.Add(summary);
        body.Children.Add(targets);

        bool Fresh(Request r)=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()<r.ExpiryMs;
        void Refresh()
        {
            shown=store.Peek();
            targets.Items.Clear();
            targets.Visibility=Visibility.Collapsed;
            if (shown?.Operation is Operation.SettingsFocus or Operation.ExplorerFocus)
            {
                targets.Visibility=Visibility.Visible;
                foreach(var candidate in desktop.Candidates(shown.Value.Operation==Operation.SettingsFocus?Role.Settings:Role.Explorer))
                    targets.Items.Add(new ComboBoxItem { Tag=candidate, Content=$"Окно {candidate.Window:X} · ({candidate.Left}, {candidate.Top}) · {candidate.Dpi} DPI" });
                if(targets.Items.Count==1) targets.SelectedIndex=0;
            }
            summary.Text=shown is {} r?$"{HandoffPolicy.Explain(r.Operation)}\nID {r.Id}   ·   до {DateTimeOffset.FromUnixTimeMilliseconds(r.ExpiryMs).ToLocalTime():HH:mm:ss}": "Нет нового запроса для локального подтверждения.";
        }
        void Add(string name,Func<Task> run)
        {
            var b=new WpfButton{Content=name,Padding=new Thickness(6),Margin=new Thickness(0,3,0,3)};
            b.SetResourceReference(StyleProperty,"QuietButtonStyle");
            b.Click+=async(_,_)=>
            {
                if(!popup.IsActive||busy)return;
                busy=true;
                try{await run();}
                catch(Exception){if(active is {} r)Complete(r,"requested_unverified",new("no_blind_retry"));else status.Text="Не удалось безопасно выполнить действие.";}
                finally{busy=false;}
            };
            body.Children.Add(b);
        }
        void Complete(Request r,string final,Result result)
        {
            if(active!=r)return;
            active=null;
            bool saved=store.Complete(r,final,result);
            trace.Add(r,TracePhase.Complete,final switch {"confirmed"=>TraceResult.Ok,"cancelled"=>TraceResult.Cancelled,"rejected"=>TraceResult.Refused,_=>TraceResult.Unverified},requestStarted,final=="confirmed"?TraceCause.None:ExecutionTrace.Classify(result.state));
            status.Text=$"{final}: {result.state}"+(saved?"":" (результат не записался; действие не повторяю)");
            Refresh();
        }
        void ShowFrame(Ticket ticket)
        {
            using var stream=new MemoryStream(ticket.Png,false);
            var shot=new BitmapImage();
            shot.BeginInit();shot.CacheOption=BitmapCacheOption.OnLoad;shot.StreamSource=stream;shot.EndInit();shot.Freeze();
            image.Source=shot;
        }
        void LaunchFixture(Request r)
        {
            bool scroll=r.Operation is Operation.LabScrollDown or Operation.LabScrollUp;
            var target=scroll?Target.ScrollLab:Target.Editor;
            var lab=new LocalTestWindow{Owner=popup,InitialRow=r.Operation==Operation.LabScrollUp?4:1};
            lab.Closed+=()=>{if(active==r)Complete(r,"cancelled",new("owned_test_window_closed"));};
            lab.FrameReady+=ticket=>
            {
                if(active!=r)return;
                if(!Fresh(r)){Complete(r,"rejected",new("expired_before_window_consent"));return;}
                try
                {
                    if(ticket.Target.Target!=target){Complete(r,"rejected",new("unexpected_window"));return;}
                    int x=ticket.Target.Width/2,y=ticket.Target.Height*2/3;
                    int? before=lab.FirstVisibleRow();
                    WindowInput input=r.Operation switch
                    {
                        Operation.LabScrollDown=>new WindowInput.Scroll(x,y,Direction.Down,3),
                        Operation.LabScrollUp=>new WindowInput.Scroll(x,y,Direction.Up,2),
                        Operation.LabEditorClick=>new WindowInput.Click(x,y),
                        _=>new WindowInput.Type("Привет, это Толян")
                    };
                    bool ok=lab.RunInput(ticket.Id,input);
                    int? after=lab.FirstVisibleRow();
                    ShowFrame(ticket);
                    Complete(r,ok?"confirmed":"rejected",new(ok?(scroll?$"scroll_rows_{before:00}_to_{after:00}":"own_window_action_verified"):"own_window_action_not_applied",
                        verified_window:true,action_sent:ok));
                }
                catch(Exception){Complete(r,"requested_unverified",new("own_window_no_retry"));}
            };
            if(!lab.Run(new(Named.Open,target))){Complete(r,"rejected",new("owned_fixture_not_open"));return;}
            status.Text="Нужно одно отдельное разрешение снимка и ввода кнопкой в открытом тестовом окне.";
            store.Complete(r,"waiting_for_window_consent",new("own_test_window_open",verified_window:true));
        }
        void LaunchPhysical(Request r)
        {
            var lab=new PhysicalCursorLab {Owner=popup,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                MayArm=()=>active==r&&Fresh(r)};
            lab.Completed+=(clicked,restored)=>
            {
                if(active!=r)return;
                Complete(r,clicked?"confirmed":"rejected",new(clicked?(restored?"owned_physical_click_cursor_restored":"owned_physical_click_cursor_left"):"owned_physical_not_verified",
                    verified_window:true,action_sent:clicked));
            };
            lab.Closed+=(_,_)=>{if(active==r)Complete(r,"cancelled",new("owned_physical_window_closed"));};
            lab.Show();
            store.Complete(r,"waiting_for_window_consent",new("physical_fixture_waits_for_local_mouse_consent"));
            status.Text="Перенесите всё тестовое окно на нужный монитор, затем один раз разрешите физический клик в нём.";
        }
        async Task Approve()
        {
            if(active is not null){status.Text="Сперва закончите или отмените текущее действие.";return;}
            Surface? selected = (targets.SelectedItem as ComboBoxItem)?.Tag as Surface?;
            if (targets.Visibility==Visibility.Visible && selected is null)
            {status.Text="Для фокуса выберите окно и разрешите запрос.";return;}
            if(shown is not {} expected||store.Claim(expected) is not {} r){status.Text="Запрос изменился, истёк или больше не доступен.";Refresh();return;}
            requestStarted=System.Diagnostics.Stopwatch.GetTimestamp();trace.Add(r,TracePhase.Accepted,TraceResult.Started,requestStarted);
            active=r;status.Text="Разрешение использовано; повторять автоматически не буду.";
            if(r.Operation is Operation.LabEditorClick or Operation.LabEditorType or Operation.LabScrollDown or Operation.LabScrollUp)
            {LaunchFixture(r);return;}
            if(r.Operation==Operation.LabPhysicalClick){LaunchPhysical(r);return;}
            if(r.Operation==Operation.VisualLayoutProposal)
            {
                var old=layoutLease;layoutLease=null;visual=null;gestureLease?.Dispose();gestureLease=null;
                if(!allowCalculatorGestures||old is not {} l||r.Layout is not {} plan||plan.FrameId!=l.FrameId||
                    l.Expiry<=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()||
                    calc.ReadVisualWindow() is not {} c||WindowLayout.Identify(c.Frame)!=l.Target)
                {Complete(r,"rejected",new("layout_window_not_verified"));return;}
                WindowPlacementAction? action=plan.Mode switch
                {
                    "move"=>WindowPlacementAction.MoveWithin,"move-monitor"=>WindowPlacementAction.MoveAcross,
                    "minimize"=>WindowPlacementAction.Minimize,"maximize"=>WindowPlacementAction.Maximize,
                    "restore"=>WindowPlacementAction.Restore,_=>null
                };
                if(action is null){Complete(r,"rejected",new("unknown_layout"));return;}
                string? monitor=null;
                if(action==WindowPlacementAction.MoveAcross)
                {
                    var found=WindowLayout.Displays().Where(m=>m.Primary==(plan.Display=="primary")).ToArray();
                    if(found is not [var to]){Complete(r,"rejected",new("monitor_selection_ambiguous"));return;}
                    monitor=to.Name;
                }
                var answer=await Task.Run(()=>WindowLayout.Run(l.Target,action.Value,()=>Fresh(r)&&
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()<l.Expiry&&!gestureCancellation.IsCancellationRequested,
                    monitor,plan.X,plan.Y));
                Complete(r,answer switch{LayoutResult.Confirmed=>"confirmed",LayoutResult.Rejected=>"rejected",_=>"requested_unverified"},
                    new(answer.ToString(),verified_window:answer==LayoutResult.Confirmed,action_sent:answer==LayoutResult.Confirmed));
                return;
            }
            if(r.Operation==Operation.VisualGestureProposal && editorProof is not null)
            {
                var oldEditor=editorLease;editorLease=null;
                if(oldEditor is not {} e || r.Gesture is not {Kind:"text",Text:{} sample} plan ||
                    plan.FrameId!=e.FrameId || e.Expiry<=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                {Complete(r,"rejected",new("editor_frame_missing_or_stale"));return;}
                long inputStart=System.Diagnostics.Stopwatch.GetTimestamp();
                var receipt=await Task.Run(()=>editorProof.TypeThenClear(e.Target,e.Display,sample,
                    ()=>Fresh(r)&&desktop.DefaultDesktop&&!gestureCancellation.IsCancellationRequested));
                trace.Add(r,TracePhase.Input,receipt.action_sent?TraceResult.Ok:TraceResult.Refused,inputStart);
                trace.Add(r,TracePhase.Verification,receipt.display_verified?TraceResult.Ok:TraceResult.Unverified,inputStart);
                Complete(r,receipt.display_verified?"confirmed":receipt.action_sent?"requested_unverified":"rejected",receipt);
                return;
            }
            if(r.Operation==Operation.VisualGestureProposal)
            {
                using var lease=gestureLease;gestureLease=null;visual=null;
                if(!allowCalculatorGestures||lease is null||r.Gesture is not {} proposal||!calc.TryFocusVisualCalculator())
                {Complete(r,"rejected",new("no_exact_gesture_lease_or_focus"));return;}
                var key=calc.ReadVisualSeven(allowCalculatorGestures);
                RoundAction? turn=null; string? beforeDisplay=null;
                if(multiCalculator)
                {
                    if(runningSession is null || sessionFrame is not {} sf || key is not {} actual || r.SessionId!=authorizedCalculatorFrame ||
                        proposal.ExpectedCalcDisplay is not {} expect || (beforeDisplay=calc.ReadScopedNumber(actual.App)) is null || beforeDisplay==expect ||
                        actual.App.Frame!=sf.Surface.Handle || actual.App.FramePid!=sf.Surface.Pid || actual.App.FrameBorn!=sf.Surface.ProcessBirth ||
                        (turn=runningSession.Begin(runningSession.Id,sf.Id,sf.Surface,true)) is null)
                    {Complete(r,"rejected",new("multi_step_gesture_scope_unverified"));return;}
                }
                long inputStart=System.Diagnostics.Stopwatch.GetTimestamp();
                var result=await Task.Run(()=>lease.Run(proposal,key,()=>!popup.Dispatcher.HasShutdownStarted&&
                    Fresh(r)&&desktop.DefaultDesktop&&!gestureCancellation.IsCancellationRequested));
                trace.Add(r,TracePhase.Input,result==GestureOutcome.DispatchedUnverified?TraceResult.Ok:TraceResult.Refused,inputStart);
                if(turn is {} liveTurn)
                {
                    bool settled=false;
                    if(result==GestureOutcome.DispatchedUnverified && key is {} bound)
                        for(int i=0;i<5;i++)
                        {
                            if(!Fresh(r))break;
                            if(calc.ReadScopedNumber(bound.App)==proposal.ExpectedCalcDisplay){settled=true;break;}
                            await Task.Delay(45);
                        }
                    runningSession?.Finish(liveTurn,settled?VisualSessionOutcome.Confirmed:
                        result==GestureOutcome.Rejected?VisualSessionOutcome.RejectedBeforeInput:VisualSessionOutcome.InputOutcomeUnknown);
                    trace.Add(r,TracePhase.Verification,settled?TraceResult.Ok:TraceResult.Unverified,inputStart);
                    Complete(r,settled?"confirmed":result==GestureOutcome.Rejected?"rejected":"requested_unverified",
                        new(settled?"calculator_expected_display_confirmed":"multi_step_result_unverified_no_repeat",
                        verified_window:true,action_sent:result==GestureOutcome.DispatchedUnverified,display_verified:settled));
                    return;
                }
                Complete(r,result==GestureOutcome.Rejected?"rejected":"requested_unverified",
                    new(result.ToString(),verified_window:result!=GestureOutcome.Rejected,action_sent:result==GestureOutcome.DispatchedUnverified));
                return;
            }
            if(r.Operation==Operation.VisualCalculatorClick)
            {
                var oldFrame=visual;visual=null;
                if(oldFrame is not {} v)
                { Complete(r,"rejected",new("frame_had_no_verified_calculator"));return; }
                if(v.Id!=r.FrameId)
                { Complete(r,"rejected",new("visual_frame_id_changed"));return; }
                if(v.Until<=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                { Complete(r,"rejected",new("visual_frame_expired"));return; }
                if(r.X is not {} x || r.Y is not {} y || x<0 || y<0 || x>=v.Bounds.Width || y>=v.Bounds.Height)
                { Complete(r,"rejected",new("visual_point_out_of_frame"));return; }
                if(!desktop.DefaultDesktop || !calc.TryFocusVisualCalculator())
                { Complete(r,"needs_user_focus",new("windows_did_not_focus_calculator_no_input"));return; }
                if(active!=r||!Fresh(r)||v.Until<=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()||!desktop.DefaultDesktop||
                    !System.Windows.Forms.Screen.AllScreens.Any(s=>s.DeviceName==v.Device&&s.Bounds==v.Bounds))
                { Complete(r,"rejected",new("visual_monitor_changed_or_expired"));return; }
                var answer=calc.InvokeVisualSeven(v.Key,v.Bounds.Left+x,v.Bounds.Top+y,true);
                Complete(r,answer.Status=="verified"?"confirmed":answer.Status=="rejected"?"rejected":"requested_unverified",answer.Data);
                return;
            }
            if(r.Operation is Operation.ScreenPrimary or Operation.ScreenSecondary)
            {
                var screen = r.Operation==Operation.ScreenPrimary ? System.Windows.Forms.Screen.PrimaryScreen
                    : System.Windows.Forms.Screen.AllScreens.Where(s=>!s.Primary).Take(2).ToArray() is [var secondary] ? secondary : null;
                if(screen is null || !desktop.DefaultDesktop || (!popup.IsActive&&autoUntil<=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) || !Fresh(r))
                { Complete(r,"rejected",new("requested_monitor_unavailable"));return; }
                visual=null;
                long focusStart=System.Diagnostics.Stopwatch.GetTimestamp();
                WindowIdentity? editing=null;
                if(editorProof is not null)
                {
                    if(editorProof.Find() is not {} editorId||!editorProof.Focus(editorId)||!editorProof.HasEmptyEditor(editorId))
                    { Complete(r,"rejected",new("notepad_unique_empty_document_not_confirmed"));return; }
                    editing=editorId;
                    if(System.Windows.Forms.Screen.FromHandle(editorId.Handle).DeviceName!=screen.DeviceName)
                    { Complete(r,"rejected",new("editor_not_on_selected_monitor"));return; }
                }
                if(editorProof is null && r.Operation==captureRole && autoUntil>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() && !calc.TryFocusVisualCalculator())
                { Complete(r,"needs_user_focus",new("windows_did_not_focus_calculator_no_capture"));return; }
                if(active!=r||!Fresh(r)||!desktop.DefaultDesktop){Complete(r,"rejected",new("capture_cancelled"));return;}
                trace.Add(r,TracePhase.Focus,TraceResult.Ok,focusStart);
                long captureStart=System.Diagnostics.Stopwatch.GetTimestamp();
                var bounds=screen.Bounds;
                if(bounds.Width<1 || bounds.Height<1 || (long)bounds.Width*bounds.Height>16000000)
                { Complete(r,"rejected",new("monitor_frame_too_large"));return; }
                var keyBefore=editorProof is null?calc.ReadVisualSeven(allowCalculatorGestures):null;
                layoutLease=null;
                var layoutBefore=allowCalculatorGestures&&calc.ReadVisualWindow() is {} one?WindowLayout.Identify(one.Frame):null;
                using var bitmap=new System.Drawing.Bitmap(bounds.Width,bounds.Height,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                using(var graphics=System.Drawing.Graphics.FromImage(bitmap))
                    graphics.CopyFromScreen(bounds.Location,System.Drawing.Point.Empty,bounds.Size,System.Drawing.CopyPixelOperation.SourceCopy);
                bool same=System.Windows.Forms.Screen.AllScreens.Any(s=>s.DeviceName==screen.DeviceName&&s.Bounds==bounds);
                if(!same || !desktop.DefaultDesktop || !Fresh(r))
                { Complete(r,"rejected",new("monitor_changed_no_image_exported"));return; }
                using var buffer=new MemoryStream();
                var codec=System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().Single(c=>c.FormatID==System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
                using(var options=new System.Drawing.Imaging.EncoderParameters(1))
                {
                    options.Param[0]=new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality,70L);
                    bitmap.Save(buffer,codec,options);
                }
                var key=editorProof is null?calc.ReadVisualSeven(allowCalculatorGestures):null;
                if(editorProof is not null)
                {
                    if(editing is not {} ed||!editorProof.HasEmptyEditor(ed))
                    {Complete(r,"rejected",new("editor_changed_during_capture"));return;}
                    editorLease=(r.Id,ed,DateTimeOffset.UtcNow.AddSeconds(105).ToUnixTimeMilliseconds(),screen);
                }
                long transferStart=System.Diagnostics.Stopwatch.GetTimestamp();
                if(!MonitorFrame.Drop(r.Id,buffer.ToArray(),ok=>trace.Add(r,TracePhase.Transfer,ok?TraceResult.Ok:TraceResult.Unverified,transferStart,ok?TraceCause.None:TraceCause.Transport)))
                { Complete(r,"rejected",new("could_not_store_authorized_frame"));return; }
                if(key is {} k && keyBefore==k && k.MonitorArea==new OpsDock.VoiceActions.Region(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom))
                {
                    long until=DateTimeOffset.UtcNow.AddSeconds(105).ToUnixTimeMilliseconds();
                    visual=(r.Id,until,bounds,screen.DeviceName,k);
                    gestureLease?.Dispose();
                    gestureLease=allowCalculatorGestures ? new CalculatorGestureLease(r.Id,until,k,bounds,screen.DeviceName,(System.Drawing.Bitmap)bitmap.Clone()) : null;
                    if(multiCalculator)
                    {
                        var mon=new MonitorStamp(screen.DeviceName,bounds.Left,bounds.Top,bounds.Width,bounds.Height,k.Dpi);
                        var surface=new SessionSurface(k.App.Frame,(int)k.App.FramePid,k.App.FrameBorn,mon);
                        runningSession??=new VisualSession(TimeProvider.System,surface,5);
                        sessionFrame=runningSession.Capture(runningSession.Id,surface,true);
                        if(sessionFrame is null)
                        {
                            MonitorFrame.Clear();gestureLease?.Dispose();gestureLease=null;visual=null;
                            Complete(r,"rejected",new("multi_step_monitor_or_window_changed"));return;
                        }
                    }
                }
                if(layoutBefore is {} target && calc.ReadVisualWindow() is {} afterLayout&&WindowLayout.Identify(afterLayout.Frame)==target)
                    layoutLease=(r.Id,target,DateTimeOffset.UtcNow.AddSeconds(105).ToUnixTimeMilliseconds());
                trace.Add(r,TracePhase.Capture,TraceResult.Ok,captureStart);
                trace.Add(r,TracePhase.FrameReady,TraceResult.Ok,requestStarted);
                Complete(r,"confirmed",new($"monitor_frame_ready_{bounds.Width}x{bounds.Height}_{bounds.Left},{bounds.Top}"+(editorLease is not null?"_editor_armed":visual is null?"_no_action_target":"_calculator_armed"),verified_window:visual is not null||editorLease is not null));
                return;
            }
            if(r.Operation==Operation.NotepadProof)
            {
                var screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(popup).Handle);
                var proof = await Task.Run(()=>NotepadProof.Run(screen,()=>Fresh(r)));
                Complete(r,proof.Verified?"confirmed":"requested_unverified",
                    new(proof.State,proof.Launched,proof.Window,proof.Input,proof.Verified));
                return;
            }
            if(r.Operation==Operation.DigitSeven)
            {
                var response=calc.AuthorizeAndInvokeSeven(true);
                string phase=response.Status switch{"verified"=>"confirmed","needs_user_focus"=>"needs_user_focus","rejected"=>"rejected",_=>"requested_unverified"};
                Complete(r,phase,response.Data);return;
            }
            WinCmd? command=r.Operation switch
            {
                Operation.SettingsOpen=>WinCmd.SettingsOpen,Operation.ExplorerOpen=>WinCmd.ExplorerOpen,
                Operation.StartPrimary=>WinCmd.StartPrimary,Operation.StartSecondary=>WinCmd.StartSecondary,
                Operation.SettingsFocus=>WinCmd.SettingsFocus,Operation.ExplorerFocus=>WinCmd.ExplorerFocus,_=>null
            };
            if(command is null){Complete(r,"rejected",new("unrecognized_local_action"));return;}
            var done=await Task.Run(()=>shell.Run(command.Value,true,selected));
            string phase2=done switch{Outcome.Verified=>"confirmed",Outcome.RequestedUnverified=>"requested_unverified",
                Outcome.NeedsUserFocus=>"needs_user_focus",_=>"rejected"};
            Complete(r,phase2,new(done.ToString(),verified_window:done==Outcome.Verified));
            await Task.CompletedTask;
        }
        Add("Проверить ожидающий запрос",()=>{Refresh();return Task.CompletedTask;});
        Add("Разрешить один показанный запрос",Approve);
        Add("Разрешить один сеанс: основной монитор и одна цифра в Калькуляторе",()=>{
            if(active is not null || !desktop.DefaultDesktop)return Task.CompletedTask;
            autoFrame=null;autoCaptureUsed=false;autoUntil=DateTimeOffset.UtcNow.AddSeconds(100).ToUnixTimeMilliseconds();
            status.Text="На 100 секунд: один снимок всего основного монитора и не более одного клика по подтверждённой цифре 7.";
            return Task.CompletedTask;
        });
        Add("Отменить действие без повторов",()=>{
            gestureCancellation.Cancel();MonitorFrame.Clear();runningSession?.Cancel();
            autoUntil=0;autoFrame=null;gestureLease?.Dispose();gestureLease=null;
            if(active is {} pending)Complete(pending,"cancelled",new("local_cancel"));
            else if(shown is {} s&&store.Claim(s) is {} queued)store.Complete(queued,"cancelled",new("local_cancel"));
            Refresh();return Task.CompletedTask;});
        Add("Подготовить свежий Calculator для отдельной пробы 7",async()=>{
            if(active is not null)return;
            var result=await Task.Run(calc.Open);
            status.Text=result.Status;
        });
        body.Children.Add(status);body.Children.Add(image);
        popup.Closed+=(_,_)=>{if(active is {} pending)Complete(pending,"cancelled",new("local_panel_closed"));_computerControl=null;};
        var timer = new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
        timer.Tick+=async(_,_)=>{
            if(busy)return;
            if(autoUntil>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() && active is null &&
                store.Peek() is {} offer && desktop.DefaultDesktop &&
                ((offer.Operation==captureRole && ((!autoCaptureUsed && (authorizedCalculatorFrame is null || offer.Id==authorizedCalculatorFrame)) || (multiCalculator&&autoCaptureUsed&&offer.SessionId==authorizedCalculatorFrame&&runningSession?.CanCapture==true))) ||
                (autoFrame is not null && ((!directLayoutOnly&&offer.Operation==Operation.VisualCalculatorClick && offer.FrameId==autoFrame) || (!directLayoutOnly&&(allowCalculatorGestures||modernEditorProof)&&offer.Operation==Operation.VisualGestureProposal&&offer.Gesture?.FrameId==autoFrame&&(!multiCalculator||offer.SessionId==authorizedCalculatorFrame)) || (allowCalculatorGestures&&offer.Operation==Operation.VisualLayoutProposal&&offer.Layout?.FrameId==autoFrame)))))
            {
                bool capture=offer.Operation==captureRole;
                if(capture){autoCaptureUsed=true;autoFrame=offer.Id;}else autoFrame=null;
                shown=offer;busy=true;
                try{await Approve();}
                catch(Exception){if(active is {} r)Complete(r,"requested_unverified",new("session_unverified_no_retry"));}
                finally{if(!(multiCalculator&&runningSession?.CanCapture==true)&&(!capture || (visual is null&&layoutLease is null&&editorLease is null))){autoUntil=0;autoFrame=null;}busy=false;}
                return;
            }
            if(active is {} pending && !Fresh(pending))
                Complete(pending,"requested_unverified",new("consent_expired_no_retry"));
            else if(active is null && shown is null) Refresh();
            else if(shown is {} oldRequest && !Fresh(oldRequest))
                summary.Text=$"Срок запроса {oldRequest.Id} истёк. Проверьте очередь для следующего запроса.";
        };
        popup.Closed+=(_,_)=>{timer.Stop();gestureCancellation.Cancel();MonitorFrame.Clear();runningSession?.Cancel();gestureLease?.Dispose();gestureLease=null;};
        Refresh();popup.Show();timer.Start();
        if(authorizedCalculatorFrame is not null)status.Text="Ожидаю заранее разрешённый запрос Калькулятора. Отдельных подтверждений не будет.";
    }
}