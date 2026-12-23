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
        var buttonAccent = ConsumerBuild.Enabled ? SoftenTeal(accent) : accent;
        var hover = Blend(buttonAccent, mode == AppThemeMode.Light ? MediaColors.Black : MediaColors.White,
            mode == AppThemeMode.Light ? 0.12 : 0.11);
        var pressed = Blend(buttonAccent, MediaColors.Black, 0.18);

        application.Resources["AccentBrush"] = CreateBrush(accent);
        application.Resources["ButtonAccentBrush"] = CreateBrush(buttonAccent);
        application.Resources["AccentHoverBrush"] = CreateBrush(hover);
        application.Resources["AccentPressedBrush"] = CreateBrush(pressed);
        application.Resources["AccentForegroundBrush"] = CreateBrush(GetReadableForeground(buttonAccent));
        application.Resources["AccentHoverForegroundBrush"] = CreateBrush(GetReadableForeground(hover));
        application.Resources["AccentPressedForegroundBrush"] = CreateBrush(GetReadableForeground(pressed));
        if (ConsumerBuild.Enabled)
        {
            if (!SystemParameters.HighContrast)
                application.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/OpsDock.App;component/Themes/ConsumerChrome.xaml", UriKind.Relative)
                });
            bool light = mode == AppThemeMode.Light;
            void Neutral(string key, string warm, string graphite) =>
                application.Resources[key] = CreateBrush((MediaColor)MediaColorConverter.ConvertFromString(light ? warm : graphite));
            Neutral("AppBackgroundBrush", "#F8F8F6", "#08090B");
            application.Resources["ConsumerSmallFont"] = new System.Windows.Media.FontFamily(
                new Uri("pack://application:,,,/"), "./Assets/Fonts/#Nunito, Microsoft YaHei UI, Segoe UI");
            Neutral("ConsumerCaptionBrush", "#F1F3F4", "#181A1E");
            Neutral("ConsumerCaptionInkBrush", "#59636D", "#A3A6B0");
            Neutral("ConsumerCaptionHoverBrush", "#E1E7EC", "#2B2D31");
            Neutral("ConsumerCaptionCloseBrush", "#F4D6DC", "#5C2937");
            application.Resources["ConsumerCaptionGlassBrush"] = Gradient(
                light ? "#FFFFFE" : "#1C1D22", light ? "#F2F4F6" : "#18191D", light ? "#E3E8ED" : "#131418");
            Neutral("SidebarBackgroundBrush", "#F8F8F7", "#0E0F11");
            Neutral("PanelBackgroundBrush", "#F7F9FA", "#111215");
            Neutral("PanelRaisedBackgroundBrush", "#EEF1F4", "#222429");
            Neutral("BorderBrush", "#C5CCD3", "#36383C");
            Neutral("PrimaryTextBrush", "#202933", "#F1F1F1");
            Neutral("SecondaryTextBrush", "#424C57", "#C1C3C7");
            Neutral("MutedTextBrush", "#576370", "#A2A5AA");
            application.Resources["ConsumerBackdropBrush"] = Gradient(
                light ? "#FFFEFB" : "#171C26", light ? "#E4EAF0" : "#222833", light ? "#F5F0EC" : "#141A23");
            application.Resources["ConsumerHomeBackdropBrush"] = Gradient(
                light ? "#FFFDF9" : "#10131C", light ? "#E3E9F0" : "#151B27", light ? "#F3EEEA" : "#0C1119");
            application.Resources["ConsumerSceneLightBrush"] = SceneLight(accent, light, !SystemParameters.HighContrast);
            application.Resources["ConsumerLightWaves"] = light;
            // Optical hierarchy: a restrained diagonal specular rim, a tinted
            // translucent panel, and higher-opacity material under menus/text.
            // Static frozen brushes avoid per-control blur or scene capture.
            bool glassEnabled = !SystemParameters.HighContrast;
            application.Resources["ConsumerGlassBrush"] = glassEnabled ? Gradient(
                light ? "#D5FFFFFF" : "#D32A2E35", light ? "#BCF5F8FC" : "#CF191C23",
                light ? "#D2EDF2F6" : "#E012151A") : application.Resources["PanelBackgroundBrush"];
            application.Resources["ConsumerEdgeBrush"] = glassEnabled ? Gradient(
                light ? "#D9FFFFFF" : "#88F2F5FF", light ? "#598A9BAE" : "#276F8196",
                light ? "#84B0BEC9" : "#557A8593") : application.Resources["BorderBrush"];
            application.Resources["ConsumerControlRimBrush"] = glassEnabled ? Gradient(
                light ? "#CDFFFFFF" : "#63F5FAFF", light ? "#00FFFFFF" : "#00FFFFFF",
                light ? "#1F8498B2" : "#245D6E84") : CreateBrush(MediaColors.Transparent);
            application.Resources["ConsumerPopupGlassBrush"] = glassEnabled ? Gradient(
                light ? "#FCFFFFFF" : "#FC292D35", light ? "#FAF9FBFC" : "#FC20242B",
                light ? "#FCEDF1F5" : "#FC1A1D23") : application.Resources["PanelBackgroundBrush"];
            if (glassEnabled)
                application.Resources["ControlBackgroundBrush"] = Gradient(
                    light ? "#F7FFFFFF" : "#E52A2D35", light ? "#EBF6F9FC" : "#E51E2128",
                    light ? "#F5EDF2F6" : "#F11A1D23");
            application.Resources["ConsumerHaloBrush"] = Halo(light ? MediaColor.FromRgb(178,177,170) :
                MediaColor.FromRgb(163,165,170), light ? (byte)43 : (byte)47);
            application.Resources["ConsumerSecondHaloBrush"] = Halo(light ? MediaColor.FromRgb(205,205,202) :
                MediaColor.FromRgb(134,136,141), light ? (byte)35 : (byte)33);
            bool ornaments = !SystemParameters.HighContrast;
            application.Resources["ConsumerRibbonNearBrush"] = GlassRibbon(accent, light, false, ornaments);
            application.Resources["ConsumerRibbonFarBrush"] = GlassRibbon(accent, light, true, ornaments);
            application.Resources["ConsumerRibbonEdgeBrush"] = CreateBrush(!ornaments ? MediaColors.Transparent : light
                ? MediaColor.FromArgb(200,255,255,255) : MediaColor.FromArgb(109,230,232,238));
            application.Resources["ConsumerRibbonSheenBrush"] = RibbonSheen(accent, light, ornaments);
            application.Resources["ConsumerHomeRibbonNearBrush"] = GlassRibbon(accent, light, false, ornaments, home: true);
            application.Resources["ConsumerHomeRibbonFarBrush"] = GlassRibbon(accent, light, true, ornaments, home: true);
            application.Resources["ConsumerHomeRibbonSheenBrush"] = RibbonSheen(accent, light, ornaments, home: true);
            application.Resources["ConsumerRibbonShadeBrush"] = CreateBrush(!ornaments ? MediaColors.Transparent : light
                ? MediaColor.FromArgb(42,94,96,103) : MediaColor.FromArgb(118,2,3,5));
            foreach (Window window in application.Windows) ConsumerTitleBar.Apply(window);
        }
    }
    private static System.Windows.Media.Brush SceneLight(MediaColor accent, bool light, bool enabled)
    {
        if (!enabled) return CreateBrush(MediaColors.Transparent);
        // Faint reflected light under the two separate wave contours. The neutral
        // base is still predominant; the chosen accent is not used as a fill.
        var spill = Blend(light ? MediaColor.FromRgb(174,184,199) : MediaColor.FromRgb(65,49,81),
            accent, light ? .17 : .42);
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new(.36,.34), Center = new(.46,.45), RadiusX = .74, RadiusY = .70
        };
        brush.GradientStops.Add(new(MediaColor.FromArgb(light ? (byte)49 : (byte)85, spill.R, spill.G, spill.B), 0));
        brush.GradientStops.Add(new(MediaColor.FromArgb(light ? (byte)22 : (byte)39, spill.R, spill.G, spill.B), .53));
        brush.GradientStops.Add(new(MediaColor.FromArgb(0, spill.R, spill.G, spill.B), 1));
        brush.Freeze();
        return brush;
    }

    private static System.Windows.Media.Brush RibbonSheen(MediaColor accent, bool light, bool enabled, bool home = false)
    {
        if (!enabled) return CreateBrush(MediaColors.Transparent);
        accent = SoftenTeal(accent);
        var reflection = new LinearGradientBrush { StartPoint = new(0, .8), EndPoint = new(1, .2) };
        var baseColor = light ? (home ? MediaColor.FromRgb(92,117,149) : MediaColor.FromRgb(106,129,158)) : MediaColor.FromRgb(130,142,163);
        var lineAccent = light ? LuminousAccent(accent) : accent;
        var coloredLight = Blend(baseColor, lineAccent, light ? (home ? .95 : .87) : home ? .64 : .46);
        var transparent = MediaColor.FromArgb(0, coloredLight.R, coloredLight.G, coloredLight.B);
        reflection.GradientStops.Add(new(transparent, 0));
        reflection.GradientStops.Add(new(light && home
            ? MediaColor.FromArgb(128, coloredLight.R, coloredLight.G, coloredLight.B) : transparent, .18));
        reflection.GradientStops.Add(new(MediaColor.FromArgb(light ? (home ? (byte)249 : (byte)220) : (byte)185,
            coloredLight.R, coloredLight.G, coloredLight.B), .48));
        var pearl = Blend(coloredLight, MediaColors.White, light ? (home ? .10 : .18) : .49);
        reflection.GradientStops.Add(new(MediaColor.FromArgb(light ? (byte)208 : (byte)132, pearl.R, pearl.G, pearl.B), .61));
        reflection.GradientStops.Add(new(MediaColor.FromArgb(light && home ? (byte)144 : (byte)45, coloredLight.R, coloredLight.G, coloredLight.B), .73));
        reflection.GradientStops.Add(new(light && home
            ? MediaColor.FromArgb(79, coloredLight.R, coloredLight.G, coloredLight.B) : transparent, .83));
        reflection.GradientStops.Add(new(transparent, 1));
        reflection.Freeze();
        return reflection;
    }

    private static System.Windows.Media.Brush GlassRibbon(MediaColor accent, bool light, bool far, bool enabled, bool home = false)
    {
        if (!enabled) return CreateBrush(MediaColors.Transparent);
        accent = SoftenTeal(accent);
        var neutral = light ? (far ? MediaColor.FromRgb(134,153,181) : MediaColor.FromRgb(119,140,171)) :
            home ? MediaColor.FromRgb(72,81,111) : MediaColor.FromRgb(103,114,139);
        var tinted = light ? Blend(neutral, LuminousAccent(accent), far ? .71 : .83)
            : Blend(neutral, accent, home ? (far ? .61 : .71) : (far ? .32 : .45));
        var translucent = new LinearGradientBrush { StartPoint = new(0, .8), EndPoint = new(1, .2) };
        MediaColor Opacity(MediaColor color, byte alpha) => MediaColor.FromArgb(alpha, color.R, color.G, color.B);
        translucent.GradientStops.Add(new(Opacity(neutral, light ? (byte)43 : (byte)33), 0));
        translucent.GradientStops.Add(new(Opacity(tinted, light ? (home ? (byte)160 : (byte)131) : home ? (byte)142 : (byte)121), .43));
        translucent.GradientStops.Add(new(Opacity(neutral, light ? (byte)25 : (byte)35), .76));
        translucent.GradientStops.Add(new(Opacity(neutral, 8), 1));
        translucent.Freeze();
        return translucent;
    }

    private static System.Windows.Media.Brush Gradient(string first, string middle, string last)
    {
        var brush = new LinearGradientBrush { StartPoint = new(0,0), EndPoint = new(1,1) };
        brush.GradientStops.Add(new((MediaColor)MediaColorConverter.ConvertFromString(first), 0));
        brush.GradientStops.Add(new((MediaColor)MediaColorConverter.ConvertFromString(middle), .57));
        brush.GradientStops.Add(new((MediaColor)MediaColorConverter.ConvertFromString(last), 1));
        brush.Freeze();
        return brush;
    }

    private static System.Windows.Media.Brush Halo(MediaColor color, byte alpha)
    {
        var brush = new RadialGradientBrush(MediaColor.FromArgb(alpha,color.R,color.G,color.B),
            MediaColor.FromArgb(0,color.R,color.G,color.B));
        brush.Freeze();
        return brush;
    }

    internal static MediaColor SoftenTeal(MediaColor accent) =>
        accent == MediaColor.FromRgb(45, 212, 191) ? MediaColor.FromRgb(100, 197, 184) : accent;

    private static MediaColor LuminousAccent(MediaColor accent)
    {
        double mean = .2126 * accent.R + .7152 * accent.G + .0722 * accent.B;
        double level = 162 + (mean - 150) * .32;
        byte Channel(byte value) => (byte)Math.Clamp(Math.Round(level + (value - mean) * 1.10), 0, 255);
        return MediaColor.FromRgb(Channel(accent.R), Channel(accent.G), Channel(accent.B));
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
