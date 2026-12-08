using OpsDock.Core.Activity;

namespace OpsDock.Analytics;

public enum TimelineGranularity
{
    Hour,
    Day,
    Week
}

public sealed record TimelineBucket(
    DateTimeOffset Start,
    DateTimeOffset End,
    long TotalCount,
    long SucceededCount,
    long FailedCount,
    long UnknownCount);

public sealed class ActivityTimelineService(IOperationRepository repository)
{
    private const int PageSize = 500;
    private const int MaximumBuckets = 10_000;

    public async Task<IReadOnlyList<TimelineBucket>> GetTimelineAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        TimelineGranularity granularity,
        CancellationToken cancellationToken = default)
    {
        if (from > to) throw new ArgumentException("The start of the timeline must not be later than its end.", nameof(from));
        if (!Enum.IsDefined(granularity)) throw new ArgumentOutOfRangeException(nameof(granularity));

        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var firstBucket = Floor(fromUtc, granularity);
        var lastBucket = Floor(toUtc, granularity);
        var buckets = new SortedDictionary<DateTimeOffset, MutableBucket>();
        for (var start = firstBucket; start <= lastBucket; start = Next(start, granularity))
        {
            if (buckets.Count >= MaximumBuckets) throw new ArgumentOutOfRangeException(nameof(to), "Timeline range exceeds the supported bucket limit.");
            buckets.Add(start, new MutableBucket(start, Next(start, granularity)));
        }

        var pageNumber = 1;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await repository.GetPageAsync(
                new OperationQuery(pageNumber, PageSize, fromUtc, toUtc), cancellationToken).ConfigureAwait(false);
            foreach (var operation in page.Items)
            {
                var key = Floor(operation.Timestamp.ToUniversalTime(), granularity);
                if (!buckets.TryGetValue(key, out var bucket)) continue;
                bucket.TotalCount++;
                switch (operation.Status)
                {
                    case OperationStatus.Succeeded: bucket.SucceededCount++; break;
                    case OperationStatus.Failed: bucket.FailedCount++; break;
                    default: bucket.UnknownCount++; break;
                }
            }

            if (page.Items.Count < PageSize || (long)pageNumber * PageSize >= page.TotalCount) break;
            pageNumber++;
        }

        return buckets.Values.Select(bucket => new TimelineBucket(
            bucket.Start, bucket.End, bucket.TotalCount, bucket.SucceededCount, bucket.FailedCount, bucket.UnknownCount)).ToArray();
    }

    private static DateTimeOffset Floor(DateTimeOffset value, TimelineGranularity granularity)
    {
        var utc = value.UtcDateTime;
        return granularity switch
        {
            TimelineGranularity.Hour => new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero),
            TimelineGranularity.Day => new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero),
            TimelineGranularity.Week => new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero)
                .AddDays(-(((int)utc.DayOfWeek + 6) % 7)),
            _ => throw new ArgumentOutOfRangeException(nameof(granularity))
        };
    }

    private static DateTimeOffset Next(DateTimeOffset value, TimelineGranularity granularity) => granularity switch
    {
        TimelineGranularity.Hour => value.AddHours(1),
        TimelineGranularity.Day => value.AddDays(1),
        TimelineGranularity.Week => value.AddDays(7),
        _ => throw new ArgumentOutOfRangeException(nameof(granularity))
    };

    private sealed class MutableBucket(DateTimeOffset start, DateTimeOffset end)
    {
        public DateTimeOffset Start { get; } = start;
        public DateTimeOffset End { get; } = end;
        public long TotalCount { get; set; }
        public long SucceededCount { get; set; }
        public long FailedCount { get; set; }
        public long UnknownCount { get; set; }
    }
}