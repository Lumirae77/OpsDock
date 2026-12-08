using OpsDock.App.Services;
using OpsDock.Core.Activity;
using OpsDock.Storage;
using OpsDock.Storage.Repositories;
using OpsDock.Storage.Schema;

public sealed class ConsumerUsageServiceTests
{
    [Fact]
    public async Task MonthUsesUtcBoundariesAndSeparatesStatuses()
    {
        var folder = Path.Combine(Path.GetTempPath(), "opsdock-usage-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var factory = new SqliteConnectionFactory(Path.Combine(folder, "usage.db"));
            await new SchemaMigrator(factory).MigrateAsync();
            var repository = new SqliteOperationRepository(factory);
            await repository.InsertBatchAsync([
                new("previous", DateTimeOffset.Parse("2026-12-01T01:00:00+03:00"), "read_file", OperationStatus.Succeeded),
                new("first", DateTimeOffset.Parse("2026-11-30T20:01:00-04:00"), "read_file", OperationStatus.Succeeded),
                new("failed", DateTimeOffset.Parse("2026-12-06T09:00:00+00:00"), "start_process", OperationStatus.Failed),
                new("unknown", DateTimeOffset.Parse("2026-12-06T11:00:00+00:00"), "read_file", OperationStatus.Unknown)
            ]);
            var stats = await new ConsumerUsageService(factory).ReadAsync(DateTimeOffset.Parse("2026-12-07T18:00:00Z"), CancellationToken.None);
            Assert.Equal((4L, 2L, 1L), (stats.AllTotal, stats.AllSucceeded, stats.AllFailed));
            Assert.Equal((3L, 1L, 1L), (stats.MonthTotal, stats.MonthSucceeded, stats.MonthFailed));
            Assert.Equal("Чтение файла или кадра (read_file)", stats.Top[0].DisplayName);
            Assert.Equal(3, stats.Top[0].Count);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }
}
