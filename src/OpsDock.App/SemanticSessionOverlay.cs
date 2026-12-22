using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using OpsDock.App.Services;
using W = System.Windows.Controls;

namespace OpsDock.App;

// Independent topmost status / control surface. Never captures ChatGPT's proprietary
// voice stream. Local voice uses its explicitly enabled microphone; ChatGPT mode
// reads the Windows default communications input endpoint peak only during active visible ChatGPT control, unless opted out.
// Reports are supplied by real session events.
internal sealed class SemanticSessionOverlay : Window
{
    private static System.Windows.Point? lastPosition;
    private readonly W.TextBlock title, scope, status, report, transcript, capability, peakStatus;
    private readonly W.StackPanel meter;
    private readonly ScaleTransform[] levelBars=new ScaleTransform[7];
    private readonly IconToggle microphone, spoken, frames, peakToggle;
    private readonly W.StackPanel details;
    private readonly W.Button expand, chatMic; private readonly W.Border modeMark;
    private bool expanded, unread;
    private readonly W.Border glass, edge, sheen;
    private int transition;
    private CaptureEndpointPeakMonitor? peakMonitor;
    private bool peakRequested,peakAvailable,chatModeActive,peakOptOut;
    private readonly W.Grid meterSlot;
    private readonly W.TextBlock meterUnavailable;
    private bool levelMotion;
    private readonly W.Button stop, change, copy, talk, panel;
    private bool syncing;
    private bool closingByOwner, userClosing;

