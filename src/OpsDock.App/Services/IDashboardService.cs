using OpsDock.Analytics;
using OpsDock.Core.Activity;
using OpsDock.Core.Agent;

namespace OpsDock.App.Services;

public sealed record DashboardSnapshot(
    AgentStatus AgentStatus,
    UsageSnapshot? Usage,
    IReadOnlyList<OperationRecord> RecentOperations,
    IReadOnlyList<ToolUsageSummary> PopularTools,
    IReadOnlyList<TimelineBucket> Timeline,
    DateTimeOffset CapturedAt,
    ConsumerOperationStats? ConsumerStats = null);

public interface IDashboardService
{
    Task<DashboardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
    Task<AgentCommandResult> StartAsync(CancellationToken cancellationToken = default);
    Task<AgentCommandResult> StopAsync(CancellationToken cancellationToken = default);
    Task<AgentCommandResult> RestartAsync(CancellationToken cancellationToken = default);
}
