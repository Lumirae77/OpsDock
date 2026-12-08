using System.Globalization;
using OpsDock.Core.Activity;
using Microsoft.Data.Sqlite;

namespace OpsDock.Storage.Repositories;

public sealed class SqliteOperationRepository(SqliteConnectionFactory connectionFactory) : IOperationRepository
{
    public async Task<int> InsertBatchAsync(
        IReadOnlyCollection<OperationRecord> operations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operations);
        if (operations.Count == 0) return 0;

        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO Operations (SourceFingerprint, Timestamp, ToolName, Status, Summary, SessionId, DurationMilliseconds)
            VALUES ($fingerprint, $timestamp, $toolName, $status, $summary, $sessionId, $duration)
            ON CONFLICT(SourceFingerprint) DO NOTHING;
            """;
        var fingerprint = command.Parameters.Add("$fingerprint", SqliteType.Text);
        var timestamp = command.Parameters.Add("$timestamp", SqliteType.Text);
        var toolName = command.Parameters.Add("$toolName", SqliteType.Text);
        var status = command.Parameters.Add("$status", SqliteType.Text);
        var summary = command.Parameters.Add("$summary", SqliteType.Text);
        var sessionId = command.Parameters.Add("$sessionId", SqliteType.Text);
        var duration = command.Parameters.Add("$duration", SqliteType.Integer);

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
            inserted += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return inserted;
    }

    public async Task<OperationPage> GetPageAsync(OperationQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.PageNumber < 1) throw new ArgumentOutOfRangeException(nameof(query), "Page number must be positive.");
        if (query.PageSize is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(query), "Page size must be between 1 and 500.");
        if (query.From > query.To && query.To is not null) throw new ArgumentException("From must not be later than To.", nameof(query));

        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var (where, parameters) = BuildFilter(query);

        await using var countCommand = connection.CreateCommand();
        countCommand.CommandText = $"SELECT COUNT(*) FROM Operations {where};";
        AddParameters(countCommand, parameters);
        var total = (long)(await countCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0L);

        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT SourceFingerprint, Timestamp, ToolName, Status, Summary, SessionId, DurationMilliseconds
            FROM Operations {where}
            ORDER BY Timestamp DESC, Id DESC
            LIMIT $limit OFFSET $offset;
            """;
        AddParameters(command, parameters);
        command.Parameters.AddWithValue("$limit", query.PageSize);
        command.Parameters.AddWithValue("$offset", checked((query.PageNumber - 1) * query.PageSize));

        var items = new List<OperationRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(new OperationRecord(
                reader.GetString(0),
                DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                reader.GetString(2),
                Enum.Parse<OperationStatus>(reader.GetString(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetInt64(6)));
        }

        return new OperationPage(items, query.PageNumber, query.PageSize, total);
    }

    private static (string Where, Dictionary<string, object> Parameters) BuildFilter(OperationQuery query)
    {
        var clauses = new List<string>();
        var parameters = new Dictionary<string, object>();
        if (query.From is not null) { clauses.Add("Timestamp >= $from"); parameters["$from"] = query.From.Value.ToString("O", CultureInfo.InvariantCulture); }
        if (query.To is not null) { clauses.Add("Timestamp <= $to"); parameters["$to"] = query.To.Value.ToString("O", CultureInfo.InvariantCulture); }
        if (!string.IsNullOrWhiteSpace(query.ToolName)) { clauses.Add("ToolName = $toolName"); parameters["$toolName"] = query.ToolName; }
        if (query.Status is not null) { clauses.Add("Status = $status"); parameters["$status"] = query.Status.Value.ToString(); }
        return (clauses.Count == 0 ? string.Empty : "WHERE " + string.Join(" AND ", clauses), parameters);
    }

    private static void AddParameters(SqliteCommand command, IReadOnlyDictionary<string, object> parameters)
    {
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Key, parameter.Value);
    }
}