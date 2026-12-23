using System.Windows;
using System.Windows.Threading;
using OpsDock.App.ViewModels;
using OpsDock.Infrastructure.Logging;

namespace OpsDock.App;

public partial class ShellWindow : Window
{
    private readonly LocalLogService _logService;
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _resizeSaveTimer;
    private bool _hasLoaded;
    private bool _consumerLiveBackground = true;
    private int _consumerModalDepth;
    private bool _consumerMotionClosed;
    private long _consumerMotionResumeTicket;
    private System.Windows.Controls.Grid? _animatedHoliday;
    private string? _consumerWavePalette;
    private long _holidayMotionStarts, _consumerWaveRebinds;
    private readonly List<Action> _holidayMotionCleanup = [];
    private DispatcherTimer? _consumerTipTimer;
    private int _consumerTipIndex = -1;
    private const int ConsumerTipCount = 12;

    public ShellWindow(ShellViewModel viewModel, LocalLogService logService)
    {
        InitializeComponent();
        DataContext = viewModel;
        _logService = logService;
        if (ConsumerBuild.Enabled)
        {
            Services.ConsumerTitleBar.Attach(this);
            SetResourceReference(LanguageProperty, "ConsumerLanguage");
            DeveloperShell.Visibility = Visibility.Collapsed;
            ConsumerHome.Visibility = Visibility.Visible;
            Title = "OpsDock";
            MinWidth = 540;
            MinHeight = 465;
            RefreshConsumerShows();
            AttachConsumerGlassResponse();
            foreach(var artwork in HolidayArtGroups())
                artwork.IsVisibleChanged += (_,_)=>RefreshConsumerAtmosphere(_consumerLiveBackground);
            AttachConsumerGitHub();
            AttachConsumerMenu();
            IsVisibleChanged += (_, _) => RefreshConsumerAtmosphere(Services.ConsumerAppearance.Read().LiveBackground);
            StateChanged += (_, _) => RefreshConsumerAtmosphere(Services.ConsumerAppearance.Read().LiveBackground);
            SystemParameters.StaticPropertyChanged += ConsumerSystemMotionChanged;
            Closed += (_, _) =>
            {
                SystemParameters.StaticPropertyChanged -= ConsumerSystemMotionChanged;
                _consumerMotionClosed=true;
                RefreshConsumerAtmosphere(false);
                DisposeSemanticConnection();
            };
        }

        Width = viewModel.Settings.WindowWidth;
        Height = viewModel.Settings.WindowHeight;
        viewModel.Settings.SettingsSaved += (_, settings) =>
        {
            Width = settings.WindowWidth;
            Height = settings.WindowHeight;
        };

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _refreshTimer.Tick += async (_, _) => await RefreshVisibleSectionAsync(viewModel);

        _resizeSaveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(800)
        };
        _resizeSaveTimer.Tick += async (_, _) => await PersistWindowSizeAsync(viewModel);

        Loaded += async (_, _) =>
        {
            if (_hasLoaded) return;
            _hasLoaded = true;
            if (ConsumerBuild.Enabled)
            {
                RefreshConsumerAtmosphere(Services.ConsumerAppearance.Read().LiveBackground);
                InitializeSemanticConnection();
                AttachConsumerTips();
                ConsumerSemanticButton.Focus();
                _=Dispatcher.InvokeAsync(()=>{if(IsVisible&&Services.ConsumerWelcome.ShowIfNeeded(this))OpenSemanticControl();},DispatcherPriority.ApplicationIdle);
                return;
            }
            await viewModel.Dashboard.LoadAsync();
            _refreshTimer.Start();
        };

        SizeChanged += (_, _) =>
        {
            if (_hasLoaded && WindowState == WindowState.Normal)
            {
                _resizeSaveTimer.Stop();
                _resizeSaveTimer.Start();
            }
        };

        Closed += (_, _) =>
        {
            _refreshTimer.Stop();
            _resizeSaveTimer.Stop();
        };
    }

    private void AdvanceConsumerTip()
    {
        if(!IsVisible || WindowState==WindowState.Minimized || !ConsumerHome.IsVisible) return;
        int next=Random.Shared.Next(ConsumerTipCount-1);
        if(_consumerTipIndex<0) next=Random.Shared.Next(ConsumerTipCount);
        else if(next>=_consumerTipIndex) next++;
        _consumerTipIndex=next;
        ConsumerTipText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty,$"CTip{next}");
        if(SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast &&
            Services.ConsumerAppearance.Read().LiveBackground)
        {
            var fade=new System.Windows.Media.Animation.DoubleAnimation(.35,1,TimeSpan.FromMilliseconds(380));
            ConsumerTipText.BeginAnimation(OpacityProperty,fade);
        }
        else ConsumerTipText.BeginAnimation(OpacityProperty,null);
    }

    private void AttachConsumerTips()
    {
        AdvanceConsumerTip();
        _consumerTipTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(12)};
        _consumerTipTimer.Tick+=(_,_)=>AdvanceConsumerTip();
        _consumerTipTimer.Start();
        Closed+=(_,_)=>{_consumerTipTimer?.Stop();_consumerTipTimer=null;};
    }

