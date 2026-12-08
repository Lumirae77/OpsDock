using System.Globalization;
using System.IO;
using System.Text;

namespace OpsDock.App.Services;

internal static class ConsumerLocale
{
    internal static readonly (string Code, string Name, string Culture)[] Languages =
    [
        ("ru", "Русский", "ru-RU"), ("en", "English", "en-US"),
        ("es", "Español", "es-ES"), ("de", "Deutsch", "de-DE"),
        ("fr", "Français", "fr-FR"), ("pt-BR", "Português (Brasil)", "pt-BR"),
        ("zh-CN", "简体中文", "zh-CN")
    ];

    private static readonly Lazy<Dictionary<string, string[]>> Catalog = new(ReadCatalog);

    internal static string Normalize(string? language) =>
        Languages.FirstOrDefault(x => string.Equals(x.Code, language, StringComparison.OrdinalIgnoreCase)).Code ?? "ru";

    internal static CultureInfo CultureFor(string language) =>
        CultureInfo.GetCultureInfo(Languages.First(x => x.Code == Normalize(language)).Culture);

    internal static string Translate(string language, string ru, string en)
    {
        int index = Array.FindIndex(Languages, x => x.Code == Normalize(language));
        if (index == 0) return ru;
        if (index == 1) return en;
        return Catalog.Value.TryGetValue(Key(en), out var row) ? row[index - 2] : en;
    }

    private static string Key(string value) =>
        value.Trim().Replace('—', '-').Replace('–', '-').Replace('·', '-').Replace("…", "...");

    private static Dictionary<string, string[]> ReadCatalog()
    {
        using var resource = typeof(ConsumerLocale).Assembly.GetManifestResourceStream("OpsDock.App.ConsumerLocalization.tsv")
            ?? throw new InvalidOperationException("The OpsDock translation catalog is missing.");
        using var reader = new StreamReader(resource, Encoding.UTF8, true);
        var catalog = new Dictionary<string, string[]>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cells = line.Split('\t');
            if (cells.Length != 6 || cells.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("A translation catalog row is incomplete.");
            catalog.Add(Key(cells[0]), cells[1..]);
        }
        return catalog;
    }

    internal static IReadOnlyCollection<string> TranslatedKeys => Catalog.Value.Keys;
    internal static bool HasTranslation(string english) => Catalog.Value.ContainsKey(Key(english));
}