    private static string T(string ru,string en)=>ConsumerAppearance.Tr(ru,en);
    internal SemanticSessionOverlay(Action onStop,Action onChange,Action onCopy,Action onPanel,
        Action<bool> onMic,Action<bool> onSpoken,Action<bool> onFrames,Action onTalk)
    {
        Title="OpsDock";
        Width=330; MinWidth=330; SizeToContent=SizeToContent.Height;
        MaxHeight=SystemParameters.WorkArea.Height*.80;
        WindowStyle=WindowStyle.None; ResizeMode=ResizeMode.NoResize;
        AllowsTransparency=true; Background=System.Windows.Media.Brushes.Transparent;
        Topmost=true; ShowActivated=false; ShowInTaskbar=false;
        SetResourceReference(ForegroundProperty,"PrimaryTextBrush");
        SetResourceReference(FontFamilyProperty,"ConsumerSmallFont");
        var root=new W.StackPanel {Margin=new(8)};
        var caption=new W.DockPanel {LastChildFill=true};
        // Icons keep the strip small; accessible names and tooltips explain each action.
        expand=IconButton("⌄","OverlayExpand",T("Настройки и сообщения","Settings and messages"),()=>SetExpanded(!expanded));
        stop=IconButton("■","OverlayStop",T("Остановить управление","Stop control"),onStop);
        stop.SetResourceReference(W.Control.BackgroundProperty,"DangerBackgroundBrush");
        stop.SetResourceReference(W.Control.ForegroundProperty,"DangerBrush");
        stop.SetResourceReference(W.Control.BorderBrushProperty,"DangerBrush");
        microphone=Toggle("🎙","OverlayMic",onMic);
        chatMic=IconButton("🎙","OverlayChatMicHelp",T("Микрофон включается и выключается в ChatGPT","Mute/unmute in ChatGPT"),()=>SetExpanded(true));
        foreach(var control in new W.Control[]{expand,stop,microphone,chatMic})
        {
            W.DockPanel.SetDock(control,W.Dock.Right);caption.Children.Add(control);
        }
        var heading=new W.StackPanel{VerticalAlignment=System.Windows.VerticalAlignment.Center,Cursor=System.Windows.Input.Cursors.SizeAll};
        title=new W.TextBlock {Text="OpsDock",FontWeight=FontWeights.SemiBold,FontSize=12};
        title.SetResourceReference(W.TextBlock.ForegroundProperty,"SecondaryTextBrush");
        heading.Children.Add(title);
        status=TextBlock(13,"PrimaryTextBrush");status.FontWeight=FontWeights.SemiBold;
        status.TextWrapping=TextWrapping.NoWrap;status.TextTrimming=TextTrimming.CharacterEllipsis;
        heading.Children.Add(status);
        modeMark=new W.Border{Width=3,Height=27,CornerRadius=new(1.5),Margin=new(0,0,6,0),VerticalAlignment=System.Windows.VerticalAlignment.Center};
        modeMark.SetResourceReference(W.Border.BackgroundProperty,"AccentBrush");
        W.DockPanel.SetDock(modeMark,W.Dock.Left);caption.Children.Add(modeMark);
        caption.Children.Add(heading);
        heading.MouseLeftButtonDown+=(_,e)=>{if(e.ButtonState==System.Windows.Input.MouseButtonState.Pressed)try{DragMove();}catch(InvalidOperationException){}};
        root.Children.Add(caption);

        details=new W.StackPanel{Margin=new(3,8,3,2),Visibility=Visibility.Collapsed,ClipToBounds=true};
        scope=TextBlock(12,"PrimaryTextBrush");scope.MaxHeight=44;details.Children.Add(scope);
        capability=TextBlock(11,"SecondaryTextBrush");details.Children.Add(capability);
        transcript=TextBlock(12,"SecondaryTextBrush");transcript.MaxHeight=42;details.Children.Add(transcript);
        meter=new W.StackPanel {Orientation=W.Orientation.Horizontal,Height=20,Visibility=Visibility.Collapsed,
            HorizontalAlignment=System.Windows.HorizontalAlignment.Center,VerticalAlignment=System.Windows.VerticalAlignment.Center};
        for(int i=0;i<levelBars.Length;i++)
        {
            var bar=new System.Windows.Shapes.Rectangle {Width=3,Height=20,RadiusX=1.5,RadiusY=1.5,Margin=new(1,0,1,0),
                RenderTransformOrigin=new System.Windows.Point(.5,.5)};
            bar.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"AccentBrush");
            levelBars[i]=new ScaleTransform(1,.12);
            bar.RenderTransform=levelBars[i];meter.Children.Add(bar);
        }
        meterUnavailable=new W.TextBlock{Text="—",FontSize=12,HorizontalAlignment=System.Windows.HorizontalAlignment.Center,
            VerticalAlignment=System.Windows.VerticalAlignment.Center,Visibility=Visibility.Collapsed};
        meterUnavailable.SetResourceReference(W.TextBlock.ForegroundProperty,"SecondaryTextBrush");
        meterSlot=new W.Grid {Width=38,Height=34,Margin=new(1,2,4,2),VerticalAlignment=System.Windows.VerticalAlignment.Center,
            Visibility=Visibility.Collapsed,ToolTip=T("Громкость микрофона; не запись и не распознавание речи.","Input loudness only; no recording or speech recognition.")};
        AutomationProperties.SetAutomationId(meterSlot,"OverlayInlineVoice");
        meterSlot.Children.Add(meter);meterSlot.Children.Add(meterUnavailable);
        W.DockPanel.SetDock(meterSlot,W.Dock.Right);
        caption.Children.Insert(caption.Children.Count-1,meterSlot);
        peakStatus=TextBlock(11,"SecondaryTextBrush");peakStatus.Visibility=Visibility.Collapsed;details.Children.Add(peakStatus);
        report=TextBlock(12,"PrimaryTextBrush");report.Margin=new(0,4,0,4);
        report.Text=T("Пока нет сообщений.","No messages yet.");
        var messageCard=new W.Border{CornerRadius=new(9),Padding=new(8,3,8,3),Margin=new(0,5,0,5),BorderThickness=new(1),
            Child=new W.ScrollViewer {Content=report,MaxHeight=82,VerticalScrollBarVisibility=W.ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=W.ScrollBarVisibility.Disabled}};
        messageCard.SetResourceReference(W.Border.BackgroundProperty,"ControlBackgroundBrush");
        messageCard.SetResourceReference(W.Border.BorderBrushProperty,"BorderBrush");
        details.Children.Add(messageCard);
        talk=Button(T("Говорить","Speak"),"OverlayTalk",onTalk);talk.ToolTip=T("Начать или завершить локальную голосовую команду.","Begin or finish a local voice command.");
        details.Children.Add(talk);
        var toggles=new W.WrapPanel {Margin=new(0,5,0,0)};
        peakToggle=Toggle("▂▅▇","OverlayChatPeak",SetPeakEnabled);
        peakToggle.ToolTip=T("Показывать громкость микрофона по умолчанию для звонков Windows. Может отличаться от микрофона ChatGPT. Без записи.","Show the Windows default communications input loudness. It may differ from the input selected in ChatGPT. No recording.");
        AutomationProperties.SetName(peakToggle,T("Показ громкости микрофона","Show microphone level"));
        spoken=Toggle("♪","OverlaySpeech",onSpoken);
        frames=Toggle("▣","OverlayFrames",onFrames);
        toggles.Children.Add(LabeledIcon(peakToggle,T("Громкость","Level")));
        toggles.Children.Add(LabeledIcon(spoken,T("Озвучка","Speech")));
        toggles.Children.Add(LabeledIcon(frames,T("Экран","Screen")));
        details.Children.Add(toggles);
        var actions=new W.WrapPanel();
        change=Button(T("Выбрать окна","Choose windows"),"OverlayScope",onChange);
        change.ToolTip=T("Остановить управление и выбрать другие окна или монитор.","Stop control and select other windows or monitor.");
        copy=IconButton("⧉","OverlayMcpCopy",T("Скопировать команду подключения","Copy connection command"),onCopy);
        panel=Button(T("Настройки","Settings"),"OverlayPanel",onPanel);panel.ToolTip=T("Открыть главное окно выбора и управления.","Open the main control selection panel.");
        actions.Children.Add(change);actions.Children.Add(panel);actions.Children.Add(copy);details.Children.Add(actions);
        root.Children.Add(details);
        // Layer independent glass from the readable foreground; no fake backdrop blur.
        glass=new W.Border{CornerRadius=new(19),IsHitTestVisible=false};
        edge=new W.Border{CornerRadius=new(19),BorderThickness=new(1),IsHitTestVisible=false};
        sheen=new W.Border{CornerRadius=new(18),BorderThickness=new(1),Margin=new(1),IsHitTestVisible=false};
        var card=new W.Grid {Margin=new(7)};
        card.Children.Add(glass);card.Children.Add(edge);card.Children.Add(sheen);card.Children.Add(root);
        AutomationProperties.SetAutomationId(card,"OpsDockSessionOverlay");
        Content=card;
        RefreshGlass();
        Loaded+=(_,_)=>{Place();EnsurePeak();};
        SystemParameters.StaticPropertyChanged+=SystemAppearanceChanged;
        LocationChanged+=(_,_)=>{if(IsLoaded&&double.IsFinite(Left)&&double.IsFinite(Top))lastPosition=new(Left,Top);};
        IsVisibleChanged+=(_,_)=>{if(!IsVisible){StopPeak();EndTransition();SetLevel(0);}else EnsurePeak();};
        Closing+=(_,_)=>{SystemParameters.StaticPropertyChanged-=SystemAppearanceChanged; EndTransition(); StopPeak();if(!closingByOwner){userClosing=true;onStop();}};
    }

    private static W.TextBlock TextBlock(int size,string brush)
    {
        var t=new W.TextBlock{FontSize=size,TextWrapping=TextWrapping.Wrap,Margin=new(0,2,0,2)};
        t.SetResourceReference(W.TextBlock.ForegroundProperty,brush);return t;
    }
    // Button appearance rather than checkbox, with accessible on/off description.
    private sealed class IconToggle : W.Button
    {
        private bool value;
        public bool IsChecked { get=>value;set{this.value=value;Opacity=value?1:.64;} }
    }
    private IconToggle Toggle(string glyph,string id,Action<bool> change)
    {
        var box=new IconToggle{FontSize=17,Width=34,Height=34,Padding=new(4),Margin=new(2),IsChecked=false}; SetIcon(box,glyph);
        box.SetResourceReference(StyleProperty,"QuietButtonStyle");
        AutomationProperties.SetAutomationId(box,id);
        box.Click+=(_,_)=>{if(!syncing){box.IsChecked=!box.IsChecked;change(box.IsChecked);}};
        return box;
    }
    private static W.StackPanel LabeledIcon(IconToggle icon,string caption)
    {
        var item=new W.StackPanel{Width=83,Margin=new(0,2,0,3)};
        item.SetBinding(VisibilityProperty,new System.Windows.Data.Binding("Visibility"){Source=icon});
        icon.HorizontalAlignment=System.Windows.HorizontalAlignment.Center;
        var text=new W.TextBlock{Text=caption,FontSize=11,TextAlignment=TextAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        text.SetResourceReference(W.TextBlock.ForegroundProperty,"SecondaryTextBrush");text.IsHitTestVisible=false;
        item.Children.Add(icon);item.Children.Add(text);return item;
    }
    private static void SetIcon(W.Button button,string kind)
    {
        if(button.Tag is string previous && previous==kind && button.Content is System.Windows.Shapes.Path)return;
        button.Tag=kind;
        string data=kind switch
        {
            "⌄" or "down"=>"M6,9 L12,15 18,9",
            "⌃" or "up"=>"M6,15 L12,9 18,15",
            "●" or "dot"=>"M12,7 A5,5 0 1 1 11.99,7 Z",
            "■"=>"M6,6 H18 V18 H6 Z",
            "🎙" or "mic"=>"M9,5 A3,3 0 0 1 15,5 V12 A3,3 0 0 1 9,12 Z M6,11 V12 A6,6 0 0 0 18,12 V11 M12,18 V21 M9,21 H15",
            "chatmic"=>"M9,5 A3,3 0 0 1 15,5 V12 A3,3 0 0 1 9,12 Z M6,11 V12 A6,6 0 0 0 18,12 V11 M12,18 V21 M9,21 H15",
            "muted"=>"M9,5 A3,3 0 0 1 15,5 V12 M6,11 V12 A6,6 0 0 0 16,16 M12,18 V21 M9,21 H15 M4,4 L20,20",
            "▂▅▇"=>"M4,10 V14 M8,6 V18 M12,3 V21 M16,7 V17 M20,11 V13",
            "♪"=>"M3,10 H7 L12,6 V18 L7,14 H3 Z M16,9 Q19,12 16,15 M19,6 Q24,12 19,18",
            "▣"=>"M3,5 H21 V16 H3 Z M12,16 V20 M8,20 H16",
            "⧉"=>"M8,3 H20 V15 H8 Z M4,8 H7 M4,8 V21 H16 V17",
            _=>"M6,6 H18 V18 H6 Z"
        };
        var shape=new System.Windows.Shapes.Path{Data=Geometry.Parse(data),Stretch=Stretch.Uniform,
            Width=20,Height=20,StrokeThickness=1.65,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round};
        shape.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding("Foreground"){Source=button});
        if(kind is "■" or "dot" or "●")
            shape.SetBinding(System.Windows.Shapes.Shape.FillProperty,new System.Windows.Data.Binding("Foreground"){Source=button});
        shape.IsHitTestVisible=false;button.Content=shape;
    }
    private static W.Button IconButton(string glyph,string id,string label,Action action)
    {
        var button=Button(glyph,id,action);SetIcon(button,glyph);
        button.Width=34;button.Height=34;button.MinHeight=34;button.Padding=new(4);button.Margin=new(2);button.FontSize=17;
        button.ToolTip=label;AutomationProperties.SetName(button,label);return button;
    }
    private bool MotionAllowed()=>IsLoaded&&IsVisible&&ConsumerAppearance.Read().LiveBackground&&
        SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
    private void SystemAppearanceChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if(e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
            Dispatcher.InvokeAsync(()=>{RefreshGlass();if(!MotionAllowed())EndTransition();});
    }
    private void RefreshGlass()
    {
        if(SystemParameters.HighContrast)
        {
            glass.SetResourceReference(W.Border.BackgroundProperty,System.Windows.SystemColors.WindowBrushKey);
            edge.SetResourceReference(W.Border.BorderBrushProperty,System.Windows.SystemColors.WindowTextBrushKey);
            glass.Opacity=1;glass.Effect=null;sheen.BorderBrush=null;return;
        }
        glass.SetResourceReference(W.Border.BackgroundProperty,"ConsumerGlassBrush");
        edge.SetResourceReference(W.Border.BorderBrushProperty,"ConsumerEdgeBrush");
        glass.Opacity=.94; // only the surface, never the text or controls
        glass.Effect=new DropShadowEffect{Color=System.Windows.Media.Colors.Black,Opacity=.28,BlurRadius=13,ShadowDepth=3,Direction=270};
        var shine=new LinearGradientBrush{StartPoint=new System.Windows.Point(0,0),EndPoint=new System.Windows.Point(.8,1)};
        shine.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(150,255,255,255),0));
        shine.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(20,255,255,255),.52));
        shine.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(40,255,255,255),1));
        shine.Freeze();sheen.BorderBrush=shine;
    }
    private void EndTransition()
    {
        ++transition;
        details.BeginAnimation(MaxHeightProperty,null);
        details.BeginAnimation(OpacityProperty,null);
        details.MaxHeight=double.PositiveInfinity;details.Opacity=1;
        details.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
    }
    private void SetExpanded(bool value)
    {
        if(value==expanded)return;
        double previous=details.Visibility==Visibility.Visible?details.ActualHeight:0;
        expanded=value;
        if(value)unread=false;
        RefreshExpand();
        if(MotionAllowed())
        {
            EndTransition();
            if(value)
            {
                details.Measure(new System.Windows.Size(Math.Max(180,Width-38),double.PositiveInfinity));
                var target=Math.Min(details.DesiredSize.Height,Math.Max(0,MaxHeight-65));
                details.MaxHeight=Math.Max(0,target);
                var animation=new DoubleAnimation(Math.Max(0,previous),Math.Max(0,target),TimeSpan.FromMilliseconds(185))
                {EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
                int epoch=++transition;
                animation.Completed+=(_,_)=>{if(epoch==transition)EndTransition();};
                details.BeginAnimation(MaxHeightProperty,animation);
                details.BeginAnimation(OpacityProperty,new DoubleAnimation(.25,1,TimeSpan.FromMilliseconds(150)));
            }
            else
            {
                details.Visibility=Visibility.Visible;
                details.MaxHeight=0;
                var animation=new DoubleAnimation(Math.Max(0,previous),0,TimeSpan.FromMilliseconds(140))
                {EasingFunction=new CubicEase{EasingMode=EasingMode.EaseIn}};
                int epoch=++transition;
                animation.Completed+=(_,_)=>{if(epoch==transition)EndTransition();};
                details.BeginAnimation(MaxHeightProperty,animation);
                details.BeginAnimation(OpacityProperty,new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(105)));
            }
        }
        else EndTransition();
        if(IsLoaded)Dispatcher.BeginInvoke(new Action(()=>{
            var bottom=SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight;
            if(Top+ActualHeight>bottom)Top=Math.Max(SystemParameters.VirtualScreenTop,bottom-ActualHeight-8);
        }),System.Windows.Threading.DispatcherPriority.Loaded);
    }
