using System.Collections.ObjectModel;
using OpsDock.App.ViewModels;

namespace OpsDock.App.Services;

public sealed class NavigationService : ObservableObject
{
    private string _currentSection = "Обзор";
    public ObservableCollection<string> Sections { get; } =
    ["Обзор", "Активность", "Аналитика", "Инструменты", "Диагностика", "Настройки"];

    public string CurrentSection { get => _currentSection; private set => SetProperty(ref _currentSection, value); }

    public void NavigateTo(string section)
    {
        if (!Sections.Contains(section, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(section), "Unknown application section.");
        CurrentSection = section;
    }
}
