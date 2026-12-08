using OpsDock.Core.Settings;
using OpsDock.Storage.Backup;
using OpsDock.Storage.Repositories;
using OpsDock.Storage.Schema;

namespace OpsDock.Storage.Tests;

public sealed class SqliteBackupServiceTests
{
    [Fact]
    public async Task CreateBackupAsync_ProducesDatabaseThatCanBeReopened()
    {
        await using var database = new TestDatabase();
        var sourceFactory = database.CreateFactory();
        await new SchemaMigrator(sourceFactory).MigrateAsync();
        var settings = new SqliteSettingsRepository(sourceFactory);
        var expected = new AppSettings(ThemeMode.Light, "#0EA5E9", false, true, 1200, 800);
        await settings.SaveAsync(expected);

        await new SqliteBackupService(sourceFactory).CreateBackupAsync(database.BackupPath);

        var backupFactory = new OpsDock.Storage.SqliteConnectionFactory(database.BackupPath);
        var restored = await new SqliteSettingsRepository(backupFactory).GetAsync();
        Assert.Equal(expected, restored);
    }
}