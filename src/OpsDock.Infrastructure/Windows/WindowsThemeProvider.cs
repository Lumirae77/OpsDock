using Microsoft.Win32;
using OpsDock.Core.Settings;

namespace OpsDock.Infrastructure.Windows;

public interface IWindowsSettingsReader
{
    int? ReadDword(string subKey, string valueName);
}

public sealed class WindowsRegistrySettingsReader : IWindowsSettingsReader
{
    public int? ReadDword(string subKey, string valueName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        return key?.GetValue(valueName) is int value ? value : null;
    }
}

public sealed record WindowsThemeSnapshot(ThemeMode Theme, string AccentColor);

public sealed class WindowsThemeProvider(IWindowsSettingsReader registryReader)
{
    public const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string DwmKey = @"Software\Microsoft\Windows\DWM";

    public WindowsThemeSnapshot GetCurrentTheme()
    {
        var lightTheme = registryReader.ReadDword(PersonalizeKey, "AppsUseLightTheme");
        var theme = lightTheme switch
        {
            1 => ThemeMode.Light,
            0 => ThemeMode.Dark,
            _ => ThemeMode.System
        };

        var color = registryReader.ReadDword(DwmKey, "ColorizationColor");
        var accent = color is null
            ? AppSettings.Default.AccentColor
            : $"#{(unchecked((uint)color.Value) & 0x00FF_FFFFu):X6}";
        return new WindowsThemeSnapshot(theme, NormalizeAccentColor(accent));
    }

    public static string NormalizeAccentColor(string? value)
    {
        if (value is { Length: 7 } && value[0] == '#'
            && value.AsSpan(1).IndexOfAnyExcept("0123456789ABCDEFabcdef") < 0)
        {
            return value.ToUpperInvariant();
        }

        return AppSettings.Default.AccentColor;
    }
}