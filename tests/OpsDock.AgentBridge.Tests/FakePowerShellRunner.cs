using OpsDock.AgentBridge.PowerShell;

namespace OpsDock.AgentBridge.Tests;

internal sealed class FakePowerShellRunner(params ProcessResult[] results) : IPowerShellRunner
{
    private readonly Queue<ProcessResult> _results = new(results);

    public List<string> Scripts { get; } = [];

    public Task<ProcessResult> RunAsync(string script, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Scripts.Add(script);
        if (_results.Count == 0) throw new InvalidOperationException("No fake process result configured.");
        return Task.FromResult(_results.Dequeue());
    }
}