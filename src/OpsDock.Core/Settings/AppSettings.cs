namespace OpsDock.Core.Settings;

public enum ThemeMode
{
    System,
    Light,
    Dark
}

public sealed record AppSettings(
    ThemeMode Theme = ThemeMode.System,
    string AccentColor = "#38BDF8",
    bool StartWithWindows = false,
    bool MinimizeToTray = true,
    double WindowWidth = 1120,
    double WindowHeight = 760,
    bool UseSystemAccent = false)
{
    public static AppSettings Default { get; } = new();
}
