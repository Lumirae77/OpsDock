using System.Text.Json;
using OpsDock.Core.Usage;

namespace OpsDock.AgentBridge.Upstream;

public sealed class CommanderConfigReader(CommanderPaths paths)
{
    private static readonly string[] CategoryKeys =
    [
        "filesystemOperations",
        "terminalOperations",
        "editOperations",
        "searchOperations",
        "configOperations",
        "processOperations"
    ];

    public async Task<CommanderConfigReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var stream = new FileStream(paths.ConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new CommanderConfigReadResult(false, null, "config_invalid");
            }
            if (!document.RootElement.TryGetProperty("usageStats", out var statsElement)
                || statsElement.ValueKind != JsonValueKind.Object)
            {
                return new CommanderConfigReadResult(true, null);
            }

            var categories = ReadNumericProperties(statsElement, CategoryKeys);
            var toolCounts = statsElement.TryGetProperty("toolCounts", out var toolsElement)
                ? ReadAllNumericProperties(toolsElement)
                : new Dictionary<string, long>(StringComparer.Ordinal);

            var stats = new UpstreamUsageStats(
                ReadInt64(statsElement, "totalToolCalls"),
                ReadInt64(statsElement, "successfulCalls"),
                ReadInt64(statsElement, "failedCalls"),
                ReadInt64(statsElement, "totalSessions"),
                ReadInt64(statsElement, "firstUsed"),
                ReadInt64(statsElement, "lastUsed"),
                categories,
                toolCounts);
            return new CommanderConfigReadResult(true, stats);
        }
        catch (FileNotFoundException)
        {
            return new CommanderConfigReadResult(false, null, "config_missing");
        }
        catch (DirectoryNotFoundException)
        {
            return new CommanderConfigReadResult(false, null, "config_missing");
        }
        catch (JsonException)
        {
            return new CommanderConfigReadResult(false, null, "config_invalid");
        }
        catch (UnauthorizedAccessException)
        {
            return new CommanderConfigReadResult(false, null, "config_unreadable");
        }
        catch (IOException)
        {
            return new CommanderConfigReadResult(false, null, "config_unreadable");
        }
    }

    private static long? ReadInt64(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.TryGetInt64(out var number)
            ? number
            : null;
    }

    private static Dictionary<string, long> ReadNumericProperties(JsonElement element, IEnumerable<string> names)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (ReadInt64(element, name) is { } value) result[name] = value;
        }

        return result;
    }

    private static Dictionary<string, long> ReadAllNumericProperties(JsonElement element)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object) return result;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.TryGetInt64(out var value)) result[property.Name] = value;
        }

        return result;
    }
}