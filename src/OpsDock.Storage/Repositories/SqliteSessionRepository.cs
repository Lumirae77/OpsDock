using System.Globalization;
using OpsDock.Core.Activity;
using Microsoft.Data.Sqlite;

namespace OpsDock.Storage.Repositories;

public sealed class SqliteSessionRepository(SqliteConnectionFactory connectionFactory)
{
    public async Task UpsertAsync(SessionRecord session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Id);
        if (session.OperationCount < 0) throw new ArgumentOutOfRangeException(nameof(session), "Operation count cannot be negative.");

        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Sessions (Id, StartedAt, EndedAt, OperationCount)
            VALUES ($id, $startedAt, $endedAt, $operationCount)
            ON CONFLICT(Id) DO UPDATE SET StartedAt = excluded.StartedAt, EndedAt = excluded.EndedAt, OperationCount = excluded.OperationCount;
            """;
        command.Parameters.AddWithValue("$id", session.Id);
        command.Parameters.AddWithValue("$startedAt", session.StartedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$endedAt", (object?)session.EndedAt?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        command.Parameters.AddWithValue("$operationCount", session.OperationCount);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<SessionRecord?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, StartedAt, EndedAt, OperationCount FROM Sessions WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        return new SessionRecord(
            reader.GetString(0),
            DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
            reader.IsDBNull(2) ? null : DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
            reader.GetInt32(3));
    }
}