#if OPSDOCK_CONSUMER_VALIDATION
    internal void VerifyConsumerTipsForQa()
    {
        var seen=new HashSet<string>();
        for(int i=0;i<32;i++)
        {
            var previous=ConsumerTipText.Text;
            AdvanceConsumerTip();
            var current=ConsumerTipText.Text;
            if(string.IsNullOrWhiteSpace(current) || previous==current ||
                !Enumerable.Range(0,ConsumerTipCount).Any(n=>Equals(TryFindResource($"CTip{n}"),current)))
                throw new InvalidOperationException("Consumer hints must be valid and never repeat consecutively.");
            seen.Add(current);
        }
        if(seen.Count<2) throw new InvalidOperationException("Consumer hints are not rotating.");
    }
#endif

    private static async Task RefreshVisibleSectionAsync(ShellViewModel viewModel)
    {
        switch (viewModel.Navigation.CurrentSection)
        {
            case "Активность":
                await viewModel.Activity.LoadAsync();
                break;
            case "Обзор":
            case "Аналитика":
            case "Инструменты":
                await viewModel.Dashboard.LoadAsync();
                break;
        }
    }

    private async Task PersistWindowSizeAsync(ShellViewModel viewModel)
    {
        _resizeSaveTimer.Stop();
        if (WindowState != WindowState.Normal || !IsLoaded) return;

        try
        {
            var width = Math.Clamp(double.IsFinite(ActualWidth) ? ActualWidth : Width, 980, 1920);
            var height = Math.Clamp(double.IsFinite(ActualHeight) ? ActualHeight : Height, 680, 1440);
            await viewModel.Settings.SaveWindowSizeAsync(width, height);
        }
        catch (Exception exception)
        {
            try
            {
                await _logService.WriteAsync(LocalLogLevel.Warning, "window.size.persist.failed",
                    new Dictionary<string, object?> { ["exceptionType"] = exception.GetType().Name });
            }
            catch
            {
                // A failed size preference write must not interrupt window interaction.
            }
        }
    }

    private async void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string section }
            || DataContext is not ShellViewModel viewModel) return;

        viewModel.Navigation.NavigateTo(section);
        switch (section)
        {
            case "Обзор":
            case "Аналитика":
            case "Инструменты":
                await viewModel.Dashboard.LoadAsync();
                break;
            case "Активность":
                await viewModel.Activity.LoadAsync();
                break;
            case "Диагностика":
                await viewModel.Diagnostics.LoadAsync();
                break;
            case "Настройки":
                await viewModel.Settings.LoadAsync();
                break;
        }
    }

    internal void OpenConsumerStatistics()
    {
        if (!ConsumerBuild.Enabled || OwnedWindows.Count != 0 ||
            System.Windows.Media.VisualTreeHelper.GetParent(ConsumerStatsBlock) is not System.Windows.Controls.Panel parent) return;
        var index = parent.Children.IndexOf(ConsumerStatsBlock);
        parent.Children.Remove(ConsumerStatsBlock);
        ConsumerStatsBlock.Visibility = Visibility.Visible;
        ConsumerStatsBlock.DataContext = DataContext;
        RefreshConsumerShows();
        string Text(string ru,string en) => Services.ConsumerAppearance.Tr(ru,en);
        var body = new System.Windows.Controls.StackPanel { Margin = new Thickness(0,0,4,0) };
        body.Children.Add(Services.ConsumerDialogs.Header(Text("Статистика", "Statistics"),
            Text("Показы экрана и операции Desktop Commander.", "Screen shares and Desktop Commander operations."), "\uE9D2"));
        var reset = new System.Windows.Controls.Button
        {
            Content = Text("Очистить счётчики показов","Clear share counters"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Padding = new Thickness(10,6,10,6), Margin = new Thickness(0,12,0,0)
        };
        reset.SetResourceReference(FrameworkElement.StyleProperty,"QuietButtonStyle");
        System.Windows.Automation.AutomationProperties.SetAutomationId(reset,"ConsumerResetStats");
        var result = new System.Windows.Controls.TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,6,0,0) };
        result.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,"SecondaryTextBrush");
        body.Children.Add(ConsumerStatsBlock);
        body.Children.Add(reset);
        body.Children.Add(result);
        var scroll = new System.Windows.Controls.ScrollViewer { Content = body,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto, MaxHeight = Math.Min(600, SystemParameters.WorkArea.Height * .72) };
        var dialog = Services.ConsumerDialogs.Create(this,Text("Статистика","Statistics"),scroll,560);
        reset.Click += (_, _) =>
        {
            if (!Services.ConsumerDialogs.Confirm(dialog,Text("Очистить счётчики?","Clear share counters?"),
                Text("Будут сброшены только счётчики показов OpsDock. Журнал и лимит Desktop Commander не изменятся.",
                     "Only OpsDock share counters are reset. Desktop Commander history and quota are unaffected."),
                Text("Очистить","Clear"),destructive:true)) return;
            bool cleared = ConsumerShowStats.Clear();
            if (cleared) RefreshConsumerShows();
            result.Text = cleared ? Text("Счётчики очищены.","Counters cleared.") :
                Text("Не удалось очистить счётчики.","Could not clear the counters.");
        };
        try
        {
            BeginConsumerModal();
            if (DataContext is ShellViewModel model)
                dialog.Loaded += async (_, _) => await model.Dashboard.LoadAsync();
            dialog.ShowDialog();
        }
        finally
        {
            body.Children.Remove(ConsumerStatsBlock);
            ConsumerStatsBlock.Visibility = Visibility.Collapsed;
            parent.Children.Insert(index, ConsumerStatsBlock);
            ConsumerStatsBlock.ClearValue(DataContextProperty);
            EndConsumerModal();
        }
    }

    private void ConsumerContext_Opened(object sender, RoutedEventArgs args)
    {
        if (sender is System.Windows.Controls.ContextMenu popup) Services.ConsumerMotion.Enter(popup);
    }

    private void ConsumerStatistics_Click(object sender, RoutedEventArgs args) => OpenConsumerStatistics();

    private void ConsumerQuit_Click(object sender, RoutedEventArgs args)
    {
        if (System.Windows.Application.Current is App app) app.CloseConsumerApplication();
    }

    private void AttachConsumerMenu()
    {
        SourceInitialized += (_, _) =>
        {
            if (System.Windows.PresentationSource.FromVisual(this) is not System.Windows.Interop.HwndSource source) return;
            source.AddHook(ConsumerContextMessage);
            Closed += (_, _) => source.RemoveHook(ConsumerContextMessage);
        };
        PreviewMouseRightButtonUp += (_, e) =>
        {
            if (ShowConsumerMenu(System.Windows.Controls.Primitives.PlacementMode.MousePoint)) e.Handled = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Apps &&
                !(e.Key == System.Windows.Input.Key.F10 && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Shift)) return;
            if (ShowConsumerMenu(System.Windows.Controls.Primitives.PlacementMode.Center)) e.Handled = true;
        };
    }

    private nint ConsumerContextMessage(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        // Native context-menu requests are routed only for this WPF window.
        if (message == 0x007B && ShowConsumerMenu(lparam == (nint)(-1)
            ? System.Windows.Controls.Primitives.PlacementMode.Center
            : System.Windows.Controls.Primitives.PlacementMode.MousePoint))
            handled = true;
        return 0;
    }

    private bool ShowConsumerMenu(System.Windows.Controls.Primitives.PlacementMode placement)
    {
        if (!ConsumerBuild.Enabled || !IsVisible || OwnedWindows.Count != 0 ||
            ConsumerHome.ContextMenu is not { } menu) return false;
        if (!menu.IsOpen)
        {
            menu.PlacementTarget = ConsumerHome;
            menu.Placement = placement;
            menu.IsOpen = true;
        }
        return true;
    }

    private void AttachConsumerGlassResponse()
    {
        if (!ConsumerBuild.Enabled) return;
        Services.ConsumerMotion.FollowGlassCursor(this, ConsumerHero, ConsumerReflection,
            () => _consumerLiveBackground && IsVisible && WindowState != WindowState.Minimized);
        foreach(var button in new[]{ConsumerSemanticButton,ConsumerLocalVoiceButton})
        {
        var scale = new System.Windows.Media.ScaleTransform(1,1);

        button.RenderTransformOrigin = new(.5,.5);
        button.RenderTransform = scale;
        var glow=new System.Windows.Media.Effects.DropShadowEffect { BlurRadius=18, ShadowDepth=0, Opacity=0,
            Color=System.Windows.Media.Colors.DeepSkyBlue, RenderingBias=System.Windows.Media.Effects.RenderingBias.Performance };
        button.Effect=glow;
        void Scale(double size, double light, bool release)
        {
            if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || !_consumerLiveBackground)
            {
                scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,null);
                scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,null);
                glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty,null);
                scale.ScaleX=scale.ScaleY=1; glow.Opacity=0;
                return;
            }
            if(button.TryFindResource("AccentBrush") is System.Windows.Media.SolidColorBrush accent)
                glow.Color=accent.Color;
            var animation = new System.Windows.Media.Animation.DoubleAnimation(size, TimeSpan.FromMilliseconds(release?220:95))
            {
                EasingFunction=new System.Windows.Media.Animation.CubicEase { EasingMode=System.Windows.Media.Animation.EasingMode.EaseOut }
            };
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, animation);
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, animation.Clone());
            glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty,
                new System.Windows.Media.Animation.DoubleAnimation(light,TimeSpan.FromMilliseconds(170)));
        }
        button.MouseEnter += (_, _) => Scale(1.055,.66,true);
        button.MouseLeave += (_, _) => Scale(button.IsKeyboardFocused?1.025:1,button.IsKeyboardFocused ? .35 : 0,true);
        button.PreviewMouseLeftButtonDown += (_, _) => Scale(.975,.4,false);
        button.PreviewMouseLeftButtonUp += (_, _) => Scale(button.IsMouseOver?1.055:1,button.IsMouseOver ? .66 : 0,true);
        button.GotKeyboardFocus += (_,_)=>Scale(button.IsMouseOver?1.055:1.025,.35,true);
        button.LostKeyboardFocus += (_,_)=>Scale(button.IsMouseOver?1.055:1,button.IsMouseOver ? .66 : 0,true);
        button.PreviewKeyDown += (_,e)=>{if(e.Key is System.Windows.Input.Key.Space or System.Windows.Input.Key.Enter) Scale(.975,.4,false);};
        button.PreviewKeyUp += (_,e)=>{if(e.Key is System.Windows.Input.Key.Space or System.Windows.Input.Key.Enter) Scale(button.IsMouseOver?1.055:1.025,.35,true);};
        Closed += (_,_)=>Scale(1,0,false);
        }
    }

    private void BeginConsumerModal()
    {
        ++_consumerModalDepth;++_consumerMotionResumeTicket;
        RefreshConsumerAtmosphere(_consumerLiveBackground);
    }
    private void EndConsumerModal(bool? qaLive=null)
    {
        if(_consumerModalDepth>0)--_consumerModalDepth;
        if(_consumerModalDepth!=0||_consumerMotionClosed)return;
        long ticket=++_consumerMotionResumeTicket;
        RefreshConsumerAtmosphere(qaLive??Services.ConsumerAppearance.Read().LiveBackground);
        // An unchanged visible owner keeps the very same animation clocks.
        // On late layout changes refresh idempotently; never reset phase just
        // because a dialog closed or appearance resources were recreated.
        _=Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>{
            if(_consumerMotionClosed||_consumerModalDepth!=0||ticket!=_consumerMotionResumeTicket)return;
            RefreshConsumerAtmosphere(qaLive??Services.ConsumerAppearance.Read().LiveBackground);
        }));
    }

    internal void RefreshConsumerAtmosphere(bool live)
    {
        if (!ConsumerBuild.Enabled) return;
        _consumerLiveBackground = live;
        bool on = live && !_consumerMotionClosed && ConsumerHome.Visibility == Visibility.Visible && IsVisible && WindowState != WindowState.Minimized;
        // ThemeManager creates new brush instances even when the effective
        // palette is unchanged. Value comparison preserves wave phase.
        string palette=string.Join("|",new[]{"ConsumerHomeRibbonSheenBrush","ConsumerHomeRibbonNearBrush","ConsumerHomeRibbonFarBrush"}
            .Select(key=>TryFindResource(key) is System.Windows.Media.LinearGradientBrush g
                ? $"{g.StartPoint}:{g.EndPoint}:{g.Opacity}:"+string.Join(";",g.GradientStops.Select(x=>$"{x.Offset}:{x.Color}"))
                : "-"))+":"+(TryFindResource("ConsumerLightWaves") is true);
        if(on && !string.Equals(_consumerWavePalette,palette,StringComparison.Ordinal))
        {
            Waves(false);
            ++_consumerWaveRebinds;
        }
        _consumerWavePalette=palette;
        Waves(on);
        RefreshHolidayMotion(on);

        void Waves(bool animate)
        {
            Services.ConsumerMotion.Ambient(ConsumerHaloNear, ConsumerNearShine, ConsumerNearFringe, animate, 14.3, .15, "ConsumerHomeRibbonSheenBrush", ConsumerNearGlow, "ConsumerHomeRibbonNearBrush");
            Services.ConsumerMotion.Ambient(ConsumerHaloFar, ConsumerFarShine, ConsumerFarFringe, animate, 24.1, .61, "ConsumerHomeRibbonSheenBrush", ConsumerFarGlow, "ConsumerHomeRibbonFarBrush");
        }
    }

    private System.Windows.Controls.Grid[] HolidayArtGroups() =>
        [ConsumerWinterArtwork,ConsumerHalloweenArtwork,ConsumerValentineArtwork,ConsumerEarthArtwork];

    private void RefreshHolidayMotion(bool enabled)
    {
        // Only the currently visible holiday runs clocks; all clocks are
        // removed when the shell is hidden/minimized, Off, or motion is disabled.
        bool allowed=enabled && !_consumerMotionClosed && IsLoaded && IsVisible && WindowState!=WindowState.Minimized &&
            SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        var active=allowed?HolidayArtGroups().FirstOrDefault(group=>group.IsVisible):null;
        if(ReferenceEquals(active,_animatedHoliday)) return;
        foreach(var cleanup in _holidayMotionCleanup) cleanup();
        _holidayMotionCleanup.Clear();
        _animatedHoliday=active;
        if(active is null) return;
        ++_holidayMotionStarts;

        System.Windows.Media.Animation.DoubleAnimation Motion(double from,double to,double seconds)
        {
            var animation=new System.Windows.Media.Animation.DoubleAnimation(from,to,TimeSpan.FromSeconds(seconds))
            {
                AutoReverse=true,
                RepeatBehavior=System.Windows.Media.Animation.RepeatBehavior.Forever,
                EasingFunction=new System.Windows.Media.Animation.SineEase
                {EasingMode=System.Windows.Media.Animation.EasingMode.EaseInOut}
            };
            // Slow, small render-only motion needs no busy dispatcher timer.
            System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(animation,30);
            return animation;
        }
        void Pulse(FrameworkElement part,double amount,double seconds)
        {
            double opacity=part.Opacity;
            part.BeginAnimation(OpacityProperty,Motion(opacity,Math.Max(.12,opacity-amount),seconds));
            _holidayMotionCleanup.Add(()=>part.BeginAnimation(OpacityProperty,null));
        }
        void Sway(FrameworkElement part,double angle,double seconds,double pivot)
        {
            var original=part.RenderTransform;
            var originalOrigin=part.RenderTransformOrigin;
            var rotation=new System.Windows.Media.RotateTransform();
            part.RenderTransformOrigin=new System.Windows.Point(.5,pivot);
            part.RenderTransform=rotation;
            rotation.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,Motion(0,angle,seconds));
            _holidayMotionCleanup.Add(()=>
            {
                rotation.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,null);
                part.RenderTransform=original;
                part.RenderTransformOrigin=originalOrigin;
            });
        }
        void Lift(FrameworkElement part,double height,double seconds)
        {
            var original=part.RenderTransform;
            var translate=new System.Windows.Media.TranslateTransform();
            part.RenderTransform=translate;
            translate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,Motion(0,-height,seconds));
            _holidayMotionCleanup.Add(()=>
            {
                translate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,null);
                part.RenderTransform=original;
            });
        }
        void Twinkle(FrameworkElement part,double seconds,double delay)
        {
            var animation=Motion(Math.Max(.18,part.Opacity*.28),part.Opacity,seconds);
            animation.BeginTime=TimeSpan.FromSeconds(delay);
            part.BeginAnimation(OpacityProperty,animation);
            _holidayMotionCleanup.Add(()=>part.BeginAnimation(OpacityProperty,null));
        }
        void FallingSnow(FrameworkElement part,int index)
        {
            var original=part.RenderTransform;
            var translate=new System.Windows.Media.TranslateTransform();
            part.RenderTransform=translate;
            double seconds=7.5+(index%7)*1.25;
            double alpha=part.Opacity;
            double length=60+(index%5)*17;
            var duration=TimeSpan.FromSeconds(seconds);
            var delay=TimeSpan.FromSeconds((index%11)*.19);
            var fall=new System.Windows.Media.Animation.DoubleAnimation(0,length,duration)
            {RepeatBehavior=System.Windows.Media.Animation.RepeatBehavior.Forever,BeginTime=delay};
            System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(fall,30);
            translate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,fall);
            var drift=Motion(-7+(index%3)*3,8+(index%4)*2,seconds/2);
            drift.BeginTime=delay;
            translate.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,drift);
            var fade=new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames
            {Duration=duration,RepeatBehavior=System.Windows.Media.Animation.RepeatBehavior.Forever,BeginTime=delay};
            foreach(var (time,value) in new[]{(0d,0d),(.13,alpha),(.67,alpha*.82),(1d,0d)})
                fade.KeyFrames.Add(new System.Windows.Media.Animation.LinearDoubleKeyFrame(value,System.Windows.Media.Animation.KeyTime.FromPercent(time)));
            System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(fade,30);
            part.BeginAnimation(OpacityProperty,fade);
            _holidayMotionCleanup.Add(()=>{
                part.BeginAnimation(OpacityProperty,null);
                translate.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,null);
                translate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,null);
                part.RenderTransform=original;
            });
        }
        var pieces=active.Children.OfType<System.Windows.Controls.Viewbox>().ToArray();
        if(ReferenceEquals(active,ConsumerWinterArtwork))
        {
            // Visible, independent ornament motion: flowing lights, swaying
            // evergreen and gently floating gifts; keep motion slow, not strobing.
            if(pieces.ElementAtOrDefault(0) is { } garland &&
                garland.Child is System.Windows.Controls.Canvas lights)
            {
                var bulbs=lights.Children.OfType<System.Windows.Shapes.Ellipse>().ToArray();
                for(int i=0;i<bulbs.Length;i++)
                    Twinkle(bulbs[i],2.1+((i/2)%4)*.28,((i/2)%9)*.15);
            }
            if(pieces.ElementAtOrDefault(1) is { } tree)
            {
                Sway(tree,2.3,3.4,.98);
                if(tree.Child is System.Windows.Controls.Canvas branches)
                {
                    var ornaments=branches.Children.OfType<System.Windows.Shapes.Ellipse>().Where(p=>!Equals(p.Tag,"Static")).ToArray();
                    for(int i=0;i<ornaments.Length;i++)
                        Twinkle(ornaments[i],1.9+(i%3)*.28,(i%5)*.24);
                    foreach(var part in branches.Children.OfType<FrameworkElement>())
                    {
                        if(Equals(part.Tag,"TreeStar")){Twinkle(part,1.8,0);Sway(part,6,2.7,.5);}
                        else if(Equals(part.Tag,"TreeRibbon"))Pulse(part,.34,2.6);
                        else if(Equals(part.Tag,"TreeSparkle"))Twinkle(part,1.9,.45);
                    }
                }
            }
            if(pieces.ElementAtOrDefault(2) is { } gifts)
            {
                Lift(gifts,5.5,2.8);
                if(gifts.Child is System.Windows.Controls.Canvas giftArt)
                {
                    foreach(var part in giftArt.Children.OfType<FrameworkElement>())
                    {
                        if(Equals(part.Tag,"GiftBow"))Sway(part,5,2.1,.9);
                        else if(Equals(part.Tag,"GiftShine"))Twinkle(part,1.8,.23);
                    }
                }
            }
            if(pieces.ElementAtOrDefault(3) is { } scatter && scatter.Child is System.Windows.Controls.Canvas stars)
            {
                var flakes=stars.Children.OfType<System.Windows.Shapes.Shape>().Where(p=>Equals(p.Tag,"FallingSnow")).ToArray();
                for(int i=0;i<flakes.Length;i++)FallingSnow(flakes[i],i);
                foreach(var sparkle in stars.Children.OfType<System.Windows.Shapes.Ellipse>().Where(p=>!Equals(p.Tag,"FallingSnow")))
                    Twinkle(sparkle,3.9,.3);
            }
        }
        else if(ReferenceEquals(active,ConsumerHalloweenArtwork))
        {
            if(pieces.ElementAtOrDefault(0) is { } moon) Pulse(moon,.15,4.2);
            if(pieces.ElementAtOrDefault(1) is { } pumpkin) Pulse(pumpkin,.10,5.3);
            if(pieces.ElementAtOrDefault(2) is { } lantern) {Sway(lantern,-1.15,4.9,0);Pulse(lantern,.18,2.8);}
        }
        else if(ReferenceEquals(active,ConsumerValentineArtwork))
        {
            if(pieces.ElementAtOrDefault(0) is { } heart) {Pulse(heart,.15,3.8);Sway(heart,.8,5.3,.5);}
            if(pieces.ElementAtOrDefault(1) is { } ribbon) Pulse(ribbon,.17,4.7);
        }
        else if(ReferenceEquals(active,ConsumerEarthArtwork))
        {
            if(pieces.ElementAtOrDefault(0) is { } globe) {Pulse(globe,.10,5.7);Sway(globe,.75,6.2,.5);}
            if(pieces.ElementAtOrDefault(1) is { } leaves) Sway(leaves,-1.2,5.1,1);
        }
    }

