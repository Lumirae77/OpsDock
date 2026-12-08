namespace OpsDock.Core.Activity;

public interface IOperationRepository
{
    Task<int> InsertBatchAsync(
        IReadOnlyCollection<OperationRecord> operations,
        CancellationToken cancellationToken = default);

    Task<OperationPage> GetPageAsync(
        OperationQuery query,
        CancellationToken cancellationToken = default);
}