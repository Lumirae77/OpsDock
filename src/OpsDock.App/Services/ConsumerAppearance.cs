using System.IO;
using System.Text.Json;
using System.Windows;
using ThemeMode = OpsDock.Core.Settings.ThemeMode;
using OpsDock.Infrastructure;
using OpsDock.Infrastructure.Windows;

namespace OpsDock.App.Services;

internal sealed record ConsumerAppearance(string Language, string Theme, string Accent, bool LiveBackground = true, bool OptimizedCapture = true, bool SeasonalThemes = true, int VoiceRate = 0, string? VoiceModelPath = null)
{
    internal static readonly string[] AccentChoices =
        ["system", "#65B5D9", "#2DD4BF", "#818CF8", "#A78BFA", "#D78398", "#D1A758", "#64748B"];
    internal static ConsumerAppearance Default { get; } = new("ru", "system", AccentChoices[1]);
    private static string FileName => Path.Combine(AppPaths.DataDirectory, "consumer-appearance.json");
    internal static string CurrentLanguage { get; private set; } = "ru";
    internal static System.Globalization.CultureInfo Culture => ConsumerLocale.CultureFor(CurrentLanguage);

    internal static ConsumerAppearance Read()
    {
        try
        {
            using var file = File.OpenRead(FileName);
            if (file.Length is < 2 or > 2048) return Default;
            return (JsonSerializer.Deserialize<ConsumerAppearance>(file) ?? Default).Normalize();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return Default; }
    }

    internal ConsumerAppearance Normalize() => new(ConsumerLocale.Normalize(Language),
        Theme is "system" or "dark" or "light" ? Theme : "system",
        NormalizeAccent(Accent), LiveBackground, OptimizedCapture, SeasonalThemes, Math.Clamp(VoiceRate,-4,4),
        VoiceModelPath is {Length:>0 and <=240} model && Path.IsPathFullyQualified(model)?model:null);

    internal static string NormalizeAccent(string color)
    {
        if (string.Equals(color, "system", StringComparison.OrdinalIgnoreCase)) return "system";
        return WindowsThemeProvider.NormalizeAccentColor(color).ToUpperInvariant() switch
        {
            "#38BDF8" => AccentChoices[1],
            "#FB7185" => AccentChoices[5],
            "#FBBF24" => AccentChoices[6],
            var valid => valid
        };
    }

