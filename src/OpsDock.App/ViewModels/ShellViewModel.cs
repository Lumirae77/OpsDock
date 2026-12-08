using OpsDock.App.Services;

namespace OpsDock.App.ViewModels;

public sealed class ShellViewModel : ObservableObject
{
    private string _currentSection = "Обзор";

    public ShellViewModel(
        DashboardViewModel dashboard,
        ActivityViewModel activity,
        SettingsViewModel settings,
        DiagnosticsViewModel diagnostics,
        NavigationService navigation)
    {
        Dashboard = dashboard;
        Activity = activity;
        Settings = settings;
        Diagnostics = diagnostics;
        Navigation = navigation;
        Navigation.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(NavigationService.CurrentSection))
                CurrentSection = Navigation.CurrentSection;
        };
    }

    public DashboardViewModel Dashboard { get; }
    public ActivityViewModel Activity { get; }
    public SettingsViewModel Settings { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public NavigationService Navigation { get; }
    public string CurrentSection { get => _currentSection; private set => SetProperty(ref _currentSection, value); }
}
