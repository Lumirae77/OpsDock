using Microsoft.Data.Sqlite;

namespace OpsDock.Storage.Schema;

public sealed class SchemaMigrator
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly IReadOnlyList<ISchemaMigration> _migrations;

    public SchemaMigrator(SqliteConnectionFactory connectionFactory)
        : this(connectionFactory, [new InitialSchemaMigration()])
    {
    }

    internal SchemaMigrator(SqliteConnectionFactory connectionFactory, IEnumerable<ISchemaMigration> migrations)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _migrations = migrations.OrderBy(migration => migration.Version).ToArray();
        if (_migrations.Any(migration => migration.Version <= 0)
            || _migrations.Select(migration => migration.Version).Distinct().Count() != _migrations.Count)
        {
            throw new ArgumentException("Migration versions must be unique positive integers.", nameof(migrations));
        }
    }

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var createHistory = connection.CreateCommand())
        {
            createHistory.Transaction = transaction;
            createHistory.CommandText = """
                CREATE TABLE IF NOT EXISTS SchemaMigrations (
                    Version INTEGER PRIMARY KEY,
                    AppliedAt TEXT NOT NULL
                );
                """;
            await createHistory.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var applied = new HashSet<int>();
        await using (var readHistory = connection.CreateCommand())
        {
            readHistory.Transaction = transaction;
            readHistory.CommandText = "SELECT Version FROM SchemaMigrations;";
            await using var reader = await readHistory.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                applied.Add(reader.GetInt32(0));
            }
        }

        foreach (var migration in _migrations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (applied.Contains(migration.Version))
            {
                continue;
            }

            await migration.ApplyAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            await using var record = connection.CreateCommand();
            record.Transaction = transaction;
            record.CommandText = "INSERT INTO SchemaMigrations (Version, AppliedAt) VALUES ($version, $appliedAt);";
            record.Parameters.AddWithValue("$version", migration.Version);
            record.Parameters.AddWithValue("$appliedAt", DateTimeOffset.UtcNow.ToString("O"));
            await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed class InitialSchemaMigration : ISchemaMigration
    {
        public int Version => 1;

        public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS Settings (
                    Key TEXT PRIMARY KEY NOT NULL,
                    Value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Sessions (
                    Id TEXT PRIMARY KEY NOT NULL,
                    StartedAt TEXT NOT NULL,
                    EndedAt TEXT NULL,
                    OperationCount INTEGER NOT NULL DEFAULT 0 CHECK (OperationCount >= 0)
                );

                CREATE TABLE IF NOT EXISTS Operations (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SourceFingerprint TEXT NOT NULL UNIQUE,
                    Timestamp TEXT NOT NULL,
                    ToolName TEXT NOT NULL,
                    Status TEXT NOT NULL,
                    Summary TEXT NULL,
                    SessionId TEXT NULL REFERENCES Sessions(Id) ON DELETE SET NULL,
                    DurationMilliseconds INTEGER NULL CHECK (DurationMilliseconds IS NULL OR DurationMilliseconds >= 0)
                );

                CREATE INDEX IF NOT EXISTS IX_Operations_Timestamp ON Operations(Timestamp DESC, Id DESC);
                CREATE INDEX IF NOT EXISTS IX_Operations_ToolName ON Operations(ToolName);
                CREATE INDEX IF NOT EXISTS IX_Operations_SessionId ON Operations(SessionId);

                CREATE TABLE IF NOT EXISTS ToolStatistics (
                    ToolName TEXT PRIMARY KEY NOT NULL,
                    TotalCalls INTEGER NOT NULL DEFAULT 0,
                    SuccessfulCalls INTEGER NOT NULL DEFAULT 0,
                    FailedCalls INTEGER NOT NULL DEFAULT 0,
                    LastUsedAt TEXT NULL
                );

                CREATE TABLE IF NOT EXISTS Diagnostics (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Timestamp TEXT NOT NULL,
                    Severity TEXT NOT NULL,
                    Source TEXT NOT NULL,
                    Message TEXT NOT NULL,
                    Code TEXT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_Diagnostics_Timestamp ON Diagnostics(Timestamp DESC, Id DESC);

                CREATE TABLE IF NOT EXISTS ImportCursors (
                    SourceKey TEXT PRIMARY KEY NOT NULL,
                    ByteOffset INTEGER NOT NULL DEFAULT 0 CHECK (ByteOffset >= 0),
                    FileLength INTEGER NOT NULL DEFAULT 0 CHECK (FileLength >= 0),
                    LastWriteUtc TEXT NULL,
                    FileIdentity TEXT NULL
                );
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}