#if OPSDOCK_CONSUMER_VALIDATION
    internal void VerifyHolidayMotionForQa(string? expectedArtwork)
    {
        var groups=HolidayArtGroups();
        bool canMove=_consumerLiveBackground && IsLoaded && IsVisible && WindowState!=WindowState.Minimized &&
            SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        var expected=canMove&&expectedArtwork is not null ? groups.Single(g=>g.Name==expectedArtwork) : null;
        static bool HasClock(FrameworkElement part)
        {
            if(DependencyPropertyHelper.GetValueSource(part,OpacityProperty).IsAnimated ||
                part.RenderTransform is System.Windows.Media.Transform {HasAnimatedProperties:true})
                return true;
            if(part is System.Windows.Controls.Panel panel)
                return panel.Children.OfType<FrameworkElement>().Any(HasClock);
            if(part is System.Windows.Controls.Viewbox {Child:FrameworkElement child}) return HasClock(child);
            return false;
        }
        RefreshConsumerAtmosphere(_consumerLiveBackground);
        if(TryFindResource("ConsumerHomeRibbonSheenBrush") is System.Windows.Media.LinearGradientBrush expectedWave &&
            ConsumerNearShine.Stroke is System.Windows.Media.LinearGradientBrush currentWave &&
            !expectedWave.GradientStops.Select(x=>x.Color).SequenceEqual(currentWave.GradientStops.Select(x=>x.Color)))
            throw new InvalidOperationException("Ambient wave retained a previous holiday palette.");
        if(!ReferenceEquals(_animatedHoliday,expected) || groups.Any(g=>HasClock(g)!=(g==expected)))
            throw new InvalidOperationException("Holiday animation did not respect visibility/motion policy.");
        // Merely finding an animation clock is not enough: prove that each
        // actual illustration changes value while WPF pumps/render frames.
        if(ReferenceEquals(expected,ConsumerWinterArtwork))
        {
            var art=expected!.Children.OfType<System.Windows.Controls.Viewbox>().ToArray();
            if(art.Length<3 || art[0].Child is not System.Windows.Controls.Canvas garland ||
                art[1].RenderTransform is not System.Windows.Media.RotateTransform tree ||
                art[2].RenderTransform is not System.Windows.Media.TranslateTransform gifts)
                throw new InvalidOperationException("Winter art is missing independent movement.");
            var bulbs=garland.Children.OfType<System.Windows.Shapes.Ellipse>().ToArray();
            var flakes=(art.ElementAtOrDefault(3)?.Child as System.Windows.Controls.Canvas)?.Children
                .OfType<System.Windows.Shapes.Shape>().Where(p=>Equals(p.Tag,"FallingSnow")).ToArray()??[];
            if(bulbs.Length<40||flakes.Length<24)throw new InvalidOperationException("Winter scene lost lamps or layered snow.");
            long starts=_holidayMotionStarts,waveRebinds=_consumerWaveRebinds;
            var waveTransform=ConsumerHaloNear.RenderTransform;
            // Recreated equivalent resources are normal when pressing Done.
            var resources=System.Windows.Application.Current.Resources;
            foreach(var resourceKey in new[]{"ConsumerHomeRibbonSheenBrush","ConsumerHomeRibbonNearBrush","ConsumerHomeRibbonFarBrush"})
                if(resources[resourceKey] is System.Windows.Media.LinearGradientBrush brush)resources[resourceKey]=brush.Clone();
            RefreshConsumerAtmosphere(_consumerLiveBackground);
            if(starts!=_holidayMotionStarts||waveRebinds!=_consumerWaveRebinds||
                !ReferenceEquals(waveTransform,ConsumerHaloNear.RenderTransform))
                throw new InvalidOperationException("Equivalent palette incorrectly restarted visible animation phase.");
            double[] before=bulbs.Select(x=>x.Opacity).ToArray();
            double angle=tree.Angle, y=gifts.Y;
            var snowPositions=flakes.Select(x=>(x.RenderTransform as System.Windows.Media.TranslateTransform)?.Y??0).ToArray();
            int renderFrames=0;
            void CountFrame(object? _,EventArgs _2)=>++renderFrames;
            System.Windows.Media.CompositionTarget.Rendering+=CountFrame;
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(850)};
            timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};
            timer.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { System.Windows.Media.CompositionTarget.Rendering-=CountFrame; }
            if(renderFrames==0||!flakes.Select((x,i)=>Math.Abs(((x.RenderTransform as System.Windows.Media.TranslateTransform)?.Y??0)-snowPositions[i])>.5).Any(x=>x))
                throw new InvalidOperationException("Snow did not move while real WPF frames rendered.");
            if(!bulbs.Select((x,i)=>Math.Abs(x.Opacity-before[i])>.08).Any(x=>x) ||
                Math.Abs(tree.Angle-angle)<.08 || Math.Abs(gifts.Y-y)<.25)
                throw new InvalidOperationException("Winter art clocks did not visibly advance (garland/tree/gifts).");
            // Open the actual settings dialog in the disposable QA profile.
            // If its owner remains visible, winter motion must continue gently
            // throughout ShowDialog, not merely restart when it closes.
            double[] beforeModal=bulbs.Select(x=>x.Opacity).ToArray();
            double angleModal=tree.Angle,yModal=gifts.Y;
            bool modalObserved=false,modalMoved=false,visibleDuringModal=false;
            var during=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(850)};
            during.Tick+=(_,_)=>{
                during.Stop();
                var dialog=OwnedWindows.OfType<Window>().SingleOrDefault(w=>w.IsVisible);
                modalObserved=dialog is not null;
                bool visibleOwner=IsVisible&&ConsumerWinterArtwork.IsVisible&&WindowState!=WindowState.Minimized;
                visibleDuringModal=visibleOwner;
                modalMoved=visibleOwner
                    ?ReferenceEquals(_animatedHoliday,ConsumerWinterArtwork)&&_holidayMotionStarts==starts&&_consumerWaveRebinds==waveRebinds&&
                        bulbs.Select((x,i)=>Math.Abs(x.Opacity-beforeModal[i])>.08).Any(x=>x)&&
                        (Math.Abs(tree.Angle-angleModal)>.12||Math.Abs(gifts.Y-yModal)>.45)
                    :_animatedHoliday is null&&!groups.Any(HasClock);
                dialog?.Close();
            };
            during.Start();OpenConsumerSettings();during.Stop();
            if(!modalObserved||!modalMoved)
                throw new InvalidOperationException("Winter motion did not follow visible/hidden owner policy while settings was open.");
            var modalFrame=new DispatcherFrame();
            var modalTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(850)};
            modalTimer.Tick+=(_,_)=>{modalTimer.Stop();modalFrame.Continue=false;};
            modalTimer.Start();Dispatcher.PushFrame(modalFrame);
            if(!ReferenceEquals(_animatedHoliday,ConsumerWinterArtwork)||!HasClock(ConsumerWinterArtwork)||
                art[1].RenderTransform is not System.Windows.Media.RotateTransform resumed)
                throw new InvalidOperationException("Winter motion did not resume after modal close.");
            if(visibleDuringModal&&(!ReferenceEquals(resumed,tree)||!ReferenceEquals(art[2].RenderTransform,gifts)||
                !ReferenceEquals(waveTransform,ConsumerHaloNear.RenderTransform)||starts!=_holidayMotionStarts||waveRebinds!=_consumerWaveRebinds))
                throw new InvalidOperationException("Visible settings closure reset the existing winter/wave phase.");
        }
        RefreshHolidayMotion(false);
        if(_animatedHoliday is not null || _holidayMotionCleanup.Count!=0 || groups.Any(HasClock))
            throw new InvalidOperationException("Holiday animation clocks survived stopping motion.");
        RefreshHolidayMotion(_consumerLiveBackground);
    }
