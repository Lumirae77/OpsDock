using OpsDock.Core.Activity;

namespace OpsDock.AgentBridge.Upstream;

public sealed record ImportResult(
    int LinesRead,
    int Imported,
    int Duplicates,
    int Malformed,
    long CursorOffset);

public sealed class ToolHistoryImporter(ToolHistoryReader reader, IImportStore store)
{
    public async Task<ImportResult> ImportAsync(CancellationToken cancellationToken = default)
    {
        var cursor = await store.GetCursorAsync(ToolHistoryReader.SourceKey, cancellationToken).ConfigureAwait(false)
            ?? new ImportCursor(ToolHistoryReader.SourceKey, 0, 0, null, null);
        var operations = new List<OperationRecord>();
        var linesRead = 0;
        var malformed = 0;
        ImportCursor? finalCursor = null;

        await foreach (var entry in reader.ReadNewEntriesAsync(cursor, cancellationToken).ConfigureAwait(false))
        {
            finalCursor = entry.CursorAfter;
            if (entry.IsCheckpointOnly) continue;
            linesRead++;
            if (entry.IsMalformed) malformed++;
            if (entry.Operation is not null) operations.Add(entry.Operation);
        }

        if (finalCursor is null)
        {
            return new ImportResult(0, 0, 0, 0, cursor.ByteOffset);
        }

        var inserted = await store.CommitImportAsync(operations, finalCursor, cancellationToken).ConfigureAwait(false);
        return new ImportResult(linesRead, inserted, operations.Count - inserted, malformed, finalCursor.ByteOffset);
    }
}