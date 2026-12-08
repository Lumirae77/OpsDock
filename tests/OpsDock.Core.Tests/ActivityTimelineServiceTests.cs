using OpsDock.Analytics;
using OpsDock.Core.Activity;

namespace OpsDock.Core.Tests;

public sealed class ActivityTimelineServiceTests
{
    [Fact]
    public async Task GetTimelineAsync_HourBucketsRespectExactBoundaryAndInclusiveEnd()
    {
        var operations = new[]
        {
            Operation("one", "2026-12-01T10:00:00Z", OperationStatus.Succeeded),
            Operation("two", "2026-12-01T10:59:59Z", OperationStatus.Failed),
            Operation("three", "2026-12-01T11:00:00Z", OperationStatus.Unknown)
        };
        var service = new ActivityTimelineService(new FakeOperationRepository(operations));

        var buckets = await service.GetTimelineAsync(
            DateTimeOffset.Parse("2026-12-01T10:00:00Z"),
            DateTimeOffset.Parse("2026-12-01T11:00:00Z"),
            TimelineGranularity.Hour);

        Assert.Equal(2, buckets.Count);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T10:00:00Z"), buckets[0].Start);
        Assert.Equal(2, buckets[0].TotalCount);
        Assert.Equal(1, buckets[0].SucceededCount);
        Assert.Equal(1, buckets[0].FailedCount);
        Assert.Equal(1, buckets[1].UnknownCount);
    }

    [Fact]
    public async Task GetTimelineAsync_DailyBucketsCrossUtcMidnightCorrectly()
    {
        var operations = new[]
        {
            Operation("before", "2026-12-01T23:59:59Z", OperationStatus.Succeeded),
            Operation("after", "2026-12-02T00:00:00Z", OperationStatus.Succeeded)
        };
        var service = new ActivityTimelineService(new FakeOperationRepository(operations));

        var buckets = await service.GetTimelineAsync(
            DateTimeOffset.Parse("2026-12-01T23:00:00Z"),
            DateTimeOffset.Parse("2026-12-02T00:30:00Z"),
            TimelineGranularity.Day);

        Assert.Equal(2, buckets.Count);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T00:00:00Z"), buckets[0].Start);
        Assert.Equal(DateTimeOffset.Parse("2026-12-02T00:00:00Z"), buckets[1].Start);
        Assert.Equal(1, buckets[0].TotalCount);
        Assert.Equal(1, buckets[1].TotalCount);
    }

    private static OperationRecord Operation(string fingerprint, string timestamp, OperationStatus status) =>
        new(fingerprint, DateTimeOffset.Parse(timestamp), "read_file", status);
}