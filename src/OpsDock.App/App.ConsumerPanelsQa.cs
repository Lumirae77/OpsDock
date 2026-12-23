#if OPSDOCK_CONSUMER_VALIDATION
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpsDock.Infrastructure;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;

namespace OpsDock.App;

public partial class App
{
    private async Task VerifyConsumerPanelsAsync(ShellWindow home)
    {
        await Until(() => (home.FindName("ConsumerHome") as FrameworkElement)?.IsVisible == true);
        // Existing neutral glass/rose/teal appearance assertions are for the
        // normal palette; seasonal artwork has separate startup QA coverage.
        (Services.ConsumerAppearance.Read() with {SeasonalThemes=false}).ApplySeason(this,DateTime.Today);
        if (Services.ConsumerAppearance.Read().Theme == "light" && !SystemParameters.HighContrast)
        {
            var glass = (LinearGradientBrush)home.FindResource("ConsumerGlassBrush");
            var backdrop = (LinearGradientBrush)home.FindResource("ConsumerHomeBackdropBrush");
            var wave = (LinearGradientBrush)home.FindResource("ConsumerHomeRibbonSheenBrush");
            if (glass.GradientStops.Any(stop => stop.Color.A >= 220) ||
                backdrop.GradientStops[0].Color != System.Windows.Media.Color.FromRgb(255,253,249) ||
                glass.GradientStops[0].Color.R != 255 ||
                wave.GradientStops.Max(stop => stop.Color.A) < 245 ||
                wave.GradientStops.Count(stop => stop.Color.A >= 125) < 4)
                throw new InvalidOperationException("The light palette lost its translucent panels or wave contrast.");
            if (Services.ConsumerAppearance.Read().Accent == "#D78398" &&
                !wave.GradientStops.Any(stop => stop.Color.A >= 245 && stop.Color.R >= 225 &&
                    stop.Color.R - stop.Color.G >= 60))
                throw new InvalidOperationException("The selected rose color is muted in the light wave.");
            if (home.FindName("ConsumerNearGlow") is not Canvas halo)
                throw new InvalidOperationException("Missing the live light-theme halo.");
            await Until(() => halo.Children.OfType<System.Windows.Shapes.Ellipse>()
                .Any(e => e.Fill is RadialGradientBrush b && b.GradientStops.Count >= 5 &&
                    b.GradientStops.Max(stop => stop.Color.A) >= 130));
        }
        if (Services.ConsumerAppearance.Read().Accent == "#2DD4BF" &&
            (home.FindResource("AccentBrush") is not SolidColorBrush { Color.R: 45, Color.G: 212, Color.B: 191 } ||
             home.FindResource("ButtonAccentBrush") is not SolidColorBrush { Color.R: 100, Color.G: 197, Color.B: 184 }))
            throw new InvalidOperationException("The teal adjustment must affect waves and buttons, not the selected preset.");
        var github = (Button)home.FindName("ConsumerGitHub");
        github.ApplyTemplate();
        if (home.FindName("ConsumerGitHubIcon") is not Image { Source: System.Windows.Media.Imaging.BitmapSource hero } ||
            github.Template.FindName("FocusMark",github) is not Border || github.Template.FindName("FocusRing",github) is not null)
            throw new InvalidOperationException("The homepage must retain a focus mark without a button outline.");
        var noRim = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(
            "pack://application:,,,/OpsDock.App;component/Assets/OpsDock.Hero.png", UriKind.Absolute));
        static byte[] LogoPixels(System.Windows.Media.Imaging.BitmapSource logo)
        {
            var raw = new System.Windows.Media.Imaging.FormatConvertedBitmap(logo, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[raw.PixelWidth * raw.PixelHeight * 4];
            raw.CopyPixels(pixels, raw.PixelWidth * 4, 0);
            return pixels;
        }
        if (!LogoPixels(hero).AsSpan().SequenceEqual(LogoPixels(noRim)))
            throw new InvalidOperationException("The homepage did not use the outline-free artwork.");
        if (_trayMenu is not { } tray || _trayIcon is null || home.Icon is null)
            throw new InvalidOperationException("The original taskbar/tray icon is missing.");
        var embedded = home.Icon;
        if (embedded is not System.Windows.Media.Imaging.BitmapFrame { Decoder.Frames.Count: >= 16 })
            throw new InvalidOperationException("The window did not use the size-specific taskbar asset.");
        if (!ReferenceEquals(_trayIcon.Icon, _originalTrayIcon))
            throw new InvalidOperationException("The tray did not retain the original independent icon.");
        var icon = _trayIcon.Icon;
        ConsumerShareState(Services.ConsumerIconState.Sharing);
        if (!ReferenceEquals(home.Icon, embedded) || !ReferenceEquals(_trayIcon.Icon, icon))
            throw new InvalidOperationException("A state change re-tinted the original icon.");
        ConsumerShareState(Services.ConsumerIconState.Waiting);

        if (!SystemParameters.HighContrast)
        {
            var screen = home.PointToScreen(new System.Windows.Point(32,44));
            try
            {
                tray.Show(new System.Drawing.Point((int)screen.X, (int)screen.Y));
                if (!tray.Visible || tray.Region is not { } region ||
                    region.IsVisible(0,0) || !region.IsVisible(tray.Width / 2, tray.Height / 2))
                    throw new InvalidOperationException("The tray menu does not have a rounded surface.");
                if (!tray.Items.ContainsKey("TrayHeading") || !tray.Items.ContainsKey("TrayQuit") ||
                    tray.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().Count() != 5)
                    throw new InvalidOperationException("Tray actions or visual hierarchy missing.");
                if (SystemParameters.ClientAreaAnimation)
                {
                    if (tray.Opacity >= .98) throw new InvalidOperationException("The tray did not start its entrance animation.");
                    var first = tray.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().First();
                    first.Select();
                    await Until(() => tray.Opacity >= .99 && tray.Renderer is Services.ConsumerTrayRenderer renderer &&
                        renderer.Highlight(first) >= .9);
                }
            }
            finally { tray.Close(); }
        }
        if (System.Windows.Shell.WindowChrome.GetWindowChrome(home)?.UseAeroCaptionButtons != false ||
            !Elements(home).Any(e => AutomationProperties.GetAutomationId(e) == "ConsumerCaptionMaximize"))
            throw new InvalidOperationException("The main custom caption is missing.");
        if (!github.IsKeyboardFocusableForQa() || ShellWindow.OpsDockProjectUrl != "https://github.com/Lumirae77/OpsDock")
            throw new InvalidOperationException("GitHub link is missing or not keyboard accessible.");

        await Inspect(home.ShowScreenView, window =>
        {
            if (window is not ScreenViewWindow screen ||
                screen.FindName("Pick") is not Button { IsEnabled: true } ||
                screen.FindName("Preview") is not Image { Source: null } ||
                screen.FindName("StopButton") is not Button { IsEnabled: false })
                throw new InvalidOperationException("The viewer opened a picker or started sharing automatically.");
            RequireSingleFrame(window);
            if (!Elements(window).Any(e => AutomationProperties.GetAutomationId(e) == "ConsumerScreenHeading"))
                throw new InvalidOperationException("The viewer does not use the shared dialog heading.");
            if (screen.FindName("ScreenBridgeConsolePanel") is not Border { Visibility: Visibility.Collapsed } console ||
                screen.FindName("ScreenBridgeVerifyPanel") is not Border { Visibility: Visibility.Collapsed } ||
                screen.FindName("ScreenBridgeConsoleToggle") is not Button { IsEnabled: true } toggle ||
                screen.FindName("AllowWindowControl") is not Button { IsEnabled: false })
                throw new InvalidOperationException("Console or verification default visibility/control state is wrong.");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (console.Visibility != Visibility.Visible)
                throw new InvalidOperationException("The screen bridge console could not be shown.");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (console.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("The screen bridge console could not be hidden.");
            screen.RenderScreenBridgeStatus(new(ScreenBridgeConsolePhase.AwaitingBrowser, [], 1, "TEST-CODE"), sharing: true);
            if (screen.FindName("ScreenBridgeVerifyPanel") is not Border
                    { Visibility: Visibility.Visible, Background: SolidColorBrush { Color.A: 255 } } verification ||
                screen.FindName("Preview") is not Image { Visibility: Visibility.Hidden })
                throw new InvalidOperationException("Browser verification must use an opaque, readable card.");
            screen.RenderScreenBridgeStatus(new(ScreenBridgeConsolePhase.Ready, [], 2), sharing: true);
            if (verification.Visibility != Visibility.Collapsed ||
                screen.FindName("ScreenBridgeVerifyCode") is not TextBlock { Text: "", Visibility: Visibility.Collapsed } ||
                screen.FindName("Preview") is not Image { Visibility: Visibility.Visible })
                throw new InvalidOperationException("Readiness did not dismiss verification and clear the code.");
        });
        await Inspect(home.OpenConsumerSettings, window =>
        {
            if (!Elements(window).OfType<Button>().Any(e => AutomationProperties.GetAutomationId(e) == "ConsumerSettingsDone" && e.FontSize == 13) ||
                !Elements(window).OfType<System.Windows.Controls.CheckBox>().Any(e => AutomationProperties.GetAutomationId(e) == "ConsumerSeasonalThemes") ||
                !Elements(window).OfType<System.Windows.Controls.CheckBox>().Any(e => AutomationProperties.GetAutomationId(e) == "ConsumerWindowsStartup") ||
                Elements(window).OfType<ComboBox>().Count() != 4 ||
                !Elements(window).OfType<ComboBox>().Any(box => box.Items.Count == 7))
                throw new InvalidOperationException("A settings control is missing.");
            if (window.Content is FrameworkElement view)
            {
                view.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight),
                    96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(AppPaths.DataDirectory, "flat-settings-qa.png"));
                encoder.Save(output);
            }
            RequireSingleFrame(window);
        });
        await Inspect(home.OpenConsumerStatistics, window =>
        {
            if (!Elements(window).Any(e => AutomationProperties.GetAutomationId(e) == "ConsumerResetStats") ||
                Elements(window).OfType<Expander>().Any() ||
                Elements(window).OfType<ComboBox>().Any() ||
                !Elements(window).Any(e => AutomationProperties.GetAutomationId(e) == "ConsumerOpenCommanderAccount") ||
                !Elements(window).Any(e => e is TextBlock { Name: "ConsumerFreePlanDetails" }) ||
                !Elements(window).Any(e => e is TextBlock { Name: "ConsumerProPlanDetails" }) ||
                ShellWindow.DesktopCommanderAccountUrl != "https://mcp.desktopcommander.app/")
                throw new InvalidOperationException("Statistics are missing or hidden in an expander.");
            foreach (var id in new[] { "ConsumerStatsOperations", "ConsumerStatsTop", "ConsumerStatsShares" })
                if (!Elements(window).Any(e => AutomationProperties.GetAutomationId(e) == id))
                    throw new InvalidOperationException("Missing visible statistics section: " + id);
            RequireSingleFrame(window);
        });
        if (SystemParameters.ClientAreaAnimation && SystemParameters.WheelScrollLines != 0 && !SystemParameters.HighContrast)
        {
            var viewer = new ScrollViewer
            {
                Content = new Border { Height = 750 }, Height = 160,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var window = Services.ConsumerDialogs.Create(home, "Smooth scroll fixture", viewer);
            var modal = home.Dispatcher.InvokeAsync(() => window.ShowDialog());
            try
            {
                await Until(() => window.IsVisible && viewer.ScrollableHeight > 500);
                await Task.Delay(235);
                var tick = new System.Windows.Input.MouseWheelEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, -120)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = viewer };
                var desired = Services.ConsumerSmoothScroll.WheelTarget(0, viewer.ScrollableHeight,
                    viewer.ViewportHeight, SystemParameters.WheelScrollLines, -120);
                viewer.RaiseEvent(tick);
                if (!tick.Handled || viewer.VerticalOffset >= desired - .5)
                    throw new InvalidOperationException("Wheel input jumped instead of being animated.");
                if (viewer.Content is not FrameworkElement scrolling || scrolling.RenderTransform is not TranslateTransform)
                    throw new InvalidOperationException("Wheel scrolling did not animate the visual layer.");
                await Until(() => Math.Abs(viewer.VerticalOffset - desired) < .7 && scrolling.RenderTransform.Value.IsIdentity);
            }
            finally
            {
                if (window.IsVisible) window.Close();
                await modal;
            }
        }
        foreach (bool takeAction in new[] { false, true })
        {
            var result = home.Dispatcher.InvokeAsync(() =>
                Services.ConsumerDialogs.Confirm(home, "Dialog transition fixture", "This window only tests the animation.", "Confirm"));
            Window? prompt = null;
            try
            {
                await Until(() => (prompt = home.OwnedWindows.Cast<Window>().SingleOrDefault(w => w.IsVisible)) is not null);
                await Task.Delay(235);
                if (takeAction)
                {
                    var accept = Elements(prompt!).OfType<Button>().Single(
                        b => AutomationProperties.GetAutomationId(b) == "ConsumerDialogAccept");
                    accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, accept));
                }
                else prompt!.Close();

                if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast &&
                    (!prompt!.IsVisible || !Services.ConsumerMotion.IsExiting(prompt)))
                    throw new InvalidOperationException("The window closed without a fade.");
                if (await result != takeAction) throw new InvalidOperationException("The dialog result changed during close.");
            }
            finally
            {
                if (prompt?.IsVisible == true) prompt.Close();
                await result;
            }
        }
        File.WriteAllText(Path.Combine(AppPaths.DataDirectory, "panels-qa.txt"),
            "PASS independent high-resolution taskbar and original tray icons; polished animated tray; GitHub button; Screen Viewer opens idle; Settings; Statistics without Expander; single dialog frames; smooth wheel motion; fade-out; dialog results preserved.");

        async Task Inspect(Action open, Action<Window> verify)
        {
            var task = home.Dispatcher.InvokeAsync(open);
            Window? panel = null;
            try
            {
                await Until(() => (panel = home.OwnedWindows.Cast<Window>().SingleOrDefault(w => w.IsVisible)) is not null);
                await Task.Delay(430);
                if (System.Windows.Shell.WindowChrome.GetWindowChrome(panel!)?.UseAeroCaptionButtons != false ||
                    !Elements(panel!).Any(e => AutomationProperties.GetAutomationId(e) == "ConsumerCaptionClose"))
                    throw new InvalidOperationException("A custom panel caption is missing.");
                var caption = Elements(panel!).OfType<System.Windows.Controls.TextBlock>()
                    .SingleOrDefault(x => x.FontSize == 13 && x.Text == panel!.Title);
                if (caption is null || caption.FontWeight.ToOpenTypeWeight() != 600)
                    throw new InvalidOperationException("The thin caption does not use the requested 13 DIP semibold.");
                if (!new Typeface(caption.FontFamily, caption.FontStyle, caption.FontWeight, caption.FontStretch)
                    .TryGetGlyphTypeface(out var font) || font.Weight.ToOpenTypeWeight() != 600)
                    throw new InvalidOperationException("The semibold glyph face was not resolved.");
                if (panel!.Content is not FrameworkElement { Opacity: >= .99 })
                    throw new InvalidOperationException("The window entrance did not settle to full opacity.");
                verify(panel!);
            }
            finally
            {
                if (panel?.IsVisible == true) panel.Close();
                await task;
            }
        }

        static void RequireSingleFrame(Window window)
        {
            var surface = Elements(window).OfType<Border>().SingleOrDefault(e =>
                AutomationProperties.GetAutomationId(e) == "ConsumerDialogSurface");
            if (surface is null || surface.Background is null || surface.BorderThickness != new Thickness(1))
                throw new InvalidOperationException("The shared dialog glass frame is missing.");
        }

        static async Task Until(Func<bool> done)
        {
            for (int i = 0; i < 65; i++)
            {
                if (done()) return;
                await Task.Delay(100);
            }
            throw new TimeoutException("The requested panel did not open.");
        }

        static IEnumerable<DependencyObject> Elements(DependencyObject root)
        {
            yield return root;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var child in Elements(VisualTreeHelper.GetChild(root, i))) yield return child;
        }
    }
}

internal static class ConsumerPanelsQaHelpers
{
    internal static bool IsKeyboardFocusableForQa(this Button button) =>
        button.IsVisible && button.IsEnabled && button.Focusable && button.IsTabStop;
}
#endif