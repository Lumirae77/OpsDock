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

    public ShellWindow(ShellViewModel viewModel, LocalLogService logService)
    {
        InitializeComponent();
        DataContext = viewModel;
        _logService = logService;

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

    private void HideToTray_Click(object sender, RoutedEventArgs e) => Hide();
}
