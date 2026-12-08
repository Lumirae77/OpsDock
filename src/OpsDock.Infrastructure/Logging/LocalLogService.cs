using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpsDock.Infrastructure.Logging;

public enum LocalLogLevel
{
    Debug,
    Information,
    Warning,
    Error
}

public sealed class LocalLogService
{
    private static readonly Regex SensitiveProperty = new(
        "(?i)(token|password|secret|authorization|api[_-]?key|client[_-]?id|commandline|arguments|output|input|content|prompt|body|stdout|stderr)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BearerValue = new("(?i)\\bBearer\\s+[^\\s,;]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex InlineSecret = new(
        "(?i)(token|password|secret|api[_-]?key|authorization)\\s*[:=]\\s*[^\\s,;]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _directory;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public LocalLogService(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
    }

    public string GetLogPath(DateTimeOffset date) => Path.Combine(_directory, $"opsdock-{date:yyyyMMdd}.jsonl");

    public async Task WriteAsync(
        LocalLogLevel level,
        string eventName,
        IReadOnlyDictionary<string, object?>? properties = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        var safeProperties = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (properties is not null)
        {
            foreach (var item in properties)
            {
                safeProperties[item.Key] = SanitizeProperty(item.Key, item.Value);
            }
        }

        var entry = new LogEntry(DateTimeOffset.UtcNow, level, NormalizeEventName(eventName), safeProperties);
        var line = JsonSerializer.Serialize(entry) + Environment.NewLine;
        Directory.CreateDirectory(_directory);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await File.AppendAllTextAsync(GetLogPath(entry.Timestamp), line, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static object? SanitizeProperty(string name, object? value)
    {
        if (SensitiveProperty.IsMatch(name)) return "[REDACTED]";
        return value switch
        {
            null => null,
            string text => RedactInlineSecrets(text),
            bool or byte or short or int or long or float or double or decimal => value,
            DateTime or DateTimeOffset or Guid => value,
            _ => "[OMITTED]"
        };
    }

    private static string RedactInlineSecrets(string value)
    {
        var redacted = BearerValue.Replace(value, "Bearer [REDACTED]");
        return InlineSecret.Replace(redacted, "$1=[REDACTED]");
    }

    private static string NormalizeEventName(string value)
    {
        var normalized = new string(value.Take(80).Select(character =>
            char.IsLetterOrDigit(character) || character is '.' or '_' or '-' ? character : '_').ToArray());
        return string.IsNullOrWhiteSpace(normalized) ? "event" : normalized;
    }

    private sealed record LogEntry(
        DateTimeOffset Timestamp,
        LocalLogLevel Level,
        string Event,
        IReadOnlyDictionary<string, object?> Properties);
}