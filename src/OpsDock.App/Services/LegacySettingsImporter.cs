using System.IO;
using System.Text.Json;
using OpsDock.Core.Settings;
using OpsDock.Infrastructure.Windows;

namespace OpsDock.App.Services;

public enum LegacySettingsImportStatus
{
    Imported,
    AlreadyImported,
    ExistingSettingsPreserved,
    FileMissing,
    InvalidFile
}

public sealed record LegacySettingsImportResult(LegacySettingsImportStatus Status, AppSettings? Settings = null);

public sealed class LegacySettingsImporter(
    ISettingsRepository settingsRepository,
    WindowsThemeProvider themeProvider,
    string legacySettingsPath)
{
    public const string MigrationMarker = "legacy-settings-json-v1";

    public async Task<LegacySettingsImportResult> ImportIfNeededAsync(CancellationToken cancellationToken = default)
    {
        if (await settingsRepository.HasMigrationMarkerAsync(MigrationMarker, cancellationToken).ConfigureAwait(false))
            return new LegacySettingsImportResult(LegacySettingsImportStatus.AlreadyImported);

        if (await settingsRepository.HasSavedSettingsAsync(cancellationToken).ConfigureAwait(false))
        {
            await settingsRepository.MarkMigrationCompleteAsync(MigrationMarker, cancellationToken).ConfigureAwait(false);
            return new LegacySettingsImportResult(LegacySettingsImportStatus.ExistingSettingsPreserved);
        }

        if (!File.Exists(legacySettingsPath))
        {
            await settingsRepository.MarkMigrationCompleteAsync(MigrationMarker, cancellationToken).ConfigureAwait(false);
            return new LegacySettingsImportResult(LegacySettingsImportStatus.FileMissing);
        }

        JsonDocument document;
        try
        {
            await using var stream = new FileStream(legacySettingsPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await settingsRepository.MarkMigrationCompleteAsync(MigrationMarker, cancellationToken).ConfigureAwait(false);
            return new LegacySettingsImportResult(LegacySettingsImportStatus.InvalidFile);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                await settingsRepository.MarkMigrationCompleteAsync(MigrationMarker, cancellationToken).ConfigureAwait(false);
                return new LegacySettingsImportResult(LegacySettingsImportStatus.InvalidFile);
            }

            var root = document.RootElement;
            var theme = ReadTheme(root);
            var useSystemAccent = string.Equals(ReadString(root, "AccentMode"), "System", StringComparison.OrdinalIgnoreCase);
            var accent = ReadAccent(root, useSystemAccent);
            var settings = new AppSettings(
                Theme: theme,
                AccentColor: accent,
                StartWithWindows: false,
                MinimizeToTray: true,
                WindowWidth: Clamp(ReadNumber(root, "WindowWidth"), AppSettings.Default.WindowWidth, 980, 1920),
                WindowHeight: Clamp(ReadNumber(root, "WindowHeight"), AppSettings.Default.WindowHeight, 680, 1440),
                UseSystemAccent: useSystemAccent);

            await settingsRepository.SaveAsync(settings, cancellationToken).ConfigureAwait(false);
            await settingsRepository.MarkMigrationCompleteAsync(MigrationMarker, cancellationToken).ConfigureAwait(false);
            return new LegacySettingsImportResult(LegacySettingsImportStatus.Imported, settings);
        }
    }

    private ThemeMode ReadTheme(JsonElement root)
    {
        var value = ReadString(root, "ThemeMode");
        return Enum.TryParse<ThemeMode>(value, ignoreCase: true, out var theme) && Enum.IsDefined(theme)
            ? theme
            : AppSettings.Default.Theme;
    }

    private string ReadAccent(JsonElement root, bool useSystemAccent)
    {
        if (useSystemAccent) return themeProvider.GetCurrentTheme().AccentColor;
        return WindowsThemeProvider.NormalizeAccentColor(ReadString(root, "AccentHex"));
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? ReadNumber(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out var number)
        && double.IsFinite(number)
            ? number
            : null;

    private static double Clamp(double? value, double fallback, double minimum, double maximum) =>
        Math.Clamp(value ?? fallback, minimum, maximum);
}
