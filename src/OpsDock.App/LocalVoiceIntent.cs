using System.Globalization;
using System.Text.RegularExpressions;

namespace OpsDock.App;

internal enum LocalVoiceCommand { Observe, Select, Invoke, Toggle, Expand, Collapse, ScrollUp, ScrollDown, SetText, Stop, Repeat, Unknown }
internal sealed record LocalVoiceIntent(LocalVoiceCommand Kind, int? Index = null, string? Text = null);

internal static partial class LocalVoiceParser
{
    private static readonly Dictionary<string, LocalVoiceCommand> Commands = new(StringComparer.Ordinal)
    {
        ["стоп"]=LocalVoiceCommand.Stop, ["остановись"]=LocalVoiceCommand.Stop, ["stop"]=LocalVoiceCommand.Stop,
        ["список"]=LocalVoiceCommand.Observe, ["что доступно"]=LocalVoiceCommand.Observe, ["покажи элементы"]=LocalVoiceCommand.Observe, ["observe"]=LocalVoiceCommand.Observe,
        ["выбери"]=LocalVoiceCommand.Select, ["select"]=LocalVoiceCommand.Select,
        ["нажми"]=LocalVoiceCommand.Invoke, ["нажать"]=LocalVoiceCommand.Invoke, ["invoke"]=LocalVoiceCommand.Invoke, ["click"]=LocalVoiceCommand.Invoke,
        ["переключи"]=LocalVoiceCommand.Toggle, ["toggle"]=LocalVoiceCommand.Toggle,
        ["раскрой"]=LocalVoiceCommand.Expand, ["expand"]=LocalVoiceCommand.Expand,
        ["сверни"]=LocalVoiceCommand.Collapse, ["collapse"]=LocalVoiceCommand.Collapse,
        ["прокрути вверх"]=LocalVoiceCommand.ScrollUp, ["scroll up"]=LocalVoiceCommand.ScrollUp,
        ["прокрути вниз"]=LocalVoiceCommand.ScrollDown, ["scroll down"]=LocalVoiceCommand.ScrollDown,
        ["повтори"]=LocalVoiceCommand.Repeat, ["repeat"]=LocalVoiceCommand.Repeat
    };
    private static readonly Dictionary<string,int> Numbers = new(StringComparer.Ordinal)
    {
        ["один"]=1,["одна"]=1,["первый"]=1,["два"]=2,["две"]=2,["три"]=3,["четыре"]=4,["пять"]=5,["шесть"]=6,["семь"]=7,["восемь"]=8,["девять"]=9,["десять"]=10
    };
    private static LocalVoiceIntent Unknown() => new(LocalVoiceCommand.Unknown);

    internal static LocalVoiceIntent Parse(string? utterance)
    {
        if(string.IsNullOrWhiteSpace(utterance) || utterance.Length > 1024 || utterance.Any(c=>char.IsControl(c) || char.GetUnicodeCategory(c)==UnicodeCategory.Format)) return Unknown();
        string original = utterance.Trim().TrimEnd('.', '!', '?', ',');
        // Dictation is a single explicit command directed at the currently selected field.
        var text = TextCommand().Match(original);
        if(text.Success)
        {
            var value = text.Groups[1].Value.Trim();
            return value.Length is > 0 and <= 240 ? new(LocalVoiceCommand.SetText, Text:value) : Unknown();
        }
        var normalized = Spaces().Replace(original.ToLowerInvariant().Replace('ё','е'), " ");
        if(Commands.TryGetValue(normalized, out var direct)) return new(direct);
        var match=Indexed().Match(normalized);
        if(!match.Success || !Commands.TryGetValue(match.Groups[1].Value, out var command) ||
           command is not (LocalVoiceCommand.Select or LocalVoiceCommand.Invoke or LocalVoiceCommand.Toggle or LocalVoiceCommand.Expand or LocalVoiceCommand.Collapse)) return Unknown();
        var number=match.Groups[2].Value;
        if(!int.TryParse(number,NumberStyles.None,CultureInfo.InvariantCulture,out int index) && !Numbers.TryGetValue(number,out index)) return Unknown();
        return index is >=1 and <=99 ? new(command,index) : Unknown();
    }

    [GeneratedRegex(@"^(?:введи|напечатай|type)\s+(.+)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex TextCommand();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"^(.+?)\s+(?:элемент\s+)?([0-9]{1,2}|[а-я]+)$",RegexOptions.CultureInvariant)]
    private static partial Regex Indexed();
}
