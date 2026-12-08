using System.Globalization;
using OpsDock.Core.Diagnostics;
using Microsoft.Data.Sqlite;

namespace OpsDock.Storage.Repositories;

public sealed class SqliteDiagnosticRepository(SqliteConnectionFactory connectionFactory)
{
    public async Task InsertAsync(DiagnosticEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Message);
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Diagnostics (Timestamp, Severity, Source, Message, Code) VALUES ($timestamp, $severity, $source, $message, $code);";
        command.Parameters.AddWithValue("$timestamp", entry.Timestamp.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$severity", entry.Severity.ToString());
        command.Parameters.AddWithValue("$source", entry.Source);
        command.Parameters.AddWithValue("$message", entry.Message);
        command.Parameters.AddWithValue("$code", (object?)entry.Code ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DiagnosticEntry>> GetRecentAsync(int limit, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Timestamp, Severity, Source, Message, Code FROM Diagnostics ORDER BY Timestamp DESC, Id DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", limit);
        var entries = new List<DiagnosticEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            entries.Add(new DiagnosticEntry(
                DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture),
                Enum.Parse<DiagnosticSeverity>(reader.GetString(1)),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        return entries;
    }
}