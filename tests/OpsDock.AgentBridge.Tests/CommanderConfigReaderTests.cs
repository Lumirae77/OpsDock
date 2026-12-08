using OpsDock.AgentBridge.Upstream;

namespace OpsDock.AgentBridge.Tests;

public sealed class CommanderConfigReaderTests
{
    [Fact]
    public async Task ReadAsync_ExtractsOnlyUsageStatistics()
    {
        await using var directory = new TestUpstreamDirectory();
        File.Copy(Fixture("config.valid.json"), directory.Paths.ConfigPath);

        var result = await new CommanderConfigReader(directory.Paths).ReadAsync();

        Assert.True(result.IsAvailable);
        Assert.NotNull(result.UsageStats);
        Assert.Equal(17, result.UsageStats.TotalToolCalls);
        Assert.Equal(15, result.UsageStats.SuccessfulCalls);
        Assert.Equal(2, result.UsageStats.FailedCalls);
        Assert.Equal(3, result.UsageStats.TotalSessions);
        Assert.Equal(8, result.UsageStats.ToolCounts["read_file"]);
        Assert.Equal(5, result.UsageStats.CategoryCounts["terminalOperations"]);
    }

    [Fact]
    public async Task ReadAsync_MissingFileReturnsUnavailableWithoutInventingZeroes()
    {
        await using var directory = new TestUpstreamDirectory();

        var result = await new CommanderConfigReader(directory.Paths).ReadAsync();

        Assert.False(result.IsAvailable);
        Assert.Null(result.UsageStats);
        Assert.Equal("config_missing", result.ErrorCode);
    }

    [Fact]
    public async Task ReadAsync_MalformedJsonReturnsUnavailable()
    {
        await using var directory = new TestUpstreamDirectory();
        Directory.CreateDirectory(Path.GetDirectoryName(directory.Paths.ConfigPath)!);
        await File.WriteAllTextAsync(directory.Paths.ConfigPath, "{not-json");

        var result = await new CommanderConfigReader(directory.Paths).ReadAsync();

        Assert.False(result.IsAvailable);
        Assert.Null(result.UsageStats);
        Assert.Equal("config_invalid", result.ErrorCode);
    }


    [Fact]
    public async Task ReadAsync_NonObjectRootReturnsUnavailableInsteadOfThrowing()
    {
        await using var directory = new TestUpstreamDirectory();
        await File.WriteAllTextAsync(directory.Paths.ConfigPath, "[]");

        var result = await new CommanderConfigReader(directory.Paths).ReadAsync();

        Assert.False(result.IsAvailable);
        Assert.Null(result.UsageStats);
        Assert.Equal("config_invalid", result.ErrorCode);
    }
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
}