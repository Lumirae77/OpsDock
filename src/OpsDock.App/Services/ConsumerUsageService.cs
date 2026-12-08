using OpsDock.Storage;

namespace OpsDock.App.Services;

public sealed record ConsumerToolRow(string Command, long Count)
{
    public string FriendlyName => Command switch
    {
        "start_process" => ConsumerAppearance.Tr("Запуск команды", "Run command"),
        "read_process_output" => ConsumerAppearance.Tr("Чтение вывода команды", "Read command output"),
        "read_file" => ConsumerAppearance.Tr("Чтение файла или кадра", "Read file or image"),
        "write_file" => ConsumerAppearance.Tr("Запись файла", "Write file"),
        "edit_block" => ConsumerAppearance.Tr("Редактирование файла", "Edit file"),
        "list_directory" => ConsumerAppearance.Tr("Просмотр папки", "List folder"),
        "start_search" => ConsumerAppearance.Tr("Поиск файлов", "Search files"),
        "get_more_search_results" => ConsumerAppearance.Tr("Продолжение поиска", "Continue search"),
        "get_file_info" => ConsumerAppearance.Tr("Сведения о файле", "File details"),
        "get_config" => ConsumerAppearance.Tr("Чтение настроек", "Read settings"),
        "list_processes" => ConsumerAppearance.Tr("Просмотр процессов", "List processes"),
        "interact_with_process" => ConsumerAppearance.Tr("Ввод для команды", "Send command input"),
        "get_usage_stats" => ConsumerAppearance.Tr("Просмотр статистики", "View usage"),
        _ => ConsumerAppearance.Tr("Другая операция", "Other operation")
    };
    public string DisplayName => $"{FriendlyName} ({Command})";
}

public sealed record ConsumerOperationStats(long AllTotal, long AllSucceeded, long AllFailed,
    long MonthTotal, long MonthSucceeded, long MonthFailed, IReadOnlyList<ConsumerToolRow> Top)
{
    public long AllUnknown => AllTotal - AllSucceeded - AllFailed;
    public long MonthUnknown => MonthTotal - MonthSucceeded - MonthFailed;
}

public sealed class ConsumerUsageService(SqliteConnectionFactory factory)
{
    public async Task<ConsumerOperationStats> ReadAsync(DateTimeOffset captured, CancellationToken token)
    {
        var utc = captured.UtcDateTime;
        var start = new DateTime(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        await using var connection = await factory.OpenConnectionAsync(token).ConfigureAwait(false);
        long[] counts = new long[6];
        await using (var sql = connection.CreateCommand())
        {
            sql.CommandText = """
                SELECT COUNT(*), COUNT(CASE WHEN Status = 'Succeeded' THEN 1 END),
                  COUNT(CASE WHEN Status = 'Failed' THEN 1 END),
                  COUNT(CASE WHEN julianday(Timestamp) >= julianday($start) AND julianday(Timestamp) <= julianday($end) THEN 1 END),
                  COUNT(CASE WHEN julianday(Timestamp) >= julianday($start) AND julianday(Timestamp) <= julianday($end) AND Status = 'Succeeded' THEN 1 END),
                  COUNT(CASE WHEN julianday(Timestamp) >= julianday($start) AND julianday(Timestamp) <= julianday($end) AND Status = 'Failed' THEN 1 END)
                FROM Operations;
                """;
            sql.Parameters.AddWithValue("$start", start.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            sql.Parameters.AddWithValue("$end", captured.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            await using var read = await sql.ExecuteReaderAsync(token).ConfigureAwait(false);
            if (await read.ReadAsync(token).ConfigureAwait(false))
                for (int i = 0; i < counts.Length; i++) counts[i] = read.GetInt64(i);
        }
        var top = new List<ConsumerToolRow>();
        await using (var sql = connection.CreateCommand())
        {
            sql.CommandText = "SELECT ToolName, COUNT(*) AS C FROM Operations GROUP BY ToolName ORDER BY C DESC, ToolName ASC LIMIT 5;";
            await using var read = await sql.ExecuteReaderAsync(token).ConfigureAwait(false);
            while (await read.ReadAsync(token).ConfigureAwait(false))
                top.Add(new ConsumerToolRow(read.GetString(0), read.GetInt64(1)));
        }
        return new ConsumerOperationStats(counts[0], counts[1], counts[2], counts[3], counts[4], counts[5], top);
    }
}
