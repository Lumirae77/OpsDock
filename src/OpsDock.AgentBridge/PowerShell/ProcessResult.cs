namespace OpsDock.AgentBridge.PowerShell;

public sealed record ProcessResult(
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    TimeSpan Duration)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;
}

public interface IPowerShellRunner
{
    Task<ProcessResult> RunAsync(string script, TimeSpan timeout, CancellationToken cancellationToken = default);
}