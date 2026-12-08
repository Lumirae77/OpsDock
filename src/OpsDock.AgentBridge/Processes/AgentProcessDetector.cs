using System.Globalization;
using System.Text.Json;
using OpsDock.AgentBridge.PowerShell;
using OpsDock.Core.Agent;

namespace OpsDock.AgentBridge.Processes;

public sealed class AgentProcessDetector(IPowerShellRunner runner) : IAgentProcessDetector
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private const string InspectionScript = """
        $ErrorActionPreference = 'Stop'
        $all = @(Get-CimInstance Win32_Process -ErrorAction Stop)
        $agentPattern = '(?i)desktop-commander[\\/]+dist[\\/]+index\.js[\" ]+remote'
        $npxPattern = '(?i)npx-cli\.js[\" ]+--yes\s+@wonderwhy-er/desktop-commander@latest\s+remote'
        $agents = @($all | Where-Object { $_.Name -ieq 'node.exe' -and $_.CommandLine -and $_.CommandLine -match $agentPattern })
        $launchers = @($all | Where-Object { $_.Name -ieq 'cmd.exe' -and $_.CommandLine -and $_.CommandLine -like '*Start-DesktopCommander-Agent.cmd*' })
        $npxLaunchers = @($all | Where-Object { $_.Name -ieq 'node.exe' -and $_.CommandLine -and $_.CommandLine -match $npxPattern })
        $powerShellLaunchers = @($all | Where-Object { $_.Name -match '^(powershell|pwsh)\.exe$' -and $_.CommandLine -and $_.CommandLine -match '(?i)remote-windows\.ps1' })
        function Convert-ProcessInfo($item) {
            $started = $null
            if ($item.CreationDate) { $started = ([datetime]$item.CreationDate).ToUniversalTime().ToString('o') }
            [pscustomobject]@{ processId = [int]$item.ProcessId; parentProcessId = [int]$item.ParentProcessId; name = [string]$item.Name; startedAt = $started }
        }
        $payload = [pscustomobject]@{
            agents = @($agents | ForEach-Object { Convert-ProcessInfo $_ })
            launchers = @($launchers | ForEach-Object { Convert-ProcessInfo $_ })
            npxLaunchers = @($npxLaunchers | ForEach-Object { Convert-ProcessInfo $_ })
            powerShellLaunchers = @($powerShellLaunchers | ForEach-Object { Convert-ProcessInfo $_ })
        }
        $payload | ConvertTo-Json -Compress -Depth 4
        """;

    public async Task<AgentProcessSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        ProcessResult result;
        try
        {
            result = await runner.RunAsync(InspectionScript, DefaultTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Unknown(exception.Message);
        }

        if (!result.Succeeded)
        {
            var detail = result.TimedOut ? "PowerShell process inspection timed out." : result.StandardError;
            return Unknown(string.IsNullOrWhiteSpace(detail) ? "PowerShell process inspection failed." : detail.Trim());
        }

        try
        {
            using var document = JsonDocument.Parse(result.StandardOutput);
            var root = document.RootElement;
            var agents = ReadProcesses(root, "agents");
            var launchers = ReadProcesses(root, "launchers");
            var npx = ReadProcesses(root, "npxLaunchers");
            var powerShell = ReadProcesses(root, "powerShellLaunchers");
            var status = agents.Count > 0
                ? AgentStatus.Running
                : launchers.Count + npx.Count + powerShell.Count > 0
                    ? AgentStatus.Starting
                    : AgentStatus.Stopped;
            var now = DateTimeOffset.UtcNow;
            var launcherStarts = launchers.Concat(npx).Concat(powerShell).Select(item => item.StartedAt).ToArray();
            if (status == AgentStatus.Starting && launcherStarts.Length > 0 &&
                launcherStarts.All(start => start.HasValue && now - start.Value > TimeSpan.FromMinutes(3)))
            {
                return new AgentProcessSnapshot(AgentStatus.Faulted, agents, launchers, npx, powerShell, now,
                    "Desktop Commander did not start within three minutes. Check the launcher log.");
            }
            return new AgentProcessSnapshot(status, agents, launchers, npx, powerShell, now);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return Unknown("PowerShell process inspection returned invalid data: " + exception.Message);
        }
    }

    private static List<AgentProcessInfo> ReadProcesses(JsonElement root, string propertyName)
    {
        var processes = new List<AgentProcessInfo>();
        if (!root.TryGetProperty(propertyName, out var array) || array.ValueKind != JsonValueKind.Array) return processes;
        foreach (var item in array.EnumerateArray())
        {
            var processId = item.GetProperty("processId").GetInt32();
            var parentId = item.GetProperty("parentProcessId").GetInt32();
            var name = item.GetProperty("name").GetString() ?? string.Empty;
            DateTimeOffset? startedAt = null;
            if (item.TryGetProperty("startedAt", out var started) && started.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(started.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            {
                startedAt = parsed;
            }

            processes.Add(new AgentProcessInfo(processId, parentId, name, startedAt));
        }

        return processes;
    }

    private static AgentProcessSnapshot Unknown(string message) => new(
        AgentStatus.Unknown, [], [], [], [], DateTimeOffset.UtcNow, message);
}