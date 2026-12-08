using OpsDock.AgentBridge.Processes;

namespace OpsDock.AgentBridge.Tests;

internal sealed class FakeAgentProcessDetector(params AgentProcessSnapshot[] snapshots) : IAgentProcessDetector
{
    private readonly Queue<AgentProcessSnapshot> _snapshots = new(snapshots);
    private AgentProcessSnapshot? _last;

    public Task<AgentProcessSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_snapshots.Count > 0) _last = _snapshots.Dequeue();
        return Task.FromResult(_last ?? throw new InvalidOperationException("No fake process snapshot configured."));
    }
}