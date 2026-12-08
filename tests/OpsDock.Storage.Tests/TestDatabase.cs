using Microsoft.Data.Sqlite;

namespace OpsDock.Storage.Tests;

internal sealed class TestDatabase : IAsyncDisposable
{
    public TestDatabase()
    {
        DirectoryPath = Path.Combine(Path.GetTempPath(), $"OpsDock.Storage.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(DirectoryPath);
        DatabasePath = Path.Combine(DirectoryPath, "opsdock.db");
    }

    public string DirectoryPath { get; }

    public string DatabasePath { get; }

    public string BackupPath => Path.Combine(DirectoryPath, "backup.db");

    public OpsDock.Storage.SqliteConnectionFactory CreateFactory() => new(DatabasePath);

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(DirectoryPath))
        {
            Directory.Delete(DirectoryPath, recursive: true);
        }

        return ValueTask.CompletedTask;
    }
}