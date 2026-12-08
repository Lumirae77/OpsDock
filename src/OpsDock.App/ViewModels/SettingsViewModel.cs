using System.Collections.ObjectModel;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using OpsDock.App.Services;
using OpsDock.Core.Settings;
using OpsDock.Infrastructure.Windows;
using AppThemeMode = OpsDock.Core.Settings.ThemeMode;

namespace OpsDock.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    private readonly ISettingsRepository _repository;
    private readonly AutostartService _autostart;
    private readonly ThemeManager _themeManager;
    private readonly SemaphoreSlim _persistenceGate = new(1, 1);
    private AppThemeMode _theme = AppThemeMode.System;
    private string _accentColor = AppSettings.Default.AccentColor;
    private bool _useSystemAccent;
    private AccentPreset? _selectedAccentPreset;
    private bool _startWithWindows;
    private bool _minimizeToTray = true;
    private double _windowWidth = AppSettings.Default.WindowWidth;
    private double _windowHeight = AppSettings.Default.WindowHeight;
    private bool _isBusy;
    private string? _statusMessage;
    private string? _errorMessage;

    public SettingsViewModel(ISettingsRepository repository, AutostartService autostart, ThemeManager themeManager)
    {
        _repository = repository;
        _autostart = autostart;
        _themeManager = themeManager;

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy);
        Themes = [AppThemeMode.System, AppThemeMode.Dark, AppThemeMode.Light];
        AccentPresets =
        [
            CreateAccentPreset("Ледяной синий", "#38BDF8"),
            CreateAccentPreset("Бирюзовый", "#2DD4BF"),
            CreateAccentPreset("Индиго", "#818CF8"),
            CreateAccentPreset("Аметист", "#A78BFA"),
            CreateAccentPreset("Изумрудный", "#34D399"),
            CreateAccentPreset("Янтарный", "#FBBF24"),
            CreateAccentPreset("Розовый", "#FB7185"),
            CreateAccentPreset("Графитовый", "#64748B"),
            CreateAccentPreset("Цвет Windows", "#64748B", isSystemAccent: true)
        ];

        FaqItems =
        [
            new("Что такое OpsDock?", "Независимая пользовательская панель для управления и диагностики Desktop Commander Remote. Это не оригинальное приложение и не официальный продукт его разработчиков."),
            new("Где хранятся данные?", "Локально: %LOCALAPPDATA%\\DesktopCommanderRemote\\data\\opsdock.db. Журналы OpsDock находятся в соседней папке logs."),
            new("Отправляет ли OpsDock данные в облако?", "Нет. История и аналитика обрабатываются локально; обязательного облачного сервера или учётной записи нет."),
            new("Что импортируется из истории агента?", "Только имя инструмента, временная метка и технические поля. Аргументы и содержимое ответа не сохраняются."),
            new("Как сделать резервную копию?", "Закройте OpsDock и скопируйте файл data\\opsdock.db. Для восстановления замените файл резервной копией при закрытом приложении."),
            new("Можно ли удалить старую Settings.json?", "Нет необходимости. OpsDock переносит поддерживаемые параметры один раз и оставляет исходный файл без изменений.")
        ];

        SelectedAccentPreset = AccentPresets.First(preset => preset.Hex == _accentColor);
    }

    public event EventHandler<AppSettings>? SettingsSaved;
    public ObservableCollection<AppThemeMode> Themes { get; }
    public ObservableCollection<AccentPreset> AccentPresets { get; }
    public ObservableCollection<FaqItem> FaqItems { get; }
    public AsyncRelayCommand SaveCommand { get; }

    public AppThemeMode Theme { get => _theme; set => SetProperty(ref _theme, value); }
    public string AccentColor { get => _accentColor; set => SetProperty(ref _accentColor, value); }
    public bool UseSystemAccent { get => _useSystemAccent; set => SetProperty(ref _useSystemAccent, value); }
    public AccentPreset? SelectedAccentPreset
    {
        get => _selectedAccentPreset;
        set
        {
            if (value is null || !SetProperty(ref _selectedAccentPreset, value))
                return;

            UseSystemAccent = value.IsSystemAccent;
            if (!value.IsSystemAccent)
                AccentColor = value.Hex;
        }
    }

    public bool StartWithWindows { get => _startWithWindows; set => SetProperty(ref _startWithWindows, value); }
    public bool MinimizeToTray { get => _minimizeToTray; set => SetProperty(ref _minimizeToTray, value); }
    public double WindowWidth { get => _windowWidth; set => SetProperty(ref _windowWidth, value); }
    public double WindowHeight { get => _windowHeight; set => SetProperty(ref _windowHeight, value); }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) SaveCommand.NotifyCanExecuteChanged(); } }
    public string? StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
    public string? ErrorMessage { get => _errorMessage; private set => SetProperty(ref _errorMessage, value); }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var settings = await _repository.GetAsync();
            Theme = settings.Theme;
            AccentColor = settings.AccentColor;
            UseSystemAccent = settings.UseSystemAccent;
            SelectAccentPreset();
            MinimizeToTray = settings.MinimizeToTray;
            WindowWidth = settings.WindowWidth;
            WindowHeight = settings.WindowHeight;
            StartWithWindows = _autostart.IsEnabled;
            StatusMessage = null;
            ErrorMessage = null;
        }
        catch (Exception exception)
        {
            ErrorMessage = "Не удалось загрузить настройки: " + exception.Message;
        }
        finally { IsBusy = false; }
    }

    public async Task SaveAsync()
    {
        if (IsBusy) return;
        await _persistenceGate.WaitAsync();
        if (IsBusy)
        {
            _persistenceGate.Release();
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            var normalizedAccent = WindowsThemeProvider.NormalizeAccentColor(AccentColor);
            var settings = new AppSettings(Theme, normalizedAccent, StartWithWindows, MinimizeToTray,
                Math.Clamp(double.IsFinite(WindowWidth) ? WindowWidth : AppSettings.Default.WindowWidth, 980, 1920),
                Math.Clamp(double.IsFinite(WindowHeight) ? WindowHeight : AppSettings.Default.WindowHeight, 680, 1440),
                UseSystemAccent);
            await _repository.SaveAsync(settings);
            _autostart.SetEnabled(StartWithWindows);
            _themeManager.Apply(System.Windows.Application.Current, Theme, normalizedAccent, UseSystemAccent);
            SettingsSaved?.Invoke(this, settings);
            AccentColor = normalizedAccent;
            WindowWidth = settings.WindowWidth;
            WindowHeight = settings.WindowHeight;
            StatusMessage = "Настройки сохранены.";
        }
        catch (Exception exception)
        {
            ErrorMessage = "Не удалось сохранить настройки: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
            _persistenceGate.Release();
        }
    }

    public async Task SaveWindowSizeAsync(double width, double height, CancellationToken cancellationToken = default)
    {
        var normalizedWidth = Math.Clamp(double.IsFinite(width) ? width : AppSettings.Default.WindowWidth, 980, 1920);
        var normalizedHeight = Math.Clamp(double.IsFinite(height) ? height : AppSettings.Default.WindowHeight, 680, 1440);

        await _persistenceGate.WaitAsync(cancellationToken);
        try
        {
            var current = await _repository.GetAsync(cancellationToken);
            if (Math.Abs(current.WindowWidth - normalizedWidth) < 1
                && Math.Abs(current.WindowHeight - normalizedHeight) < 1)
            {
                return;
            }

            await _repository.SaveAsync(current with
            {
                WindowWidth = normalizedWidth,
                WindowHeight = normalizedHeight
            }, cancellationToken);
            WindowWidth = normalizedWidth;
            WindowHeight = normalizedHeight;
        }
        finally
        {
            _persistenceGate.Release();
        }
    }

    private void SelectAccentPreset()
    {
        var match = AccentPresets.FirstOrDefault(preset =>
            preset.IsSystemAccent == UseSystemAccent &&
            (preset.IsSystemAccent || string.Equals(preset.Hex, AccentColor, StringComparison.OrdinalIgnoreCase)));

        if (match is null)
        {
            match = CreateAccentPreset("Текущий", AccentColor);
            AccentPresets.Insert(0, match);
        }

        SelectedAccentPreset = match;
    }

    private static AccentPreset CreateAccentPreset(string name, string hex, bool isSystemAccent = false)
    {
        var color = (MediaColor)MediaColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return new AccentPreset(name, hex, isSystemAccent ? "Автоматически" : hex, brush, isSystemAccent);
    }
}

public sealed record AccentPreset(string Name, string Hex, string ValueLabel, SolidColorBrush PreviewBrush, bool IsSystemAccent = false);

public sealed record FaqItem(string Question, string Answer);
