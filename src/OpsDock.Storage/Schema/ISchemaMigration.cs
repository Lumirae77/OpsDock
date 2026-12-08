using Microsoft.Data.Sqlite;

namespace OpsDock.Storage.Schema;

public interface ISchemaMigration
{
    int Version { get; }

    Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken);
}