using OpsDock.Core.Usage;

namespace OpsDock.Analytics;

public sealed record UsageSnapshot(
    long? TotalToolCalls,
    long? SuccessfulCalls,
    long? FailedCalls,
    long? TotalSessions,
    long? FirstUsed,
    long? LastUsed,
    IReadOnlyDictionary<string, long> CategoryCounts,
    IReadOnlyDictionary<string, long> ToolCounts,
    DateTimeOffset CapturedAt,
    bool IsAvailable,
    bool CounterResetDetected);

public sealed class UsageAggregator
{
    public UsageSnapshot Reconcile(
        UpstreamUsageStats? current,
        UsageSnapshot? previous = null,
        DateTimeOffset? capturedAt = null)
    {
        var now = capturedAt ?? DateTimeOffset.UtcNow;
        if (current is null)
        {
            return previous is null
                ? new UsageSnapshot(null, null, null, null, null, null,
                    new Dictionary<string, long>(), new Dictionary<string, long>(), now, false, false)
                : previous with { CapturedAt = now, IsAvailable = false, CounterResetDetected = false };
        }

        var reset = previous is not null && (
            Decreased(current.TotalToolCalls, previous.TotalToolCalls)
            || Decreased(current.SuccessfulCalls, previous.SuccessfulCalls)
            || Decreased(current.FailedCalls, previous.FailedCalls)
            || Decreased(current.TotalSessions, previous.TotalSessions)
            || HasDictionaryReset(current.CategoryCounts, previous.CategoryCounts)
            || HasDictionaryReset(current.ToolCounts, previous.ToolCounts));

        return new UsageSnapshot(
            PreferNonNegative(current.TotalToolCalls, previous?.TotalToolCalls),
            PreferNonNegative(current.SuccessfulCalls, previous?.SuccessfulCalls),
            PreferNonNegative(current.FailedCalls, previous?.FailedCalls),
            PreferNonNegative(current.TotalSessions, previous?.TotalSessions),
            current.FirstUsed ?? previous?.FirstUsed,
            current.LastUsed ?? previous?.LastUsed,
            Merge(previous?.CategoryCounts, current.CategoryCounts),
            Merge(previous?.ToolCounts, current.ToolCounts),
            now,
            true,
            reset);
    }

    private static long? PreferNonNegative(long? current, long? previous) => current is >= 0 ? current : previous;
    private static bool Decreased(long? current, long? previous) =>
        current is >= 0 && previous is >= 0 && current.Value < previous.Value;

    private static bool HasDictionaryReset(
        IReadOnlyDictionary<string, long> current,
        IReadOnlyDictionary<string, long> previous) =>
        current.Any(item => previous.TryGetValue(item.Key, out var oldValue) && item.Value < oldValue);

    private static IReadOnlyDictionary<string, long> Merge(
        IReadOnlyDictionary<string, long>? previous,
        IReadOnlyDictionary<string, long> current)
    {
        var result = previous is null
            ? new Dictionary<string, long>(StringComparer.Ordinal)
            : new Dictionary<string, long>(previous, StringComparer.Ordinal);
        foreach (var item in current)
        {
            if (item.Value >= 0) result[item.Key] = item.Value;
        }

        return result;
    }
}