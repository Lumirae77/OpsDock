using OpsDock.App.Services;
using OpsDock.Core.Settings;
using OpsDock.Infrastructure.Windows;

namespace OpsDock.App.Tests;

public sealed class LegacySettingsImporterTests
{
    [Fact]
    public async Task ImportIfNeededAsync_WhenFileIsMissingMarksMigrationWithoutCreatingSettings()
    {
        var path = NewPath();
        var repository = new FakeSettingsRepository();
        var importer = new LegacySettingsImporter(repository, CreateThemeProvider(), path);

        var result = await importer.ImportIfNeededAsync();

        Assert.Equal(LegacySettingsImportStatus.FileMissing, result.Status);
        Assert.Null(repository.Settings);
        Assert.Contains(LegacySettingsImporter.MigrationMarker, repository.Markers);
        DeleteIfPresent(path);
    }

    [Fact]
    public async Task ImportIfNeededAsync_WhenJsonIsInvalidFallsBackToDefaultsAndDoesNotRewriteSource()
    {
        var path = NewPath();
        await File.WriteAllTextAsync(path, "{ invalid");
        var original = await File.ReadAllTextAsync(path);
        var repository = new FakeSettingsRepository();
        var importer = new LegacySettingsImporter(repository, CreateThemeProvider(), path);

        var result = await importer.ImportIfNeededAsync();

        Assert.Equal(LegacySettingsImportStatus.InvalidFile, result.Status);
        Assert.Null(repository.Settings);
        Assert.Equal(original, await File.ReadAllTextAsync(path));
        DeleteIfPresent(path);
    }

    [Fact]
    public async Task ImportIfNeededAsync_MapsSystemThemeAccentAndClampsLegacyWindowSize()
    {
        var path = NewPath();
        await File.WriteAllTextAsync(path, """
            {
              "ThemeMode": "System",
              "AccentHex": "#0000FF",
              "AccentMode": "System",
              "WindowWidth": 620,
              "WindowHeight": 2000
            }
            """);
        var repository = new FakeSettingsRepository();
        var importer = new LegacySettingsImporter(repository, CreateThemeProvider(), path);

        var result = await importer.ImportIfNeededAsync();

        Assert.Equal(LegacySettingsImportStatus.Imported, result.Status);
        Assert.NotNull(repository.Settings);
        Assert.Equal(ThemeMode.System, repository.Settings.Theme);
        Assert.Equal("#AABBCC", repository.Settings.AccentColor);
        Assert.True(repository.Settings.UseSystemAccent);
        Assert.Equal(980, repository.Settings.WindowWidth);
        Assert.Equal(1440, repository.Settings.WindowHeight);
        Assert.Contains(LegacySettingsImporter.MigrationMarker, repository.Markers);
        Assert.True(File.Exists(path));
        DeleteIfPresent(path);
    }

    [Fact]
    public async Task ImportIfNeededAsync_DoesNotOverwriteSettingsAlreadySavedInSqlite()
    {
        var path = NewPath();
        await File.WriteAllTextAsync(path, """{"ThemeMode":"Light","AccentMode":"Custom","AccentHex":"#123456"}""");
        var existing = new AppSettings(ThemeMode.Dark, "#ABCDEF", WindowWidth: 1200, WindowHeight: 800);
        var repository = new FakeSettingsRepository(existing);
        var importer = new LegacySettingsImporter(repository, CreateThemeProvider(), path);

        var result = await importer.ImportIfNeededAsync();

        Assert.Equal(LegacySettingsImportStatus.ExistingSettingsPreserved, result.Status);
        Assert.Equal(existing, repository.Settings);
        Assert.Contains(LegacySettingsImporter.MigrationMarker, repository.Markers);
        DeleteIfPresent(path);
    }

    private static string NewPath() => Path.Combine(Path.GetTempPath(), $"OpsDock.LegacySettings-{Guid.NewGuid():N}.json");
    private static void DeleteIfPresent(string path) { if (File.Exists(path)) File.Delete(path); }

    private static WindowsThemeProvider CreateThemeProvider()
    {
        var reader = new FakeWindowsSettingsReader();
        reader.Values[(WindowsThemeProvider.PersonalizeKey, "AppsUseLightTheme")] = 1;
        reader.Values[(WindowsThemeProvider.DwmKey, "ColorizationColor")] = unchecked((int)0xFFAABBCC);
        return new WindowsThemeProvider(reader);
    }

    private sealed class FakeWindowsSettingsReader : IWindowsSettingsReader
    {
        public Dictionary<(string Key, string Name), int> Values { get; } = [];
        public int? ReadDword(string subKey, string valueName) =>
            Values.TryGetValue((subKey, valueName), out var value) ? value : null;
    }

    private sealed class FakeSettingsRepository(AppSettings? existing = null) : ISettingsRepository
    {
        public AppSettings? Settings { get; private set; } = existing;
        public HashSet<string> Markers { get; } = [];

        public Task<AppSettings> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Settings ?? AppSettings.Default);

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            Settings = settings;
            return Task.CompletedTask;
        }

        public Task<bool> HasSavedSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Settings is not null);

        public Task<bool> HasMigrationMarkerAsync(string marker, CancellationToken cancellationToken = default) =>
            Task.FromResult(Markers.Contains(marker));

        public Task MarkMigrationCompleteAsync(string marker, CancellationToken cancellationToken = default)
        {
            Markers.Add(marker);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ImportIfNeededAsync_InvalidFieldsFallBackToSafeDefaults()
    {
        var path = NewPath();
        await File.WriteAllTextAsync(path, """
            {
              "ThemeMode": "not-a-theme",
              "AccentMode": "Custom",
              "AccentHex": "not-a-color",
              "WindowWidth": "wide",
              "WindowHeight": -100
            }
            """);
        var repository = new FakeSettingsRepository();
        var importer = new LegacySettingsImporter(repository, CreateThemeProvider(), path);

        var result = await importer.ImportIfNeededAsync();

        Assert.Equal(LegacySettingsImportStatus.Imported, result.Status);
        Assert.NotNull(repository.Settings);
        Assert.Equal(AppSettings.Default.Theme, repository.Settings.Theme);
        Assert.Equal(AppSettings.Default.AccentColor, repository.Settings.AccentColor);
        Assert.Equal(AppSettings.Default.WindowWidth, repository.Settings.WindowWidth);
        Assert.Equal(680, repository.Settings.WindowHeight);
        Assert.False(repository.Settings.UseSystemAccent);
        DeleteIfPresent(path);
    }
}