#if OPSDOCK_CONSUMER_VALIDATION
    internal static void VerifyCompactUiForQa()
    {
        int stopped=0;
        var overlay=new SemanticSessionOverlay(()=>stopped++,()=>{},()=>{},()=>{},_=>{},_=>{},_=>{},()=>{});
        try
        {
            overlay.Update(false,true,"Блокнот","Работаю",false,false,true,true,false,false);
            var card=(FrameworkElement)overlay.Content;
            void Capture(string name,bool compact)
            {
                overlay.EndTransition();
                void Invalidate(DependencyObject target)
                {
                    if(target is System.Windows.UIElement element) element.InvalidateMeasure();
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(target);i++) Invalidate(VisualTreeHelper.GetChild(target,i));
                }
                Invalidate(card);
                card.Measure(new System.Windows.Size(overlay.Width,double.PositiveInfinity));
                var height=card.DesiredSize.Height;
                if(height<=0 || height>500 || compact&&height>90 || !compact&&height<100)
                    throw new InvalidOperationException($"Unexpected session overlay dimensions: {height}");
                card.Arrange(new Rect(0,0,overlay.Width,height));card.UpdateLayout();
                var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(overlay.Width),
                    (int)Math.Ceiling(height),96,96,System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(card);
                var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using var output=System.IO.File.Create(System.IO.Path.Combine(OpsDock.Infrastructure.AppPaths.DataDirectory,name));
                encoder.Save(output);
            }
            Capture("overlay-compact.png",true);
            if(overlay.details.Visibility!=Visibility.Collapsed||overlay.expanded||overlay.Width>360)
                throw new InvalidOperationException("Overlay did not start as a compact strip.");
            overlay.Update(false,true,"QA","QA",false,false,false,false,false,false);
            if(overlay.peakRequested||overlay.meterSlot.Visibility!=Visibility.Visible||
                overlay.meterUnavailable.Visibility!=Visibility.Visible)
                throw new InvalidOperationException("Hidden overlay must not open microphone meter; default state missing.");
            overlay.SetPeakEnabled(false);
            if(!overlay.peakOptOut||overlay.meterSlot.Visibility!=Visibility.Collapsed)
                throw new InvalidOperationException("Inline meter opt-out did not hide the visualization.");
            overlay.Update(true,true,"QA","QA",true,true,false,false,false,true);
            overlay.SetLevel(.75);
            if(overlay.meter.Visibility!=Visibility.Visible||overlay.levelBars[3].ScaleY<.7)
                throw new InvalidOperationException("Inline local voice meter does not reflect actual supplied level.");
            Capture("overlay-voice-inline-local.png",true);
            overlay.SetLevel(0);
            if(overlay.levelBars[3].ScaleY!=.12)
                throw new InvalidOperationException("Inline meter did not clear to zero.");
            overlay.SetPeakEnabled(true);
            overlay.Update(false,true,"Блокнот","Работаю",false,false,true,true,false,false);
            overlay.SetReport("message","Synthetic report");
            if(overlay.expanded||!overlay.unread||overlay.details.Visibility!=Visibility.Collapsed)
                throw new InvalidOperationException("Normal report should not expand the overlay.");
            overlay.SetReport(T("Вопрос","Question"),"Synthetic question");
            if(!overlay.expanded||overlay.unread||overlay.details.Visibility!=Visibility.Visible)
                throw new InvalidOperationException("Question must be visible.");
            Capture("overlay-expanded.png",false);
            overlay.SetExpanded(false);
            if(overlay.details.Visibility!=Visibility.Collapsed||overlay.details.HasAnimatedProperties)
                throw new InvalidOperationException("Collapsed or reduced-motion overlay retained animations.");
            overlay.stop.RaiseEvent(new RoutedEventArgs(W.Button.ClickEvent));
            if(stopped!=1)throw new InvalidOperationException("Compact Stop not wired.");
        }
        finally{overlay.CloseFromSession();}
    }
