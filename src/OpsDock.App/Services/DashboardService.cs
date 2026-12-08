using OpsDock.AgentBridge.Upstream;
using OpsDock.Analytics;
using OpsDock.Core.Activity;
using OpsDock.Core.Agent;

namespace OpsDock.App.Services;

public sealed class DashboardService(
    IAgentController agentController,
    CommanderConfigReader configReader,
    ToolHistoryImporter historyImporter,
    UsageAggregator usageAggregator,
    IOperationRepository operationRepository,
    PopularToolsService popularToolsService,
    ActivityTimelineService timelineService,
    ConsumerUsageService? consumerUsage = null) : IDashboardService
{
    private UsageSnapshot? _previousUsage;

    public async Task<DashboardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await historyImporter.ImportAsync(cancellationToken).ConfigureAwait(false);
        var capturedAt = DateTimeOffset.UtcNow;
        var agentStatus = await agentController.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        var config = await configReader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var usage = usageAggregator.Reconcile(config.UsageStats, _previousUsage, capturedAt);
        if (usage.IsAvailable) _previousUsage = usage;

        var recentPage = await operationRepository.GetPageAsync(
            new OperationQuery(PageNumber: 1, PageSize: 8), cancellationToken).ConfigureAwait(false);
        var popularTools = await popularToolsService.GetPopularToolsAsync(
            usage.IsAvailable ? usage.ToolCounts : null, limit: 5, cancellationToken).ConfigureAwait(false);
        var firstDayUtc = new DateTimeOffset(capturedAt.UtcDateTime.Date.AddDays(-6), TimeSpan.Zero);
        var timeline = await timelineService.GetTimelineAsync(
            firstDayUtc, capturedAt, TimelineGranularity.Day, cancellationToken).ConfigureAwait(false);

        var local = ConsumerBuild.Enabled && consumerUsage is not null
            ? await consumerUsage.ReadAsync(capturedAt, cancellationToken).ConfigureAwait(false) : null;
        return new DashboardSnapshot(agentStatus, usage.IsAvailable ? usage : null,
            recentPage.Items, popularTools, timeline, capturedAt, local);
    }

    public Task<AgentCommandResult> StartAsync(CancellationToken cancellationToken = default) =>
        agentController.StartAsync(cancellationToken);

    public Task<AgentCommandResult> StopAsync(CancellationToken cancellationToken = default) =>
        agentController.StopAsync(cancellationToken);

    public Task<AgentCommandResult> RestartAsync(CancellationToken cancellationToken = default) =>
        agentController.RestartAsync(cancellationToken);
}
