using OpsDock.Core.Settings;
using OpsDock.Infrastructure.Windows;

namespace OpsDock.Infrastructure.Tests;

public sealed class WindowsThemeProviderTests
{
    [Fact]
    public void GetCurrentTheme_WhenRegistryValuesAreMissingUsesSystemAndDefaultAccent()
    {
        var provider = new WindowsThemeProvider(new FakeWindowsSettingsReader());

        var snapshot = provider.GetCurrentTheme();

        Assert.Equal(ThemeMode.System, snapshot.Theme);
        Assert.Equal(AppSettings.Default.AccentColor, snapshot.AccentColor);
    }

    [Fact]
    public void GetCurrentTheme_MapsWindowsLightThemeAndDwmAccent()
    {
        var reader = new FakeWindowsSettingsReader();
        reader.Values[(WindowsThemeProvider.PersonalizeKey, "AppsUseLightTheme")] = 0;
        reader.Values[(WindowsThemeProvider.DwmKey, "ColorizationColor")] = unchecked((int)0xFF0078D7);
        var provider = new WindowsThemeProvider(reader);

        var snapshot = provider.GetCurrentTheme();

        Assert.Equal(ThemeMode.Dark, snapshot.Theme);
        Assert.Equal("#0078D7", snapshot.AccentColor);
    }

    [Theory]
    [InlineData("not-a-color")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    [InlineData(null)]
    public void NormalizeAccentColor_InvalidValuesFallBackToDefault(string? value)
    {
        Assert.Equal(AppSettings.Default.AccentColor, WindowsThemeProvider.NormalizeAccentColor(value));
    }
}