    internal bool TrySave()
    {
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            temporary = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, Normalize());
            File.Move(temporary, FileName, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            if (temporary is not null) try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal void Apply(System.Windows.Application app, ThemeManager themes)
    {
        CurrentLanguage = ConsumerLocale.Normalize(Language);
        app.Resources["ConsumerLanguage"] = System.Windows.Markup.XmlLanguage.GetLanguage(Culture.IetfLanguageTag);
        foreach (var (key, ru, en) in Text)
            app.Resources[key] = Tr(ru, en);
        ApplySeason(app, DateTime.Today, themes);
    }

    internal void ApplySeason(System.Windows.Application app, DateTime localDate, ThemeManager? themes = null)
    {
        var mode = Theme switch { "light" => ThemeMode.Light, "dark" => ThemeMode.Dark, _ => ThemeMode.System };
        var season = ConsumerSeasonalPalette.Resolve(DateOnly.FromDateTime(localDate), SeasonalThemes && !SystemParameters.HighContrast);
        // Always reset all normal resources first, including on Off, calendar
        // rollover and accessibility changes. The saved Accent never changes.
        themes ??= new ThemeManager(new WindowsThemeProvider(new WindowsRegistrySettingsReader()));
        themes.Apply(app,mode,season.Active ? season.Accent : Accent=="system" ? "#38BDF8" : Accent,
            !season.Active && Accent=="system");
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(season.Accent);
        System.Windows.Media.SolidColorBrush Solid(byte alpha) => new(System.Windows.Media.Color.FromArgb(alpha,color.R,color.G,color.B));
        var tint = new System.Windows.Media.RadialGradientBrush(
            System.Windows.Media.Color.FromArgb(110,color.R,color.G,color.B),
            System.Windows.Media.Color.FromArgb(0,color.R,color.G,color.B))
            {Center=new System.Windows.Point(.8,.15),GradientOrigin=new System.Windows.Point(.8,.15)};
        app.Resources["ConsumerSeasonalTintBrush"] = tint;
        app.Resources["ConsumerSeasonalFillBrush"] = Solid(70);
        app.Resources["ConsumerSeasonalEdgeBrush"] = Solid(235);
        bool artworkLight=app.Resources["ConsumerLightWaves"] is true;
        byte ArtChannel(byte v)=>(byte)(artworkLight?v*.53:v+(255-v)*.45);
        app.Resources["ConsumerSeasonalArtworkEdgeBrush"]=new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromArgb(230,ArtChannel(color.R),ArtChannel(color.G),ArtChannel(color.B)));
        app.Resources["ConsumerSeasonalArtworkFillBrush"]=Solid(artworkLight?(byte)125:(byte)110);
        app.Resources["ConsumerSeasonalVisibility"] = season.Active ? Visibility.Visible : Visibility.Collapsed;
        app.Resources["ConsumerSeasonalLabel"] = Tr(season.Ru,season.En);
        app.Resources["ConsumerSeasonalGlyph"] = season.Active ? season.En.Split(' ')[0] : "";
        foreach (var (key,kind) in new[]{("ConsumerWinterVisibility","winter"),("ConsumerHalloweenVisibility","halloween"),
            ("ConsumerValentineVisibility","valentine"),("ConsumerEarthVisibility","earth")})
            app.Resources[key] = season.Kind==kind ? Visibility.Visible : Visibility.Collapsed;

        app.Resources["ConsumerPrimarySurfaceBrush"]=season.Active ? app.Resources["ButtonAccentBrush"] : app.Resources["PanelRaisedBackgroundBrush"];
        app.Resources["ConsumerPrimaryInkBrush"]=season.Active ? app.Resources["AccentForegroundBrush"] : app.Resources["PrimaryTextBrush"];
        if(!season.Active) { SetHeroGlass(app); return; }
        // ThemeManager has already selected the effective light/dark mode and
        // computed readable accent foregrounds. Tint the scene, not its text.
        bool light=app.Resources["ConsumerLightWaves"] is true;
        var start=(System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(light?season.LightStart:season.DarkStart);
        var middle=(System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(light?season.LightMiddle:season.DarkMiddle);
        var end=(System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(light?season.LightEnd:season.DarkEnd);
        var scene=new System.Windows.Media.LinearGradientBrush {StartPoint=new System.Windows.Point(0,0),EndPoint=new System.Windows.Point(1,1)};
        scene.GradientStops.Add(new(start,0));
        scene.GradientStops.Add(new(middle,.56));
        scene.GradientStops.Add(new(end,1));
        scene.Freeze();
        app.Resources["ConsumerHomeBackdropBrush"]=scene;
        app.Resources["ConsumerBackdropBrush"]=scene;
        app.Resources["AppBackgroundBrush"]=new System.Windows.Media.SolidColorBrush(start);
        // Keep the glass card opaque enough for normal text contrast. The
        // seasonal accent remains most vivid on the primary action and edge.
        var glass=new System.Windows.Media.LinearGradientBrush {StartPoint=new System.Windows.Point(0,0),EndPoint=new System.Windows.Point(1,1)};
        var glassStart=light?System.Windows.Media.Color.FromArgb(215,255,255,255):System.Windows.Media.Color.FromArgb(222,start.R,start.G,start.B);
        var glassEnd=light?System.Windows.Media.Color.FromArgb(216,245,248,249):System.Windows.Media.Color.FromArgb(235,end.R,end.G,end.B);
        glass.GradientStops.Add(new(glassStart,0)); glass.GradientStops.Add(new(glassEnd,1)); glass.Freeze();
        app.Resources["ConsumerGlassBrush"]=glass;
        var edge=new System.Windows.Media.LinearGradientBrush {StartPoint=new System.Windows.Point(.12,0),EndPoint=new System.Windows.Point(.9,1)};
        edge.GradientStops.Add(new(System.Windows.Media.Color.FromArgb(light?(byte)225:(byte)145,255,255,255),0));
        edge.GradientStops.Add(new(System.Windows.Media.Color.FromArgb(light?(byte)48:(byte)25,color.R,color.G,color.B),.50));
        edge.GradientStops.Add(new(System.Windows.Media.Color.FromArgb(light?(byte)105:(byte)90,color.R,color.G,color.B),1));
        edge.Freeze();app.Resources["ConsumerEdgeBrush"]=edge;
        SetHeroGlass(app);
    }

    private static void SetHeroGlass(System.Windows.Application app)
    {
        // The hero alone gains additional transparency; dialogs retain their
        // readable, mostly opaque surfaces. High contrast stays flat.
        var normal=app.Resources["ConsumerGlassBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent;
        if(SystemParameters.HighContrast)
        {
            app.Resources["ConsumerHeroGlassBrush"]=normal;
            app.Resources["ConsumerHeroRimBrush"]=System.Windows.Media.Brushes.Transparent;
            app.Resources["ConsumerHeroSheenBrush"]=System.Windows.Media.Brushes.Transparent;
            return;
        }
        var glass=normal.CloneCurrentValue();glass.Opacity*=.91;glass.Freeze();
        app.Resources["ConsumerHeroGlassBrush"]=glass;
        bool light=app.Resources["ConsumerLightWaves"] is true;
        System.Windows.Media.LinearGradientBrush Reflect(params (byte a,double offset)[] stops)
        {
            var brush=new System.Windows.Media.LinearGradientBrush
                {StartPoint=new System.Windows.Point(.12,0),EndPoint=new System.Windows.Point(.9,1)};
            foreach(var (a,offset) in stops) brush.GradientStops.Add(new(System.Windows.Media.Color.FromArgb(a,255,255,255),offset));
            brush.Freeze();return brush;
        }
        app.Resources["ConsumerHeroRimBrush"]=Reflect((light?(byte)178:(byte)108,0),((byte)8,.44),((byte)3,.70),(light?(byte)63:(byte)45,1));
        app.Resources["ConsumerHeroSheenBrush"]=Reflect((light?(byte)54:(byte)28,0),((byte)13,.19),((byte)0,.48),((byte)0,1));
    }

    internal static string Tr(string ru, string en) => ConsumerLocale.Translate(CurrentLanguage, ru, en);

    internal static string Format(string ru, string en, params object?[] values) =>
        string.Format(Culture, Tr(ru, en), values);

    internal static IEnumerable<string> EnglishResourceText => Text.Select(x => x.En);

    private static readonly (string Key, string Ru, string En)[] Text =
    [
        ("CCaptionMinimize", "Свернуть окно", "Minimize window"),
        ("CCaptionMaximize", "Развернуть окно", "Maximize window"),
        ("CCaptionRestore", "Восстановить окно", "Restore window"),
        ("CCaptionClose", "Закрыть окно", "Close window"),
        ("CVerifyDevice", "Подтверди этот ПК", "Verify this PC"),
        ("CVerifyInstruction", "В открывшемся браузере войди в Desktop Commander, сверь код и нажми «Verify Device».", "In the browser, sign in to Desktop Commander, match the code and select Verify Device."),
        ("CVerifyWait", "Когда ПК подключится, меню откроется само.", "The menu opens automatically after this PC connects."),
        ("CVerifyTimeout", "Не удалось подтвердить подключение. Проверь браузер или повтори попытку.", "Connection could not be confirmed. Check the browser or try again."),
        ("CEnableCommander", "Включить Desktop Commander", "Start Desktop Commander"),
        ("CCommanderStarting", "Desktop Commander запускается…", "Starting Desktop Commander…"),
        ("CCommanderUnavailable", "Не удалось проверить состояние. Нажми ещё раз, чтобы повторить.", "Could not check the status. Select the button to retry."),
        ("CCommanderFailed", "Desktop Commander не запустился. Проверь доступность Node.js и повтори.", "Desktop Commander did not start. Check Node.js and try again."),
        ("CCommanderStalled", "Предыдущий запуск завис. Закрой его в установленном OpsDock и повтори.", "The previous start stalled. Close it in the installed OpsDock and try again."),
        ("CSettings", "Настройки", "Settings"),
        ("CRightClick", "Правый клик в окне или по значку в трее открывает меню.", "Right-click the window or tray icon to open the menu."),
        ("CMenuStats", "Статистика старого адаптера", "Legacy adapter statistics"),
        ("CMinimize", "Свернуть в трей", "Minimize to tray"),
        ("CQuit", "Выход", "Quit"),
        ("CGitHubLabel", "ссылка на GitHub", "link to GitHub"),
        ("CGitHubOpenFailed", "Не удалось открыть ссылку в браузере.", "Could not open the link in your browser."),
        ("CHero", "Компьютер под твоим контролем", "Your computer, under your control"),
        ("CChatGpt","Управление через ChatGPT","Control with ChatGPT"),
        ("CLocalVoice","Локальное управление","Local control"),
        ("CSemantic", "Управление без мыши", "Pointer-free control"),
        ("CShareLegacy", "Показ экрана · старый адаптер", "Screen sharing · legacy adapter"),
        ("CShow", "Показать экран", "Share screen"),
        ("CChatGptHint", "Подключи ChatGPT и управляй выбранными окнами из чата.", "Connect ChatGPT and control selected windows from the chat."),
        ("CLocalVoiceHint", "Управляй выбранными окнами локальным голосом, без подключения ChatGPT.", "Control selected windows with local voice, without ChatGPT."),
        ("CTip0", "Выбери окна для управления", "Choose windows to control"),
        ("CTip1", "Стоп завершает управление", "Stop ends computer control"),
        ("CTip2", "Мышь остаётся твоей", "Your pointer stays yours"),
        ("CTip3", "Показ экрана можно выключить", "Screen sharing is optional"),
        ("CTip4", "Голосовые команды — без клавиатуры", "Voice commands, no keyboard needed"),
        ("CTip5", "Уточняй задачу по ходу сеанса", "Clarify the task during a session"),
        ("CTip6", "Выбери ChatGPT или локальный голос", "Choose ChatGPT or local voice"),
        ("CTip7", "Настрой оформление через меню или значок в трее", "Customize appearance from the menu or tray"),
        ("CTip8", "Скажи: открой заметку и найди нужную строку", "Try: open a note and find a specific line"),
        ("CTip9", "AI может увидеть экран, только если ты включишь показ", "AI sees the screen only when you share it"),
        ("CTip10", "Выбери одно окно, чтобы остальные остались твоими", "Choose a single window to keep the others private"),
        ("CTip11", "Можно вести задачу и двигать свою мышь одновременно", "Keep using your mouse while AI works"),
        ("CShows", "Твои показы", "Your screen shares"),
        ("CCount", "Всего", "Total"),
        ("CDuration", "Время", "Time"),
        ("CLast", "Последний показ", "Last share"),
        ("CPrivacy", "Кадры и названия окон не сохраняются", "Frames and window names are not saved"),
        ("CStats", "Статистика Desktop Commander", "Desktop Commander statistics"),
        ("CPlan", "Тариф Desktop Commander", "Desktop Commander plan"),
        ("CIgnore", "Не знаю", "Not sure"),
        ("CQuota", "Открыть остаток лимита", "Check remaining quota"),
        ("COperations", "Операции на этом компьютере · по локальному журналу", "Operations on this computer · from the local history"),
        ("CAll", "За всё время", "All time"),
        ("CMonth", "За текущий месяц", "This month"),
        ("CSuccess", "Успешных", "Successful"),
        ("CFailed", "С ошибками", "Failed"),
        ("CUnknown", "Без отметки", "Unreported"),
        ("CUnknownHint", "Без отметки об исходе не означает ошибку: в журнале нет результата для этих записей.", "Unreported is not failed: the log did not record an outcome for those entries."),
        ("CTop", "Частые операции", "Most used operations"),
        ("CTopEmpty", "Операций пока нет", "No operations yet"),
        ("CFreePlanLimit", "10 000 вызовов в месяц", "10,000 calls per month"),
        ("CProPlanLimit", "Без месячного лимита", "No monthly limit"),
        ("CUsageAccount", "Личный кабинет", "Account dashboard")
    ];
}
