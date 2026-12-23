using OpsDock.App.Services;
#if OPSDOCK_CONSUMER_VALIDATION
using System.IO;
using System.Windows;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using OpsDock.Core.Agent;
using OpsDock.Infrastructure;

namespace OpsDock.App;

public partial class App
{
    private StartupQaAgent? _startupQaAgent;
    private Task VerifyTrayQuitForQaAsync(Window shell,Window? expectedOwner)
    {
        if(_trayMenu?.Items["TrayQuit"] is not System.Windows.Forms.ToolStripMenuItem quit)
            throw new InvalidOperationException("Tray Quit action missing.");
        string trace=Path.Combine(AppPaths.DataDirectory,"tray-qa-trace.txt");
        void Trace(string message)=>File.AppendAllText(trace,message+"\n");
        Trace("begin "+(expectedOwner?.GetType().Name??"standalone"));
        bool shellWasVisible=shell.IsVisible,observed=false,valid=false;
        ConsumerDialogs.ConfirmOpenedForQa=dialog=>{
            try
            {
                observed=true;
                valid=dialog.IsVisible&&dialog.Topmost&&ReferenceEquals(dialog.Owner,expectedOwner)&&shell.IsVisible==shellWasVisible;
                Trace("visible callback valid="+valid);
            }
            finally{dialog.DialogResult=false;}
        };
        try{quit.PerformClick();}
        finally{ConsumerDialogs.ConfirmOpenedForQa=null;}
        Trace("returned observed="+observed);
        if(!observed||!valid||_allowShutdown||shell.IsVisible!=shellWasVisible||(expectedOwner is not null&&!expectedOwner.IsVisible))
            throw new InvalidOperationException("Tray Quit dialog/cancellation did not preserve the expected surface.");
        return Task.CompletedTask;
    }

