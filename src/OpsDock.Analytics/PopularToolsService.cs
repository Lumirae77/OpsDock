using OpsDock.Core.Activity;

namespace OpsDock.Analytics;

public enum ToolUsageSource
{
    UpstreamCumulative,
    LocalHistory
}

public sealed record ToolUsageSummary(string ToolName, long CallCount, ToolUsageSource Source);

public sealed class PopularToolsService(IOperationRepository repository)
{
    private const int PageSize = 500;

    public async Task<IReadOnlyList<ToolUsageSummary>> GetPopularToolsAsync(
        IReadOnlyDictionary<string, long>? upstreamToolCounts,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));

        if (upstreamToolCounts is { Count: > 0 })
        {
            return Rank(upstreamToolCounts
                .Where(item => !string.IsNullOrWhiteSpace(item.Key) && item.Value > 0)
                .Select(item => new ToolUsageSummary(item.Key, item.Value, ToolUsageSource.UpstreamCumulative)), limit);
        }

        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        var pageNumber = 1;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await repository.GetPageAsync(new OperationQuery(pageNumber, PageSize), cancellationToken).ConfigureAwait(false);
            foreach (var operation in page.Items)
            {
                counts.TryGetValue(operation.ToolName, out var count);
                counts[operation.ToolName] = count + 1;
            }

            if (page.Items.Count < PageSize || (long)pageNumber * PageSize >= page.TotalCount) break;
            pageNumber++;
        }

        return Rank(counts.Select(item => new ToolUsageSummary(item.Key, item.Value, ToolUsageSource.LocalHistory)), limit);
    }

    private static IReadOnlyList<ToolUsageSummary> Rank(IEnumerable<ToolUsageSummary> tools, int limit) =>
        tools.OrderByDescending(tool => tool.CallCount)
            .ThenBy(tool => tool.ToolName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(tool => tool.ToolName, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
}