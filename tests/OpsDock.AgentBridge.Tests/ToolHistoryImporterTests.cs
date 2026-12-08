using OpsDock.AgentBridge.Upstream;
using OpsDock.Storage;
using OpsDock.Storage.Schema;
using OpsDock.Storage.Repositories;

namespace OpsDock.AgentBridge.Tests;

public sealed class ToolHistoryImporterTests
{
    [Fact]
    public async Task ImportAsync_IsIdempotentAcrossRepeatedRuns()
    {
        await using var directory = new TestUpstreamDirectory();
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "tool-history.valid.jsonl"), directory.Paths.HistoryPath);
        var factory = new SqliteConnectionFactory(Path.Combine(directory.UserProfilePath, "opsdock.db"));
        await new SchemaMigrator(factory).MigrateAsync();
        var store = new SqliteImportStore(factory);
        var importer = new ToolHistoryImporter(new ToolHistoryReader(directory.Paths), store);

        var first = await importer.ImportAsync();
        var second = await importer.ImportAsync();

        Assert.Equal(2, first.Imported);
        Assert.Equal(0, first.Malformed);
        Assert.Equal(0, second.Imported);
        Assert.Equal(0, second.Malformed);
        var page = await new SqliteOperationRepository(factory).GetPageAsync(new OpsDock.Core.Activity.OperationQuery(PageSize: 10));
        Assert.Equal(2, page.TotalCount);
    }

    [Fact]
    public async Task ImportAsync_DetectsTruncationAndImportsReplacementFile()
    {
        await using var directory = new TestUpstreamDirectory();
        var original = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "tool-history.valid.jsonl"));
        await File.WriteAllTextAsync(directory.Paths.HistoryPath, original + original + original);
        var factory = new SqliteConnectionFactory(Path.Combine(directory.UserProfilePath, "opsdock.db"));
        await new SchemaMigrator(factory).MigrateAsync();
        var importer = new ToolHistoryImporter(new ToolHistoryReader(directory.Paths), new SqliteImportStore(factory));
        var first = await importer.ImportAsync();
        await File.WriteAllTextAsync(directory.Paths.HistoryPath, "{\"timestamp\":\"2026-12-02T10:00:00Z\",\"toolName\":\"replacement\",\"arguments\":{},\"output\":{\"content\":[]},\"duration\":1}\n");

        var second = await importer.ImportAsync();

        Assert.Equal(6, first.Imported);
        Assert.Equal(1, second.Imported);
    }
}