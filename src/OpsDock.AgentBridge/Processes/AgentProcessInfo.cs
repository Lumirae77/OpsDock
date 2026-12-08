namespace OpsDock.AgentBridge.Processes;

public sealed record AgentProcessInfo(
    int ProcessId,
    int ParentProcessId,
    string ProcessName,
    DateTimeOffset? StartedAt);

public sealed record AgentProcessSnapshot(
    OpsDock.Core.Agent.AgentStatus Status,
    IReadOnlyList<AgentProcessInfo> Agents,
    IReadOnlyList<AgentProcessInfo> Launchers,
    IReadOnlyList<AgentProcessInfo> NpxLaunchers,
    IReadOnlyList<AgentProcessInfo> PowerShellLaunchers,
    DateTimeOffset CapturedAt,
    string? ErrorMessage = null);

public interface IAgentProcessDetector
{
    Task<AgentProcessSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}