    private async Task VerifyConsumerIntroAsync(ShellWindow window)
    {
        var home = (FrameworkElement)window.FindName("ConsumerHome");
        var semantic = (Button)window.FindName("ConsumerSemanticButton");
        if (!home.IsVisible || !semantic.IsVisible || !semantic.IsEnabled ||
            window.FindName("ConsumerStartCommander") is not null || _startupQaAgent is not { Starts: 0, StatusReads: 0 })
            throw new InvalidOperationException("The standalone home is not ready.");
        await window.VerifyStartupIdleForQaAsync();
        ConsumerWelcome.VerifyForQa(window);
        window.VerifyConsumerTipsForQa();
        if(window.FindName("ConsumerLocalVoiceButton") is not Button {IsVisible:true} || window.FindName("ConsumerShowButton") is not null)
            throw new InvalidOperationException("Consumer home does not offer exactly the two new scenarios.");
        semantic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, semantic));
        await Task.Delay(150);
        var panel = window.OwnedWindows.OfType<SemanticControlWindow>().Single();
        panel.VerifyScopeUiForQa();
        await VerifyTrayQuitForQaAsync(window,panel);
        string fixtureResult="NOT RUN: set OPSDOCK_QA_FIXTURE_EXE to the synthetic fixture executable.";
        try
        {
            if(Environment.GetEnvironmentVariable("OPSDOCK_QA_FIXTURE_EXE") is {Length:>0} fixture)
                fixtureResult=await panel.VerifyFixtureForQaAsync(fixture,Path.Combine(AppPaths.DataDirectory,"semantic-fixture-count.txt"));
        }
        finally { panel.Close(); }
        window.Hide();
        try{await VerifyTrayQuitForQaAsync(window,null);}finally{window.Show();}
        if(semantic.RenderTransform is not System.Windows.Media.ScaleTransform)
            throw new InvalidOperationException("The primary action has no layout-independent transform.");
        if (_startupQaAgent is not { Starts: 0, StatusReads: 0 }) throw new InvalidOperationException("Legacy startup was called.");
        var previous = System.Text.Json.JsonSerializer.Deserialize<Services.ConsumerAppearance>(
            """{"Language":"ru","Theme":"dark","Accent":"system","LiveBackground":true,"OptimizedCapture":true}""");
        if (previous is not { SeasonalThemes: true })
            throw new InvalidOperationException("Legacy preferences default to Auto.");
        var custom=previous with { Theme="dark",Accent="#A78BFA" };
        var holidays=new[]{(new DateTime(2026,12,22),"#63E6CB","ConsumerWinterArtwork"),(new DateTime(2026,10,31),"#FF9C43","ConsumerHalloweenArtwork"),
            (new DateTime(2026,2,14),"#F58DAD","ConsumerValentineArtwork"),(new DateTime(2026,4,22),"#73D89F","ConsumerEarthArtwork")};
        var artNames=holidays.Select(h=>h.Item3).ToArray();
        foreach(var theme in new[]{"light","dark"})
        {
            var state=custom with {Theme=theme};
            (state with {SeasonalThemes=false}).ApplySeason(this,new DateTime(2026,12,22));
            var normalScene=(System.Windows.Media.LinearGradientBrush)Resources["ConsumerHomeBackdropBrush"];
            var normalColors=normalScene.GradientStops.Select(x=>x.Color).ToArray();
            foreach(var (date,accent,art) in holidays)
            {
                state.ApplySeason(this,date);
                var actual=((System.Windows.Media.SolidColorBrush)Resources["AccentBrush"]).Color;
                var expected=(System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(SystemParameters.HighContrast?state.Accent:accent);
                if(actual!=expected || state.Accent!="#A78BFA")
                    throw new InvalidOperationException("Holiday failed to override the active accent or modified the saved preference.");
                foreach(var name in artNames)
                {
                    if(window.FindName(name) is not FrameworkElement element ||
                        element.Visibility != (!SystemParameters.HighContrast && name==art ? Visibility.Visible:Visibility.Collapsed))
                        throw new InvalidOperationException("Holiday artwork visibility incorrect: "+name);
                }
                window.VerifyHolidayMotionForQa(art);
                if(!SystemParameters.HighContrast)
                {
                    var festive=(System.Windows.Media.LinearGradientBrush)Resources["ConsumerHomeBackdropBrush"];
                    if(festive.GradientStops.Select(x=>x.Color).SequenceEqual(normalColors) ||
                        !ReferenceEquals(Resources["ConsumerPrimarySurfaceBrush"],Resources["ButtonAccentBrush"]))
                        throw new InvalidOperationException("Holiday did not apply independent scene and primary action colors.");
                    var buttonFill=((System.Windows.Media.SolidColorBrush)Resources["ConsumerPrimarySurfaceBrush"]).Color;
                    var buttonInk=((System.Windows.Media.SolidColorBrush)Resources["ConsumerPrimaryInkBrush"]).Color;
                    if(Contrast(buttonFill,buttonInk)<4.5)
                        throw new InvalidOperationException("Holiday primary action text contrast is below 4.5.");
                    // Actual rendered fixtures, not a synthetic screenshot. The
                    // caller uses a disposable QA profile, not the user profile.
                    window.UpdateLayout();
                    if(window.FindName("ConsumerHome") is FrameworkElement holidayHome &&
                        holidayHome.ActualWidth>0 && holidayHome.ActualHeight>0)
                    {
                        var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(holidayHome);
                        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(
                            (int)Math.Ceiling(holidayHome.ActualWidth*dpi.DpiScaleX),
                            (int)Math.Ceiling(holidayHome.ActualHeight*dpi.DpiScaleY),
                            96*dpi.DpiScaleX,96*dpi.DpiScaleY,System.Windows.Media.PixelFormats.Pbgra32);
                        bitmap.Render(holidayHome);
                        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                        using var image=File.Create(Path.Combine(AppPaths.DataDirectory,"holiday-"+art+"-"+theme+".png"));
                        encoder.Save(image);
                    }
                }
            }
            // Off and normal/calendar rollover both restore the original accent and scene.
            foreach(var (setting,date) in new[]{(state with {SeasonalThemes=false},new DateTime(2026,12,22)),(state,new DateTime(2026,3,8))})
            {
                setting.ApplySeason(this,date);
                var restored=((System.Windows.Media.SolidColorBrush)Resources["AccentBrush"]).Color;
                if(restored != System.Windows.Media.Color.FromRgb(167,139,250) ||
                    Resources["ConsumerSeasonalVisibility"] is not Visibility.Collapsed ||
                    !((System.Windows.Media.LinearGradientBrush)Resources["ConsumerHomeBackdropBrush"]).GradientStops.Select(x=>x.Color).SequenceEqual(normalColors) ||
                    artNames.Any(n=>window.FindName(n) is not FrameworkElement {Visibility:Visibility.Collapsed}) ||
                    !ReferenceEquals(Resources["ConsumerPrimarySurfaceBrush"],Resources["PanelRaisedBackgroundBrush"]))
                    throw new InvalidOperationException("Off/normal date did not restore the normal palette and hide all artwork.");
                window.VerifyHolidayMotionForQa(null);
            }
        }
        static double Contrast(System.Windows.Media.Color a,System.Windows.Media.Color b)
        {
            static double Value(byte channel)
            {
                double x=channel/255d;
                return x<=.04045?x/12.92:Math.Pow((x+.055)/1.055,2.4);
            }
            static double Luminance(System.Windows.Media.Color c)=>.2126*Value(c.R)+.7152*Value(c.G)+.0722*Value(c.B);
            double aa=Luminance(a),bb=Luminance(b);
            return (Math.Max(aa,bb)+.05)/(Math.Min(aa,bb)+.05);
        }
        File.WriteAllText(Path.Combine(AppPaths.DataDirectory, "intro-qa.txt"), "PASS tray Quit modal over visible panel and standalone with hidden shell; cancel preserved state; standalone home -> themed 4-scope semantic panel; no implicit grant; 4 holiday artworks/palettes, motion stop/Off policy, light/dark, accent restore and March8 removed; primary transform; no legacy startup\n"+fixtureResult);
    }

    private sealed class StartupQaAgent : IAgentController
    {
        private AgentStatus status = AgentStatus.Stopped;
        public int StatusReads { get; private set; }
        public int Starts { get; private set; }
        public Task<AgentStatus> GetStatusAsync(CancellationToken cancellationToken = default) { StatusReads++; return Task.FromResult(status); }
        public async Task<AgentCommandResult> StartAsync(CancellationToken cancellationToken = default)
        {
            Starts++;
            status = AgentStatus.Running; // A process exists before authorization.
            File.AppendAllText(AppPaths.AgentLogPath, """
                ==== [test clock] Remote agent launcher started ====
                1. Verify this device in your browser:
                   https://example.invalid/
                2. Make sure the code matches:
                   TEST-0001
                Device verified

                """);
            await Task.Delay(3600, cancellationToken);
            File.AppendAllText(AppPaths.AgentLogPath, "✅: Device ready:\n");
            return AgentCommandResult.Success(status);
        }
        public Task<AgentCommandResult> StopAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AgentCommandResult> RestartAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
#endif