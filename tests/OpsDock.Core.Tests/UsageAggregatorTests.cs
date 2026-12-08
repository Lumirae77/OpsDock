using OpsDock.Core.Usage;
using OpsDock.Analytics;

namespace OpsDock.Core.Tests;

public sealed class UsageAggregatorTests
{
    [Fact]
    public void Reconcile_UsesUpstreamCumulativeCountersAsAuthoritativeValues()
    {
        var stats = new UpstreamUsageStats(100, 92, 8, 12, 1764500000, 1764586400,
            new Dictionary<string, long> { ["filesystemOperations"] = 40 },
            new Dictionary<string, long> { ["read_file"] = 60 });

        var snapshot = new UsageAggregator().Reconcile(stats);

        Assert.Equal(100, snapshot.TotalToolCalls);
        Assert.Equal(92, snapshot.SuccessfulCalls);
        Assert.Equal(8, snapshot.FailedCalls);
        Assert.Equal(12, snapshot.TotalSessions);
        Assert.Equal(60, snapshot.ToolCounts["read_file"]);
        Assert.False(snapshot.CounterResetDetected);
        Assert.True(snapshot.IsAvailable);
    }

    [Fact]
    public void Reconcile_PreservesPreviousValuesWhenUpstreamFieldsAreAbsent()
    {
        var previous = new UsageSnapshot(100, 92, 8, 12, 1764500000, 1764586400,
            new Dictionary<string, long> { ["filesystemOperations"] = 40 },
            new Dictionary<string, long> { ["read_file"] = 60 }, DateTimeOffset.UtcNow, true, false);
        var stats = new UpstreamUsageStats(null, null, null, null, null, null,
            new Dictionary<string, long>(), new Dictionary<string, long>());

        var snapshot = new UsageAggregator().Reconcile(stats, previous);

        Assert.Equal(100, snapshot.TotalToolCalls);
        Assert.Equal(92, snapshot.SuccessfulCalls);
        Assert.Equal(60, snapshot.ToolCounts["read_file"]);
        Assert.Equal(40, snapshot.CategoryCounts["filesystemOperations"]);
        Assert.True(snapshot.IsAvailable);
    }

    [Fact]
    public void Reconcile_DetectsCounterResetAndAcceptsNewLowerValues()
    {
        var previous = new UsageSnapshot(100, 92, 8, 12, null, null,
            new Dictionary<string, long>(), new Dictionary<string, long>(), DateTimeOffset.UtcNow, true, false);
        var stats = new UpstreamUsageStats(5, 4, 1, 1, null, null,
            new Dictionary<string, long>(), new Dictionary<string, long>());

        var snapshot = new UsageAggregator().Reconcile(stats, previous);

        Assert.Equal(5, snapshot.TotalToolCalls);
        Assert.Equal(4, snapshot.SuccessfulCalls);
        Assert.True(snapshot.CounterResetDetected);
    }

    [Fact]
    public void Reconcile_MissingStatsWithoutPreviousSnapshotDoesNotInventZeroes()
    {
        var snapshot = new UsageAggregator().Reconcile(null);

        Assert.False(snapshot.IsAvailable);
        Assert.Null(snapshot.TotalToolCalls);
        Assert.Null(snapshot.SuccessfulCalls);
        Assert.Empty(snapshot.ToolCounts);
    }

    [Fact]
    public void Reconcile_IgnoresNegativeCumulativeValuesInsteadOfReplacingValidCounters()
    {
        var previous = new UsageSnapshot(20, 18, 2, 4, null, null,
            new Dictionary<string, long>(), new Dictionary<string, long>(), DateTimeOffset.UtcNow, true, false);
        var stats = new UpstreamUsageStats(-1, -1, -1, -1, null, null,
            new Dictionary<string, long>(), new Dictionary<string, long>());

        var snapshot = new UsageAggregator().Reconcile(stats, previous);

        Assert.Equal(20, snapshot.TotalToolCalls);
        Assert.Equal(18, snapshot.SuccessfulCalls);
        Assert.Equal(2, snapshot.FailedCalls);
        Assert.False(snapshot.CounterResetDetected);
    }
}