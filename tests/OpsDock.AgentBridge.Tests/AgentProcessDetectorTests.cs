using OpsDock.Core.Agent;
using OpsDock.AgentBridge.PowerShell;
using OpsDock.AgentBridge.Processes;

namespace OpsDock.AgentBridge.Tests;

public sealed class AgentProcessDetectorTests
{
    [Fact]
    public async Task GetSnapshotAsync_RecognizesKnownAgentAndLauncherIdentities()
    {
        const string json = """{"agents":[{"processId":42,"parentProcessId":7,"name":"node.exe","startedAt":null}],"launchers":[],"npxLaunchers":[],"powerShellLaunchers":[]}""";
        var runner = new FakePowerShellRunner(new ProcessResult(0, json, string.Empty, false, TimeSpan.Zero));
        var detector = new AgentProcessDetector(runner);

        var snapshot = await detector.GetSnapshotAsync();

        Assert.Equal(AgentStatus.Running, snapshot.Status);
        Assert.Equal(42, Assert.Single(snapshot.Agents).ProcessId);
        Assert.Contains("desktop-commander", runner.Scripts[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("remote-windows", runner.Scripts[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetSnapshotAsync_ReturnsStartingWhenOnlyLauncherExists()
    {
        const string json = """{"agents":[],"launchers":[{"processId":11,"parentProcessId":1,"name":"cmd.exe","startedAt":null}],"npxLaunchers":[],"powerShellLaunchers":[]}""";
        var detector = new AgentProcessDetector(new FakePowerShellRunner(new ProcessResult(0, json, string.Empty, false, TimeSpan.Zero)));

        var snapshot = await detector.GetSnapshotAsync();

        Assert.Equal(AgentStatus.Starting, snapshot.Status);
        Assert.Single(snapshot.Launchers);
    }

    [Fact]
    public async Task GetSnapshotAsync_ReturnsUnknownWhenPowerShellFails()
    {
        var detector = new AgentProcessDetector(new FakePowerShellRunner(new ProcessResult(1, string.Empty, "Access denied", false, TimeSpan.Zero)));

        var snapshot = await detector.GetSnapshotAsync();

        Assert.Equal(AgentStatus.Unknown, snapshot.Status);
        Assert.Contains("Access denied", snapshot.ErrorMessage);
    }

    [Fact]
    public async Task GetSnapshotAsync_ReturnsFaultedForStaleLauncher()
    {
        const string json = """{"agents":[],"launchers":[{"processId":11,"parentProcessId":1,"name":"cmd.exe","startedAt":"2020-01-01T00:00:00Z"}],"npxLaunchers":[],"powerShellLaunchers":[]}""";
        var detector = new AgentProcessDetector(new FakePowerShellRunner(new ProcessResult(0, json, string.Empty, false, TimeSpan.Zero)));
        var snapshot = await detector.GetSnapshotAsync();
        Assert.Equal(AgentStatus.Faulted, snapshot.Status);
        Assert.Single(snapshot.Launchers);
        Assert.Contains("launcher log", snapshot.ErrorMessage);
    }

}