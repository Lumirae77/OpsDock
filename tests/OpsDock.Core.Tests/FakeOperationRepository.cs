using OpsDock.Core.Activity;

namespace OpsDock.Core.Tests;

internal sealed class FakeOperationRepository(params OperationRecord[] operations) : IOperationRepository
{
    private readonly List<OperationRecord> _operations = [.. operations];

    public Task<int> InsertBatchAsync(IReadOnlyCollection<OperationRecord> items, CancellationToken cancellationToken = default) =>
        Task.FromResult(0);

    public Task<OperationPage> GetPageAsync(OperationQuery query, CancellationToken cancellationToken = default)
    {
        IEnumerable<OperationRecord> filtered = _operations;
        if (query.From is not null) filtered = filtered.Where(item => item.Timestamp >= query.From.Value);
        if (query.To is not null) filtered = filtered.Where(item => item.Timestamp <= query.To.Value);
        if (!string.IsNullOrWhiteSpace(query.ToolName)) filtered = filtered.Where(item => item.ToolName == query.ToolName);
        if (query.Status is not null) filtered = filtered.Where(item => item.Status == query.Status.Value);
        var ordered = filtered.OrderByDescending(item => item.Timestamp).ToArray();
        var page = ordered.Skip((query.PageNumber - 1) * query.PageSize).Take(query.PageSize).ToArray();
        return Task.FromResult(new OperationPage(page, query.PageNumber, query.PageSize, ordered.LongLength));
    }
}