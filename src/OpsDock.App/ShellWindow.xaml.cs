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
            ConsumerIntro.Visibility = Visibility.Visible;
            Title = "OpsDock";
            MinWidth = 540;
            MinHeight = 465;
            RefreshConsumerShows();
            AttachConsumerGlassResponse();
            AttachConsumerGitHub();
            AttachConsumerMenu();
            IsVisibleChanged += (_, _) => RefreshConsumerAtmosphere(Services.ConsumerAppearance.Read().LiveBackground);
            StateChanged += (_, _) => RefreshConsumerAtmosphere(Services.ConsumerAppearance.Read().LiveBackground);
            SystemParameters.StaticPropertyChanged += ConsumerSystemMotionChanged;
            Closed += (_, _) =>
            {
                SystemParameters.StaticPropertyChanged -= ConsumerSystemMotionChanged;
                RefreshConsumerAtmosphere(false);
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
                await InitializeConsumerIntroAsync();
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
            RefreshConsumerAtmosphere(false);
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
            RefreshConsumerAtmosphere(Services.ConsumerAppearance.Read().LiveBackground);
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
            menu.PlacementTarget = _consumerHomeReady ? ConsumerHome : ConsumerIntro;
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
        var scale = new System.Windows.Media.ScaleTransform(1,1);
        ConsumerShowButton.RenderTransformOrigin = new(.5,.5);
        ConsumerShowButton.RenderTransform = scale;
        void Scale(double size, bool release)
        {
            if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
            var animation = new System.Windows.Media.Animation.DoubleAnimation(size,
                TimeSpan.FromMilliseconds(release ? 238 : 112))
            {
                EasingFunction = release
                    ? Services.ConsumerMotion.Spring()
                    : new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
            };
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, animation);
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, animation.Clone());
        }
        ConsumerShowButton.MouseEnter += (_, _) => Scale(1.018,true);
        ConsumerShowButton.MouseLeave += (_, _) => Scale(1,true);
        ConsumerShowButton.PreviewMouseLeftButtonDown += (_, _) => Scale(.975,false);
        ConsumerShowButton.PreviewMouseLeftButtonUp += (_, _) => Scale(1.018,true);
    }

    internal void RefreshConsumerAtmosphere(bool live)
    {
        if (!ConsumerBuild.Enabled) return;
        _consumerLiveBackground = live;
        bool on = live && ConsumerHome.Visibility == Visibility.Visible && IsVisible && WindowState != WindowState.Minimized;
        Services.ConsumerMotion.Ambient(ConsumerHaloNear, ConsumerNearShine, ConsumerNearFringe, on, 14.3, .15, "ConsumerHomeRibbonSheenBrush", ConsumerNearGlow, "ConsumerHomeRibbonNearBrush");
        Services.ConsumerMotion.Ambient(ConsumerHaloFar, ConsumerFarShine, ConsumerFarFringe, on, 24.1, .61, "ConsumerHomeRibbonSheenBrush", ConsumerFarGlow, "ConsumerHomeRibbonFarBrush");
    }

    private void ConsumerSystemMotionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
            _ = Dispatcher.InvokeAsync(() => RefreshConsumerAtmosphere(Services.ConsumerAppearance.Read().LiveBackground));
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