#endif

    private void ConsumerSystemMotionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
            _ = Dispatcher.InvokeAsync(() =>
            {
                RefreshConsumerAtmosphere(Services.ConsumerAppearance.Read().LiveBackground);
                if(!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
                {
                    foreach(var button in new[]{ConsumerSemanticButton,ConsumerLocalVoiceButton})
                    {
                    if(button.RenderTransform is System.Windows.Media.ScaleTransform scale)
                    {
                        scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,null);
                        scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,null);
                        scale.ScaleX=scale.ScaleY=1;
                    }
                    if(button.Effect is System.Windows.Media.Effects.DropShadowEffect glow)
                    {
                        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty,null);
                        glow.Opacity=0;
                    }
                }
                    }
            });
    }
    private void RefreshConsumerShows()
    {
        if (!ConsumerBuild.Enabled) return;
        var stats = ConsumerShowStats.Read();
        ConsumerShowsText.Text = stats.ShowsText;
        ConsumerDurationText.Text = stats.DurationText;
        ConsumerLastText.Text = stats.LastText;
    }

    internal const string DesktopCommanderAccountUrl = "https://mcp.desktopcommander.app/";

    private void ConsumerUsagePage_Click(object sender, RoutedEventArgs args)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(DesktopCommanderAccountUrl) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private void HideToTray_Click(object sender, RoutedEventArgs e)
    {
        if (ConsumerBuild.Enabled) Services.ConsumerMotion.ExitWindow(this, Hide);
        else Hide();
    }
}
