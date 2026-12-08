namespace OpsDock.Core.Activity;

public interface IImportStore
{
    Task<ImportCursor?> GetCursorAsync(string sourceKey, CancellationToken cancellationToken = default);

    Task<int> CommitImportAsync(
        IReadOnlyCollection<OperationRecord> operations,
        ImportCursor cursor,
        CancellationToken cancellationToken = default);
}