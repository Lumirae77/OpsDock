using OpsDock.App.Services;
using OpsDock.App.ViewModels;
using OpsDock.Core.Settings;
using OpsDock.Infrastructure.Windows;

namespace OpsDock.App.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task SaveWindowSizeAsync_UpdatesOnlyBoundsAndPreservesOtherPreferences()
    {
        var existing = new AppSettings(
            ThemeMode.Light, "#123456", StartWithWindows: true, MinimizeToTray: false,
            WindowWidth: 1120, WindowHeight: 760, UseSystemAccent: true);
        var repository = new FakeSettingsRepository(existing);
        var viewModel = CreateViewModel(repository);

        await viewModel.SaveWindowSizeAsync(1240, 900);

        Assert.Equal(existing with { WindowWidth = 1240, WindowHeight = 900 }, repository.Settings);
        Assert.Equal(1240, viewModel.WindowWidth);
        Assert.Equal(900, viewModel.WindowHeight);
    }

    [Fact]
    public async Task SaveWindowSizeAsync_ClampsBoundsToSupportedWindowRange()
    {
        var repository = new FakeSettingsRepository(AppSettings.Default);
        var viewModel = CreateViewModel(repository);

        await viewModel.SaveWindowSizeAsync(500, 2000);

        Assert.Equal(980, repository.Settings.WindowWidth);
        Assert.Equal(1440, repository.Settings.WindowHeight);
    }

    [Fact]
    public void SelectingAccentPreset_UpdatesAccentAndSystemAccentMode()
    {
        var viewModel = CreateViewModel(new FakeSettingsRepository(AppSettings.Default));

        viewModel.SelectedAccentPreset = viewModel.AccentPresets.Single(preset => preset.Name == "Янтарный");

        Assert.Equal("#FBBF24", viewModel.AccentColor);
        Assert.False(viewModel.UseSystemAccent);

        viewModel.SelectedAccentPreset = viewModel.AccentPresets.Single(preset => preset.IsSystemAccent);

        Assert.True(viewModel.UseSystemAccent);
        Assert.Equal("#FBBF24", viewModel.AccentColor);
    }

    private static SettingsViewModel CreateViewModel(FakeSettingsRepository repository)
    {
        var themeProvider = new WindowsThemeProvider(new FakeWindowsSettingsReader());
        var themeManager = new ThemeManager(themeProvider);
        var autostart = new AutostartService(new FakeAutostartRegistry(), @"C:\Apps\OpsDock\OpsDock.App.exe");
        return new SettingsViewModel(repository, autostart, themeManager);
    }

    private sealed class FakeSettingsRepository(AppSettings settings) : ISettingsRepository
    {
        public AppSettings Settings { get; private set; } = settings;

        public Task<AppSettings> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Settings);

        public Task SaveAsync(AppSettings value, CancellationToken cancellationToken = default)
        {
            Settings = value;
            return Task.CompletedTask;
        }

        public Task<bool> HasSavedSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> HasMigrationMarkerAsync(string marker, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task MarkMigrationCompleteAsync(string marker, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeAutostartRegistry : IAutostartRegistry
    {
        public string? ReadValue(string name) => null;
        public void WriteValue(string name, string value) { }
        public void DeleteValue(string name) { }
    }

    private sealed class FakeWindowsSettingsReader : IWindowsSettingsReader
    {
        public int? ReadDword(string subKey, string valueName) => null;
    }
}
