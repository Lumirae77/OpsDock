using OpsDock.Storage.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace OpsDock.Storage.Tests;

public sealed class SchemaMigratorTests
{
    [Fact]
    public async Task FirstRun_CreatesEveryRequiredTable()
    {
        await using var database = new TestDatabase();
        var factory = database.CreateFactory();
        await new SchemaMigrator(factory).MigrateAsync();

        await using var connection = await factory.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;";
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));

        Assert.Contains("SchemaMigrations", names);
        Assert.Contains("Settings", names);
        Assert.Contains("Sessions", names);
        Assert.Contains("Operations", names);
        Assert.Contains("ToolStatistics", names);
        Assert.Contains("Diagnostics", names);
        Assert.Contains("ImportCursors", names);
    }

    [Fact]
    public async Task MigrateAsync_CanRunRepeatedlyWithoutDuplicatingMigrationHistory()
    {
        await using var database = new TestDatabase();
        var factory = database.CreateFactory();
        var migrator = new SchemaMigrator(factory);
        await migrator.MigrateAsync();
        await migrator.MigrateAsync();

        await using var connection = await factory.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM SchemaMigrations;";
        var count = (long)(await command.ExecuteScalarAsync())!;

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ResolvingMigratorThroughDependencyInjection_AppliesInitialSchema()
    {
        await using var database = new TestDatabase();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddSingleton(database.CreateFactory());
        services.AddSingleton<SchemaMigrator>();
        using var provider = services.BuildServiceProvider();

        await provider.GetRequiredService<SchemaMigrator>().MigrateAsync();

        await using var connection = await database.CreateFactory().OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Operations';";
        var tableCount = (long)(await command.ExecuteScalarAsync())!;
        Assert.Equal(1, tableCount);
    }
}