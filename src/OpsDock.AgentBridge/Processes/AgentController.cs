using System.Diagnostics;
using System.Text;
using OpsDock.AgentBridge.PowerShell;
using OpsDock.Core.Agent;

namespace OpsDock.AgentBridge.Processes;

public sealed class AgentController : IAgentController
{
    private readonly IAgentProcessDetector _detector;
    private readonly IPowerShellRunner _runner;
    private readonly string _launcherPath;
    private readonly TimeSpan _startupTimeout;
    private readonly TimeSpan _shutdownTimeout;
    private readonly TimeSpan _pollInterval;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);

    public AgentController(
        IAgentProcessDetector detector,
        IPowerShellRunner runner,
        string? launcherPath = null,
        TimeSpan? startupTimeout = null,
        TimeSpan? shutdownTimeout = null,
        TimeSpan? pollInterval = null)
    {
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _launcherPath = launcherPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DesktopCommanderRemote", "Start-DesktopCommander-Agent.cmd");
        _startupTimeout = startupTimeout ?? TimeSpan.FromSeconds(25);
        _shutdownTimeout = shutdownTimeout ?? TimeSpan.FromSeconds(12);
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
    }

    public async Task<AgentStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await _detector.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return snapshot.Status;
    }

    public async Task<AgentCommandResult> StartAsync(CancellationToken cancellationToken = default)
    {
        var before = await _detector.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (before.Status == AgentStatus.Running) return AgentCommandResult.Success(AgentStatus.Running, "Desktop Commander Remote is already running.");
        if (before.Status == AgentStatus.Starting) return AgentCommandResult.Failure(AgentStatus.Starting, "Desktop Commander Remote is already starting.", "agent_starting");
        if (before.Status == AgentStatus.Unknown) return AgentCommandResult.Failure(AgentStatus.Unknown, before.ErrorMessage ?? "Agent status could not be determined.", "agent_status_unknown");
        if (before.Status == AgentStatus.Faulted) return AgentCommandResult.Failure(AgentStatus.Faulted, before.ErrorMessage ?? "Previous launcher did not complete. Use Restart to try again.", "agent_start_stalled");

        var result = await _runner.RunAsync(BuildStartScript(_launcherPath), CommandTimeout, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return AgentCommandResult.Failure(AgentStatus.Stopped, DescribeFailure("Agent launcher could not be started", result), "agent_start_failed");
        }

        var after = await WaitForStatusAsync(AgentStatus.Running, _startupTimeout, cancellationToken).ConfigureAwait(false);
        return after.Status == AgentStatus.Running
            ? AgentCommandResult.Success(AgentStatus.Running, "Desktop Commander Remote started and was detected.")
            : AgentCommandResult.Failure(after.Status, after.ErrorMessage ?? "Agent did not reach the Running state before the startup timeout.", "agent_start_unconfirmed");
    }

    public async Task<AgentCommandResult> StopAsync(CancellationToken cancellationToken = default)
    {
        var before = await _detector.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (before.Status == AgentStatus.Stopped) return AgentCommandResult.Success(AgentStatus.Stopped, "Desktop Commander Remote is already stopped.");
        if (before.Status == AgentStatus.Unknown) return AgentCommandResult.Failure(AgentStatus.Unknown, before.ErrorMessage ?? "Agent status could not be determined.", "agent_status_unknown");

        var result = await _runner.RunAsync(BuildStopScript(), CommandTimeout, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return AgentCommandResult.Failure(before.Status, DescribeFailure("Agent stop command failed", result), "agent_stop_failed");
        }

        var after = await WaitForStatusAsync(AgentStatus.Stopped, _shutdownTimeout, cancellationToken).ConfigureAwait(false);
        return after.Status == AgentStatus.Stopped
            ? AgentCommandResult.Success(AgentStatus.Stopped, "Desktop Commander Remote stopped and was verified.")
            : AgentCommandResult.Failure(after.Status, after.ErrorMessage ?? "Agent processes remain after the shutdown timeout.", "agent_stop_unconfirmed");
    }

    public async Task<AgentCommandResult> RestartAsync(CancellationToken cancellationToken = default)
    {
        var stopped = await StopAsync(cancellationToken).ConfigureAwait(false);
        if (!stopped.IsSuccess)
        {
            return AgentCommandResult.Failure(stopped.Status, "Restart aborted because the agent could not be stopped: " + stopped.Message, "restart_stop_failed");
        }

        var started = await StartAsync(cancellationToken).ConfigureAwait(false);
        if (!started.IsSuccess)
        {
            return AgentCommandResult.Failure(started.Status, "The agent stopped, but restart did not complete: " + started.Message, "restart_start_failed");
        }

        return AgentCommandResult.Success(AgentStatus.Running, "Desktop Commander Remote restarted and was detected.");
    }

    private async Task<AgentProcessSnapshot> WaitForStatusAsync(AgentStatus expected, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            var snapshot = await _detector.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot.Status == expected || snapshot.Status is AgentStatus.Unknown or AgentStatus.Faulted) return snapshot;
            if (stopwatch.Elapsed >= timeout) return snapshot;
            await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string DescribeFailure(string message, ProcessResult result)
    {
        var detail = result.TimedOut ? "PowerShell execution timed out." : result.StandardError;
        if (string.IsNullOrWhiteSpace(detail)) detail = "Exit code: " + (result.ExitCode?.ToString() ?? "unknown");
        return message + ". " + detail.Trim();
    }

    private static string BuildStartScript(string launcherPath)
    {
        var encodedPath = Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFullPath(launcherPath)));
        return $$"""
            $ErrorActionPreference = 'Stop'
            $launcherPath = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{encodedPath}}'))
            if (-not (Test-Path -LiteralPath $launcherPath -PathType Leaf)) { throw 'Desktop Commander launcher was not found.' }
            $workingDirectory = Split-Path -Parent $launcherPath
            $process = Start-Process -FilePath $launcherPath -WorkingDirectory $workingDirectory -WindowStyle Hidden -PassThru
            [pscustomobject]@{ processId = $process.Id } | ConvertTo-Json -Compress
            """;
    }

    private static string BuildStopScript() => """
        $ErrorActionPreference = 'Stop'
        $all = @(Get-CimInstance Win32_Process -ErrorAction Stop)
        $agentPattern = '(?i)desktop-commander[\\/]+dist[\\/]+index\.js[\" ]+remote'
        $npxPattern = '(?i)npx-cli\.js[\" ]+--yes\s+@wonderwhy-er/desktop-commander@latest\s+remote'
        $targets = @($all | Where-Object {
            ($_.Name -ieq 'node.exe' -and $_.CommandLine -and ($_.CommandLine -match $agentPattern -or $_.CommandLine -match $npxPattern)) -or
            ($_.Name -ieq 'cmd.exe' -and $_.CommandLine -and $_.CommandLine -like '*Start-DesktopCommander-Agent.cmd*') -or
            ($_.Name -match '^(powershell|pwsh)\.exe$' -and $_.CommandLine -and $_.CommandLine -match '(?i)remote-windows\.ps1')
        })
        $taskkill = Join-Path $env:WINDIR 'System32\taskkill.exe'
        $failures = @()
        foreach ($target in $targets) {
            $targetPid = [int]$target.ProcessId
            $current = Get-CimInstance Win32_Process -Filter "ProcessId=$targetPid" -ErrorAction SilentlyContinue
            if (-not $current) { continue }
            $stillMatches = (
                ($current.Name -ieq 'node.exe' -and $current.CommandLine -and ($current.CommandLine -match $agentPattern -or $current.CommandLine -match $npxPattern)) -or
                ($current.Name -ieq 'cmd.exe' -and $current.CommandLine -and $current.CommandLine -like '*Start-DesktopCommander-Agent.cmd*') -or
                ($current.Name -match '^(powershell|pwsh)\.exe$' -and $current.CommandLine -and $current.CommandLine -match '(?i)remote-windows\.ps1')
            )
            if (-not $stillMatches) { continue }
            & $taskkill /PID $targetPid /T /F | Out-Null
            if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 128) { $failures += $targetPid }
        }
        if ($failures.Count -gt 0) { throw ('Could not terminate verified agent process IDs: ' + ($failures -join ', ')) }
        """;
}