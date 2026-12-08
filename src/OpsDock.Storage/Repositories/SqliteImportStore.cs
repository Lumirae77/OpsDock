using System.Globalization;
using OpsDock.Core.Activity;
using Microsoft.Data.Sqlite;

namespace OpsDock.Storage.Repositories;

public sealed class SqliteImportStore(SqliteConnectionFactory connectionFactory) : IImportStore
{
    public async Task<ImportCursor?> GetCursorAsync(string sourceKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ByteOffset, FileLength, LastWriteUtc, FileIdentity FROM ImportCursors WHERE SourceKey = $sourceKey;";
        command.Parameters.AddWithValue("$sourceKey", sourceKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        return new ImportCursor(
            sourceKey,
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.IsDBNull(2) ? null : DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
            reader.IsDBNull(3) ? null : reader.GetString(3));
    }

    public async Task<int> CommitImportAsync(
        IReadOnlyCollection<OperationRecord> operations,
        ImportCursor cursor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentException.ThrowIfNullOrWhiteSpace(cursor.SourceKey);
        if (cursor.ByteOffset < 0 || cursor.FileLength < 0 || cursor.ByteOffset > cursor.FileLength)
        {
            throw new ArgumentOutOfRangeException(nameof(cursor), "Import cursor offsets must be non-negative and no greater than the file length.");
        }

        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var operationCommand = connection.CreateCommand();
        operationCommand.Transaction = transaction;
        operationCommand.CommandText = """
            INSERT INTO Operations (SourceFingerprint, Timestamp, ToolName, Status, Summary, SessionId, DurationMilliseconds)
            VALUES ($fingerprint, $timestamp, $toolName, $status, $summary, $sessionId, $duration)
            ON CONFLICT(SourceFingerprint) DO NOTHING;
            """;
        var fingerprint = operationCommand.Parameters.Add("$fingerprint", SqliteType.Text);
        var timestamp = operationCommand.Parameters.Add("$timestamp", SqliteType.Text);
        var toolName = operationCommand.Parameters.Add("$toolName", SqliteType.Text);
        var status = operationCommand.Parameters.Add("$status", SqliteType.Text);
        var summary = operationCommand.Parameters.Add("$summary", SqliteType.Text);
        var sessionId = operationCommand.Parameters.Add("$sessionId", SqliteType.Text);
        var duration = operationCommand.Parameters.Add("$duration", SqliteType.Integer);

        var inserted = 0;
        foreach (var operation in operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            fingerprint.Value = operation.SourceFingerprint;
            timestamp.Value = operation.Timestamp.ToString("O", CultureInfo.InvariantCulture);
            toolName.Value = operation.ToolName;
            status.Value = operation.Status.ToString();
            summary.Value = (object?)operation.Summary ?? DBNull.Value;
            sessionId.Value = (object?)operation.SessionId ?? DBNull.Value;
            duration.Value = (object?)operation.DurationMilliseconds ?? DBNull.Value;
            inserted += await operationCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var cursorCommand = connection.CreateCommand();
        cursorCommand.Transaction = transaction;
        cursorCommand.CommandText = """
            INSERT INTO ImportCursors (SourceKey, ByteOffset, FileLength, LastWriteUtc, FileIdentity)
            VALUES ($sourceKey, $byteOffset, $fileLength, $lastWriteUtc, $fileIdentity)
            ON CONFLICT(SourceKey) DO UPDATE SET
                ByteOffset = excluded.ByteOffset,
                FileLength = excluded.FileLength,
                LastWriteUtc = excluded.LastWriteUtc,
                FileIdentity = excluded.FileIdentity;
            """;
        cursorCommand.Parameters.AddWithValue("$sourceKey", cursor.SourceKey);
        cursorCommand.Parameters.AddWithValue("$byteOffset", cursor.ByteOffset);
        cursorCommand.Parameters.AddWithValue("$fileLength", cursor.FileLength);
        cursorCommand.Parameters.AddWithValue("$lastWriteUtc", (object?)cursor.LastWriteUtc?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        cursorCommand.Parameters.AddWithValue("$fileIdentity", (object?)cursor.FileIdentity ?? DBNull.Value);
        await cursorCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return inserted;
    }
}