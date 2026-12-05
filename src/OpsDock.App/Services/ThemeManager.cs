using System.Windows;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;
using MediaColors = System.Windows.Media.Colors;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using AppThemeMode = OpsDock.Core.Settings.ThemeMode;
using OpsDock.Infrastructure.Windows;

namespace OpsDock.App.Services;

public sealed class ThemeManager(WindowsThemeProvider windowsThemeProvider)
{
    private static readonly MediaColor ButtonTextColor = MediaColor.FromRgb(11, 20, 32);

    public void Apply(System.Windows.Application application, AppThemeMode mode, string accentColor, bool useSystemAccent = false)
    {
        ArgumentNullException.ThrowIfNull(application);
        if (mode == AppThemeMode.System)
        {
            var systemTheme = windowsThemeProvider.GetCurrentTheme().Theme;
            mode = systemTheme == AppThemeMode.System ? AppThemeMode.Dark : systemTheme;
        }

        var dictionary = new ResourceDictionary
        {
            Source = new Uri(mode == AppThemeMode.Light
                ? "/OpsDock.App;component/Themes/Light.xaml"
                : "/OpsDock.App;component/Themes/Dark.xaml", UriKind.Relative)
        };
        application.Resources.MergedDictionaries.Clear();
        application.Resources.MergedDictionaries.Add(dictionary);

        var normalized = useSystemAccent
            ? windowsThemeProvider.GetCurrentTheme().AccentColor
            : WindowsThemeProvider.NormalizeAccentColor(accentColor);
        var accent = (MediaColor)MediaColorConverter.ConvertFromString(normalized);
        var hover = Blend(accent, mode == AppThemeMode.Light ? MediaColors.Black : MediaColors.White,
            mode == AppThemeMode.Light ? 0.12 : 0.11);
        var pressed = Blend(accent, MediaColors.Black, 0.18);

        application.Resources["AccentBrush"] = CreateBrush(accent);
        application.Resources["AccentHoverBrush"] = CreateBrush(hover);
        application.Resources["AccentPressedBrush"] = CreateBrush(pressed);
        application.Resources["AccentForegroundBrush"] = CreateBrush(GetReadableForeground(accent));
        application.Resources["AccentHoverForegroundBrush"] = CreateBrush(GetReadableForeground(hover));
        application.Resources["AccentPressedForegroundBrush"] = CreateBrush(GetReadableForeground(pressed));
    }

    private static MediaColor Blend(MediaColor source, MediaColor overlay, double amount) =>
        MediaColor.FromRgb(
            (byte)Math.Round(source.R + (overlay.R - source.R) * amount),
            (byte)Math.Round(source.G + (overlay.G - source.G) * amount),
            (byte)Math.Round(source.B + (overlay.B - source.B) * amount));

    private static MediaColor GetReadableForeground(MediaColor background)
    {
        var darkContrast = ContrastRatio(background, ButtonTextColor);
        var whiteContrast = ContrastRatio(background, MediaColors.White);
        return darkContrast >= whiteContrast ? ButtonTextColor : MediaColors.White;
    }

    private static double ContrastRatio(MediaColor first, MediaColor second)
    {
        var firstLuminance = RelativeLuminance(first);
        var secondLuminance = RelativeLuminance(second);
        var lighter = Math.Max(firstLuminance, secondLuminance);
        var darker = Math.Min(firstLuminance, secondLuminance);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(MediaColor color)
    {
        static double Linearize(byte channel)
        {
            var value = channel / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.R)
             + 0.7152 * Linearize(color.G)
             + 0.0722 * Linearize(color.B);
    }

    private static SolidColorBrush CreateBrush(MediaColor color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
