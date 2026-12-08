using OpsDock.Core.Activity;
using OpsDock.Core.Diagnostics;
using OpsDock.Core.Settings;
using OpsDock.Storage.Repositories;
using OpsDock.Storage.Schema;

namespace OpsDock.Storage.Tests;

public sealed class RepositoryTests
{
    [Fact]
    public async Task Operations_InsertBatchIsIdempotentAndPaginationIsStable()
    {
        await using var database = new TestDatabase();
        var factory = database.CreateFactory();
        await new SchemaMigrator(factory).MigrateAsync();
        var repository = new SqliteOperationRepository(factory);
        var first = new OperationRecord("fp-1", DateTimeOffset.Parse("2026-12-01T10:00:00Z"), "ReadFile", OperationStatus.Succeeded);
        var second = new OperationRecord("fp-2", DateTimeOffset.Parse("2026-12-01T11:00:00Z"), "WriteFile", OperationStatus.Failed);

        Assert.Equal(2, await repository.InsertBatchAsync(new[] { first, second }));
        Assert.Equal(0, await repository.InsertBatchAsync(new[] { first }));

        var page1 = await repository.GetPageAsync(new OperationQuery(PageNumber: 1, PageSize: 1));
        var page2 = await repository.GetPageAsync(new OperationQuery(PageNumber: 2, PageSize: 1));

        Assert.Equal(2, page1.TotalCount);
        Assert.Single(page1.Items);
        Assert.Single(page2.Items);
        Assert.Equal("WriteFile", page1.Items[0].ToolName);
        Assert.Equal("ReadFile", page2.Items[0].ToolName);
    }

    [Fact]
    public async Task Settings_RoundTripPreservesAllValues()
    {
        await using var database = new TestDatabase();
        var factory = database.CreateFactory();
        await new SchemaMigrator(factory).MigrateAsync();
        var repository = new SqliteSettingsRepository(factory);
        var expected = new AppSettings(ThemeMode.Dark, "#A855F7", true, false, 1280, 820, true);

        await repository.SaveAsync(expected);
        var actual = await repository.GetAsync();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task SessionsAndDiagnostics_CanBePersistedAndReadBack()
    {
        await using var database = new TestDatabase();
        var factory = database.CreateFactory();
        await new SchemaMigrator(factory).MigrateAsync();
        var sessions = new SqliteSessionRepository(factory);
        var diagnostics = new SqliteDiagnosticRepository(factory);
        var session = new SessionRecord("session-1", DateTimeOffset.Parse("2026-12-01T10:00:00Z"), null, 3);
        var diagnostic = new DiagnosticEntry(DateTimeOffset.Parse("2026-12-01T10:05:00Z"), DiagnosticSeverity.Warning, "AgentBridge", "Agent config unavailable", "config_missing");

        await sessions.UpsertAsync(session);
        await diagnostics.InsertAsync(diagnostic);

        Assert.Equal(session, await sessions.GetAsync("session-1"));
        Assert.Equal(diagnostic, Assert.Single(await diagnostics.GetRecentAsync(10)));
    }

    [Fact]
    public async Task Settings_MigrationMarkersAreIdempotentAndDoNotReplaceAppSettings()
    {
        await using var database = new TestDatabase();
        var factory = database.CreateFactory();
        await new SchemaMigrator(factory).MigrateAsync();
        var repository = new SqliteSettingsRepository(factory);
        const string marker = "legacy-settings-json-v1";
        var expected = new AppSettings(ThemeMode.Light, "#AABBCC", WindowWidth: 1200, WindowHeight: 800);

        Assert.False(await repository.HasSavedSettingsAsync());
        Assert.False(await repository.HasMigrationMarkerAsync(marker));

        await repository.SaveAsync(expected);
        await repository.MarkMigrationCompleteAsync(marker);
        await repository.MarkMigrationCompleteAsync(marker);

        Assert.True(await repository.HasSavedSettingsAsync());
        Assert.True(await repository.HasMigrationMarkerAsync(marker));
        Assert.Equal(expected, await repository.GetAsync());
    }
}