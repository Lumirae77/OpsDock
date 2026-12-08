using System.IO;
using System.Text.Json;
using System.Windows;
using ThemeMode = OpsDock.Core.Settings.ThemeMode;
using OpsDock.Infrastructure;
using OpsDock.Infrastructure.Windows;

namespace OpsDock.App.Services;

internal sealed record ConsumerAppearance(string Language, string Theme, string Accent, bool LiveBackground = true, bool OptimizedCapture = true)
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
        NormalizeAccent(Accent), LiveBackground, OptimizedCapture);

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
        var mode = Theme switch { "light" => ThemeMode.Light, "dark" => ThemeMode.Dark, _ => ThemeMode.System };
        themes.Apply(app, mode, Accent == "system" ? "#38BDF8" : Accent, Accent == "system");
        CurrentLanguage = ConsumerLocale.Normalize(Language);
        app.Resources["ConsumerLanguage"] = System.Windows.Markup.XmlLanguage.GetLanguage(Culture.IetfLanguageTag);
        foreach (var (key, ru, en) in Text)
            app.Resources[key] = Tr(ru, en);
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
        ("CMenuStats", "Статистика", "Statistics"),
        ("CMinimize", "Свернуть в трей", "Minimize to tray"),
        ("CQuit", "Выход", "Quit"),
        ("CGitHubLabel", "ссылка на GitHub", "link to GitHub"),
        ("CGitHubOpenFailed", "Не удалось открыть ссылку в браузере.", "Could not open the link in your browser."),
        ("CHero", "Покажи ассистенту нужное окно", "Share a window with your assistant"),
        ("CShow", "Показать экран", "Share screen"),
        ("COnly", "Только выбранный источник. Управление не включается.", "Only the selected window is shared. Control stays off."),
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