#endif
    private void RefreshExpand()
    {
        SetIcon(expand,expanded?"up":unread?"dot":"down");
        string label=expanded?T("Свернуть","Collapse"):unread?T("Новое сообщение","New message"):T("Настройки и сообщения","Settings and messages");
        expand.ToolTip=label;AutomationProperties.SetName(expand,label);
    }
    private static W.Button Button(string label,string id,Action action)
    {
        var button=new W.Button{Content=label,Padding=new(10,6,10,6),Margin=new(0,4,5,1),MinHeight=32};
        button.SetResourceReference(StyleProperty,"QuietButtonStyle");
        AutomationProperties.SetAutomationId(button,id);
        button.Click+=(_,_)=>action();return button;
    }
    private void Place()
    {
        var work=SystemParameters.WorkArea;
        // The user can freely drag to another monitor. Retain the last position
        // for subsequent sessions while this instance runs, clamp off-screen.
        var position=lastPosition??new(work.Right-Width-18,work.Top+22);
        double x=position.X,y=position.Y;
        var left=SystemParameters.VirtualScreenLeft;var top=SystemParameters.VirtualScreenTop;
        var right=left+SystemParameters.VirtualScreenWidth;var bottom=top+SystemParameters.VirtualScreenHeight;
        if(!double.IsFinite(x)||!double.IsFinite(y)||x<left||x+ActualWidth>right||y<top||y+ActualHeight>bottom)
        {x=work.Right-Width-18;y=work.Top+22;}
        Left=x;Top=y;
    }

    internal void Update(bool localVoice,bool active,string scopeLabel,string stateText,
        bool micEnabled,bool micAvailable,bool speechEnabled,bool speechAvailable,bool frameEnabled,bool recording)
    {
        syncing=true;
        try
        {
            title.Text=localVoice?T("OpsDock · Локально","OpsDock · Local"):"OpsDock · ChatGPT";
            if(localVoice&&!SystemParameters.HighContrast)
                modeMark.Background=new SolidColorBrush(System.Windows.Media.Color.FromRgb(28,152,117));
            else modeMark.SetResourceReference(W.Border.BackgroundProperty,"AccentBrush");
            SetIcon(chatMic,"chatmic");
            scope.Text=T("Управление: ","Controlling: ")+scopeLabel;
            status.Text=recording?T("Слушаю…","Listening…"):active?T("В работе","Active"):T("Ожидаю запуска","Waiting");
            status.ToolTip=stateText;
            capability.Text=localVoice?T("Голос работает на компьютере. Экран не передаётся.","Voice runs on this computer; no screen sharing."):
                T("Микрофон и разговор включаются в ChatGPT. Здесь можно остановить управление и включить показ экрана.","Manage voice and mute in ChatGPT. Here you can stop control or enable screen sharing.");
            levelMotion=ConsumerAppearance.Read().LiveBackground;
            chatModeActive=!localVoice&&active;
            if(!chatModeActive&&peakRequested)StopPeak();
            microphone.Visibility=localVoice?Visibility.Visible:Visibility.Collapsed;
            chatMic.Visibility=localVoice?Visibility.Collapsed:Visibility.Visible;
            peakToggle.Visibility=localVoice?Visibility.Collapsed:Visibility.Visible;peakToggle.IsEnabled=chatModeActive;peakToggle.IsChecked=!peakOptOut;
            microphone.IsEnabled=localVoice&&active&&micAvailable;
            microphone.IsChecked=localVoice&&micEnabled;
            talk.Visibility=localVoice?Visibility.Visible:Visibility.Collapsed;talk.IsEnabled=localVoice&&active&&micEnabled&&micAvailable;
            talk.Content=recording?T("Готово · распознать","Done · recognize"):T("Говорить","Speak");
            SetIcon(microphone,micEnabled?"mic":"muted");
            microphone.ToolTip=micEnabled?T("Выключить микрофон OpsDock","Mute OpsDock microphone"):T("Включить микрофон OpsDock","Unmute OpsDock microphone");
            AutomationProperties.SetName(microphone,(string)microphone.ToolTip);
            spoken.IsEnabled=active&&speechAvailable;spoken.IsChecked=speechEnabled;
            spoken.ToolTip=speechEnabled?T("Выключить озвучку сообщений","Mute spoken messages"):T("Включить озвучку сообщений","Speak messages");
            AutomationProperties.SetName(spoken,(string)spoken.ToolTip);
            frames.Visibility=localVoice?Visibility.Collapsed:Visibility.Visible;
            frames.IsEnabled=!localVoice&&active;frames.IsChecked=!localVoice&&frameEnabled;
            frames.ToolTip=frameEnabled?T("Прекратить показ экрана","Stop screen sharing"):T("Показать экран ИИ","Share screen with AI");
            AutomationProperties.SetName(frames,(string)frames.ToolTip);
            copy.Visibility=localVoice?Visibility.Collapsed:Visibility.Visible;
            EnsurePeak();
            meterSlot.Visibility=(localVoice&&active&&micEnabled)||(chatModeActive&&!peakOptOut)?Visibility.Visible:Visibility.Collapsed;
            meter.Visibility=(localVoice&&active&&micEnabled)||(chatModeActive&&peakRequested&&peakAvailable)?Visibility.Visible:Visibility.Collapsed;
            meterUnavailable.Visibility=chatModeActive&&!peakOptOut&&!peakAvailable?Visibility.Visible:Visibility.Collapsed;
            meterSlot.ToolTip=localVoice?T("Громкость локального микрофона во время записи.","Local microphone level during active speech capture."):
                T("Громкость микрофона Windows для звонков; может отличаться от выбранного в ChatGPT. Без записи.","Windows default communications microphone level; may differ from ChatGPT. No recording.");
            peakStatus.Visibility=chatModeActive&&peakRequested?Visibility.Visible:Visibility.Collapsed;
            transcript.Visibility=localVoice&&micEnabled?Visibility.Visible:Visibility.Collapsed;
            if(!localVoice||!micEnabled)transcript.Text="";
            if(!(localVoice&&micEnabled&&recording)&&!(chatModeActive&&peakRequested&&peakAvailable))SetLevel(0);
        }
        finally {syncing=false;}
    }
    private void SetPeakEnabled(bool enabled)
    {
        peakOptOut=!enabled;
        if(!enabled){StopPeak();meterSlot.Visibility=Visibility.Collapsed;return;}
        EnsurePeak();
    }
    private void EnsurePeak()
    {
        if(peakOptOut||!chatModeActive||!IsVisible||!IsLoaded||peakRequested)return;
#if OPSDOCK_CONSUMER_VALIDATION
        // Synthetic fixture runs never interrogate the actual audio endpoint.
        if(Environment.GetEnvironmentVariable("OPSDOCK_QA_FIXTURE_EXE") is {Length:>0})return;
#endif
        meterSlot.Visibility=Visibility.Visible;
        meterUnavailable.Visibility=Visibility.Visible;
        peakRequested=true;peakAvailable=false;
        peakStatus.Text=T("Проверяю микрофон…","Checking microphone…");
        peakStatus.Visibility=Visibility.Visible;
        CaptureEndpointPeakMonitor? started=null;
        started=new CaptureEndpointPeakMonitor(value=>_ = Dispatcher.InvokeAsync(()=>
        {
            if(!ReferenceEquals(peakMonitor,started)||!peakRequested||!chatModeActive||!IsVisible)return;
            peakAvailable=value.HasValue;
            meter.Visibility=peakAvailable?Visibility.Visible:Visibility.Collapsed;
            meterUnavailable.Visibility=peakAvailable?Visibility.Collapsed:Visibility.Visible;
            SetLevel(value??0);
            peakStatus.Text=value is double reading?
                T("Громкость: ","Input level: ")+Math.Round(reading*100)+"%":
                T("Громкость недоступна. Записи нет.","Input level unavailable. No recording.");
        }));
        peakMonitor=started;
        started.Start();
    }
    private void StopPeak()
    {
        var old=peakMonitor;peakMonitor=null;
        peakRequested=false;peakAvailable=false;
        old?.Dispose();
        bool before=syncing;syncing=true;
        try{peakToggle.IsChecked=!peakOptOut;}
        finally{syncing=before;}
        peakStatus.Visibility=Visibility.Collapsed;
        meter.Visibility=Visibility.Collapsed;meterUnavailable.Visibility=Visibility.Collapsed;meterSlot.Visibility=Visibility.Collapsed;SetLevel(0);
    }

    internal void SetLevel(double value)
    {
        // Each bar represents the actual amplitude with a fixed visual
        // envelope. No synthetic/frequency data or ChatGPT voice is claimed.
        double level=double.IsFinite(value)?Math.Clamp(value,0,1):0;
        for(int i=0;i<levelBars.Length;i++)
        {
            var transform=levelBars[i];
            double target=.12+.88*level*(1-.18*Math.Abs(i-3));
            if(level>0&&levelMotion&&IsVisible&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast)
                transform.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(transform.ScaleY,target,TimeSpan.FromMilliseconds(70)));
            else{transform.BeginAnimation(ScaleTransform.ScaleYProperty,null);transform.ScaleY=target;}
        }
    }
    internal void SetTranscript(string text)=>transcript.Text=Limit(text,240);
    internal void SetReport(string kind,string text)
    {
        report.Text=Limit(kind+" · "+text,550);
        if(kind==T("Вопрос","Question")||kind==T("Уточнение","Clarification"))SetExpanded(true);
        else if(!expanded){unread=true;RefreshExpand();}
    }
    internal void CloseFromSession()
    {
        closingByOwner=true;
        if(!userClosing)Close();
    }
    private static string Limit(string text,int maximum)=>text.Length<=maximum?text:text[..maximum];
}
