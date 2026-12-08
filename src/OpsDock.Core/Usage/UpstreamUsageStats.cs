namespace OpsDock.Core.Usage;

public sealed record UpstreamUsageStats(
    long? TotalToolCalls,
    long? SuccessfulCalls,
    long? FailedCalls,
    long? TotalSessions,
    long? FirstUsed,
    long? LastUsed,
    IReadOnlyDictionary<string, long> CategoryCounts,
    IReadOnlyDictionary<string, long> ToolCounts);