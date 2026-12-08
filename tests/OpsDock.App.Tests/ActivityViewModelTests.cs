using OpsDock.App.ViewModels;
using OpsDock.Core.Activity;

namespace OpsDock.App.Tests;

public sealed class ActivityViewModelTests
{
    [Fact]
    public async Task LoadAsync_AppliesToolStatusAndDateFiltersToRepository()
    {
        var repository = new FakeOperationRepository();
        var viewModel = new ActivityViewModel(repository)
        {
            ToolFilter = "ReadFile",
            StatusFilter = "Неизвестно",
            FromDate = new DateTime(2026, 12, 1),
            ToDate = new DateTime(2026, 12, 2)
        };

        await viewModel.LoadAsync();

        Assert.NotNull(repository.LastQuery);
        Assert.Equal("ReadFile", repository.LastQuery.ToolName);
        Assert.Equal(OperationStatus.Unknown, repository.LastQuery.Status);
        Assert.NotNull(repository.LastQuery.From);
        Assert.NotNull(repository.LastQuery.To);
        Assert.Empty(viewModel.Operations);
        Assert.Equal(60, viewModel.TotalCount);
    }

    [Fact]
    public async Task LoadAsync_InvalidDateRangeShowsErrorWithoutQueryingRepository()
    {
        var repository = new FakeOperationRepository();
        var viewModel = new ActivityViewModel(repository)
        {
            FromDate = new DateTime(2026, 12, 3),
            ToDate = new DateTime(2026, 12, 1)
        };

        await viewModel.LoadAsync();

        Assert.Null(repository.LastQuery);
        Assert.Contains("Начальная дата", viewModel.ErrorMessage);
    }

    private sealed class FakeOperationRepository : IOperationRepository
    {
        public OperationQuery? LastQuery { get; private set; }

        public Task<int> InsertBatchAsync(IReadOnlyCollection<OperationRecord> operations, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<OperationPage> GetPageAsync(OperationQuery query, CancellationToken cancellationToken = default)
        {
            LastQuery = query;
            return Task.FromResult(new OperationPage([], query.PageNumber, query.PageSize, 60));
        }
    }
}
