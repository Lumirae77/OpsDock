using OpsDock.Analytics;
using OpsDock.Core.Activity;

namespace OpsDock.Core.Tests;

public sealed class PopularToolsServiceTests
{
    [Fact]
    public async Task GetPopularToolsAsync_UsesUpstreamCountsWithoutDoubleCountingLocalHistoryAndRanksTiesStably()
    {
        var local = Enumerable.Range(0, 5)
            .Select(index => new OperationRecord("local-" + index, DateTimeOffset.UtcNow, "read_file", OperationStatus.Unknown))
            .Append(new OperationRecord("local-6", DateTimeOffset.UtcNow, "other_tool", OperationStatus.Unknown));
        var service = new PopularToolsService(new FakeOperationRepository([.. local]));
        var upstream = new Dictionary<string, long> { ["read_file"] = 8, ["start_process"] = 8, ["edit_block"] = 2 };

        var tools = await service.GetPopularToolsAsync(upstream, limit: 3);

        Assert.Equal(new[] { "read_file", "start_process", "edit_block" }, tools.Select(tool => tool.ToolName));
        Assert.Equal(8, tools[0].CallCount);
        Assert.Equal(ToolUsageSource.UpstreamCumulative, tools[0].Source);
    }

    [Fact]
    public async Task GetPopularToolsAsync_FallsBackToLocalHistoryWhenUpstreamCountsAreUnavailable()
    {
        var operations = new[]
        {
            new OperationRecord("a", DateTimeOffset.UtcNow, "write_file", OperationStatus.Unknown),
            new OperationRecord("b", DateTimeOffset.UtcNow, "read_file", OperationStatus.Unknown),
            new OperationRecord("c", DateTimeOffset.UtcNow, "read_file", OperationStatus.Unknown)
        };
        var service = new PopularToolsService(new FakeOperationRepository(operations));

        var tools = await service.GetPopularToolsAsync(null, limit: 5);

        Assert.Equal("read_file", tools[0].ToolName);
        Assert.Equal(2, tools[0].CallCount);
        Assert.Equal(ToolUsageSource.LocalHistory, tools[0].Source);
    }
}