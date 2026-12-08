using Microsoft.Data.Sqlite;

namespace OpsDock.Storage.Backup;

public sealed class SqliteBackupService(SqliteConnectionFactory connectionFactory)
{
    public async Task CreateBackupAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var fullDestinationPath = Path.GetFullPath(destinationPath);
        if (string.Equals(fullDestinationPath, connectionFactory.DatabasePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Backup destination must differ from the source database.", nameof(destinationPath));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(fullDestinationPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        await using var source = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = fullDestinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private
        };
        await using var destination = new SqliteConnection(builder.ToString());
        await destination.OpenAsync(cancellationToken).ConfigureAwait(false);
        source.BackupDatabase(destination);
        cancellationToken.ThrowIfCancellationRequested();
    }
}