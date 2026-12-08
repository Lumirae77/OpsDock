using OpsDock.AgentBridge.Upstream;
using OpsDock.Core.Activity;

namespace OpsDock.AgentBridge.Tests;

public sealed class ToolHistoryReaderTests
{
    [Fact]
    public async Task ReadNewEntriesAsync_ParsesSafeMetadataAndDiscardsArgumentsAndOutput()
    {
        await using var directory = new TestUpstreamDirectory();
        File.Copy(Fixture("tool-history.valid.jsonl"), directory.Paths.HistoryPath);

        var entries = await ReadAllAsync(new ToolHistoryReader(directory.Paths), new ImportCursor("tool-history", 0, 0, null, null));
        var operations = entries.Where(entry => entry.Operation is not null).Select(entry => entry.Operation!).ToArray();

        Assert.Equal(2, operations.Length);
        Assert.Equal("read_file", operations[0].ToolName);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T10:00:00Z"), operations[0].Timestamp);
        Assert.Equal(123, operations[0].DurationMilliseconds);
        Assert.Equal(OperationStatus.Unknown, operations[0].Status);
        Assert.Null(operations[0].Summary);
        Assert.Null(operations[0].SessionId);
    }

    [Fact]
    public async Task ReadNewEntriesAsync_SkipsMalformedMiddleLineAndContinues()
    {
        await using var directory = new TestUpstreamDirectory();
        var row1 = Row("read_file", "2026-12-01T10:00:00Z");
        var row2 = Row("write_file", "2026-12-01T10:02:00Z");
        await File.WriteAllTextAsync(directory.Paths.HistoryPath, row1 + "\n{malformed-json}\n" + row2 + "\n");

        var entries = await ReadAllAsync(new ToolHistoryReader(directory.Paths), new ImportCursor("tool-history", 0, 0, null, null));

        Assert.Equal(2, entries.Count(entry => entry.Operation is not null));
        Assert.Equal(1, entries.Count(entry => entry.IsMalformed));
    }

    [Fact]
    public async Task ReadNewEntriesAsync_DoesNotConsumePartialTrailingLine()
    {
        await using var directory = new TestUpstreamDirectory();
        var first = Row("read_file", "2026-12-01T10:00:00Z") + "\n";
        var second = Row("write_file", "2026-12-01T10:01:00Z");
        await File.WriteAllTextAsync(directory.Paths.HistoryPath, first + second[..^8]);
        var reader = new ToolHistoryReader(directory.Paths);
        var firstRead = await ReadAllAsync(reader, new ImportCursor("tool-history", 0, 0, null, null));
        var cursor = firstRead[^1].CursorAfter;

        Assert.Single(firstRead, entry => entry.Operation is not null);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(first), cursor.ByteOffset);

        await File.AppendAllTextAsync(directory.Paths.HistoryPath, second[^8..] + "\n");
        var secondRead = await ReadAllAsync(reader, cursor);
        Assert.Single(secondRead, entry => entry.Operation is not null);
        Assert.Equal("write_file", secondRead.First(entry => entry.Operation is not null).Operation!.ToolName);
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static string Row(string tool, string timestamp) =>
        $$"""{"timestamp":"{{timestamp}}","toolName":"{{tool}}","arguments":{"path":"[redacted]"},"output":{"content":[{"type":"text","text":"[redacted]"}]},"duration":25}""";

    private static async Task<List<ToolHistoryReadEntry>> ReadAllAsync(ToolHistoryReader reader, ImportCursor cursor)
    {
        var entries = new List<ToolHistoryReadEntry>();
        await foreach (var entry in reader.ReadNewEntriesAsync(cursor)) entries.Add(entry);
        return entries;
    }
}