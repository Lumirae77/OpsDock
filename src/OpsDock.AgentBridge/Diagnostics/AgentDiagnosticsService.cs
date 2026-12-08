using System.Text.Json;
using OpsDock.AgentBridge.PowerShell;
using OpsDock.AgentBridge.Processes;
using OpsDock.AgentBridge.Upstream;

namespace OpsDock.AgentBridge.Diagnostics;

public sealed record AgentDiagnosticsReport(
    AgentProcessSnapshot ProcessSnapshot,
    bool NodeAvailable,
    bool NpxAvailable,
    bool LauncherAvailable,
    bool ConfigAvailable,
    bool HistoryAvailable,
    bool AgentLogAvailable,
    IReadOnlyList<string> Warnings,
    DateTimeOffset GeneratedAt);

public sealed class AgentDiagnosticsService(
    IAgentProcessDetector detector,
    IPowerShellRunner runner,
    CommanderPaths commanderPaths,
    string? launcherPath = null,
    string? agentLogPath = null)
{
    private readonly string _launcherPath = launcherPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopCommanderRemote", "Start-DesktopCommander-Agent.cmd");
    private readonly string _agentLogPath = agentLogPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopCommanderRemote", "RemoteAgent.log");

    public async Task<AgentDiagnosticsReport> GetReportAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await detector.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var nodeAvailable = false;
        var npxAvailable = false;
        var warnings = new List<string>();
        var runtime = await runner.RunAsync("""
            $node = Get-Command node.exe -ErrorAction SilentlyContinue
            $npx = Get-Command npx.cmd -ErrorAction SilentlyContinue
            [pscustomobject]@{ nodeAvailable = ($null -ne $node); npxAvailable = ($null -ne $npx) } | ConvertTo-Json -Compress
            """, TimeSpan.FromSeconds(8), cancellationToken).ConfigureAwait(false);

        if (runtime.Succeeded)
        {
            try
            {
                using var document = JsonDocument.Parse(runtime.StandardOutput);
                nodeAvailable = document.RootElement.GetProperty("nodeAvailable").GetBoolean();
                npxAvailable = document.RootElement.GetProperty("npxAvailable").GetBoolean();
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                warnings.Add("Runtime availability check returned invalid data.");
            }
        }
        else
        {
            warnings.Add(runtime.TimedOut ? "Runtime availability check timed out." : "Runtime availability check failed.");
        }

        var launcherAvailable = File.Exists(_launcherPath);
        var configAvailable = File.Exists(commanderPaths.ConfigPath);
        var historyAvailable = File.Exists(commanderPaths.HistoryPath);
        var agentLogAvailable = File.Exists(_agentLogPath);
        if (!launcherAvailable) warnings.Add("Desktop Commander launcher was not found.");
        if (!nodeAvailable) warnings.Add("Node.js was not found on PATH.");
        if (!npxAvailable) warnings.Add("NPX was not found on PATH.");
        if (!configAvailable) warnings.Add("Desktop Commander config file was not found.");
        if (!historyAvailable) warnings.Add("Desktop Commander tool history was not found.");
        if (snapshot.Status == OpsDock.Core.Agent.AgentStatus.Unknown) warnings.Add(snapshot.ErrorMessage ?? "Agent process state is unknown.");

        return new AgentDiagnosticsReport(snapshot, nodeAvailable, npxAvailable, launcherAvailable,
            configAvailable, historyAvailable, agentLogAvailable, warnings, DateTimeOffset.UtcNow);
    }
}