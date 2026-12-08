using OpsDock.App.Services;
using OpsDock.App.ViewModels;
using OpsDock.Analytics;
using OpsDock.Core.Activity;
using OpsDock.Core.Agent;

namespace OpsDock.App.Tests;

public sealed class DashboardViewModelTests
{
    [Fact]
    public async Task LoadAsync_PopulatesDashboardFromRealSnapshotAndEnablesOnlyValidAgentCommand()
    {
        var service = new FakeDashboardService(Snapshot(
            AgentStatus.Stopped,
            new UsageSnapshot(120, 115, 5, 8, null, null,
                new Dictionary<string, long>(), new Dictionary<string, long>(),
                DateTimeOffset.Parse("2026-12-02T10:00:00Z"), true, false)));
        var viewModel = new DashboardViewModel(service);

        await viewModel.LoadAsync();

        Assert.Equal(AgentStatus.Stopped, viewModel.AgentStatus);
        Assert.Equal("120", viewModel.TotalOperationsText);
        Assert.Equal("115", viewModel.SuccessfulOperationsText);
        Assert.Equal("5", viewModel.FailedOperationsText);
        Assert.Equal("8", viewModel.TotalSessionsText);
        Assert.True(viewModel.StartCommand.CanExecute(null));
        Assert.False(viewModel.StopCommand.CanExecute(null));
        Assert.False(viewModel.IsLoading);
        Assert.Null(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LoadAsync_WhenUsageIsUnavailableShowsUnavailableInsteadOfInventedZeroes()
    {
        var service = new FakeDashboardService(Snapshot(AgentStatus.Unknown, null));
        var viewModel = new DashboardViewModel(service);

        await viewModel.LoadAsync();

        Assert.Equal("Недоступно", viewModel.TotalOperationsText);
        Assert.Equal("Недоступно", viewModel.SuccessfulOperationsText);
        Assert.Equal("Недоступно", viewModel.FailedOperationsText);
        Assert.Equal("Недоступно", viewModel.TotalSessionsText);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.False(viewModel.StopCommand.CanExecute(null));
    }

    [Fact]
    public async Task LoadAsync_WhenServiceFailsKeepsUnknownStatusAndExposesRecoverableError()
    {
        var service = new FakeDashboardService(exception: new IOException("database unavailable"));
        var viewModel = new DashboardViewModel(service);

        await viewModel.LoadAsync();

        Assert.Equal(AgentStatus.Unknown, viewModel.AgentStatus);
        Assert.Equal("Недоступно", viewModel.TotalOperationsText);
        Assert.Contains("database unavailable", viewModel.ErrorMessage);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task LoadAsync_WhenCalledAgainRefreshesCountersAndTimestamp()
    {
        var first = new DashboardSnapshot(
            AgentStatus.Running,
            new UsageSnapshot(10, 9, 1, 2, null, null,
                new Dictionary<string, long>(), new Dictionary<string, long>(),
                DateTimeOffset.Parse("2026-12-02T10:00:00Z"), true, false),
            [], [], [], DateTimeOffset.Parse("2026-12-02T10:00:00Z"));
        var second = new DashboardSnapshot(
            AgentStatus.Running,
            new UsageSnapshot(11, 10, 1, 2, null, null,
                new Dictionary<string, long>(), new Dictionary<string, long>(),
                DateTimeOffset.Parse("2026-12-02T10:00:03Z"), true, false),
            [], [], [], DateTimeOffset.Parse("2026-12-02T10:00:03Z"));
        var service = new FakeDashboardService(first) { NextSnapshot = second };
        var viewModel = new DashboardViewModel(service);

        await viewModel.LoadAsync();
        await viewModel.LoadAsync();

        Assert.Equal("11", viewModel.TotalOperationsText);
        Assert.Equal(DateTimeOffset.Parse("2026-12-02T10:00:03Z"), viewModel.LastUpdated);
    }

    [Fact]
    public async Task StartCommand_RefreshesStatusAfterConfirmedCommand()
    {
        var service = new FakeDashboardService(Snapshot(AgentStatus.Stopped, null))
        {
            StartResult = AgentCommandResult.Success(AgentStatus.Running)
        };
        var viewModel = new DashboardViewModel(service);
        await viewModel.LoadAsync();
        service.NextSnapshot = Snapshot(AgentStatus.Running, null);

        await viewModel.StartAsync();

        Assert.Equal(1, service.StartCalls);
        Assert.Equal(AgentStatus.Running, viewModel.AgentStatus);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.True(viewModel.StopCommand.CanExecute(null));
    }

    private static DashboardSnapshot Snapshot(AgentStatus status, UsageSnapshot? usage) =>
        new(status, usage, [], [], [], DateTimeOffset.Parse("2026-12-02T10:00:00Z"));

    private sealed class FakeDashboardService(DashboardSnapshot? snapshot = null, Exception? exception = null) : IDashboardService
    {
        public DashboardSnapshot? NextSnapshot { get; set; }
        public AgentCommandResult StartResult { get; set; } = AgentCommandResult.Success(AgentStatus.Running);
        public int StartCalls { get; private set; }

        public Task<DashboardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            if (exception is not null) throw exception;
            var result = NextSnapshot ?? snapshot ?? throw new InvalidOperationException("No snapshot configured.");
            return Task.FromResult(result);
        }

        public Task<AgentCommandResult> StartAsync(CancellationToken cancellationToken = default)
        {
            StartCalls++;
            return Task.FromResult(StartResult);
        }

        public Task<AgentCommandResult> StopAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(AgentCommandResult.Success(AgentStatus.Stopped));

        public Task<AgentCommandResult> RestartAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(AgentCommandResult.Success(AgentStatus.Running));
    }

    [Fact]
    public void NavigationService_NavigatesToKnownSectionAndRejectsUnknown()
    {
        var navigation = new NavigationService();

        navigation.NavigateTo("Аналитика");

        Assert.Equal("Аналитика", navigation.CurrentSection);
        Assert.Throws<ArgumentOutOfRangeException>(() => navigation.NavigateTo("Unknown"));
    }
}
