using OpsDock.Core.Agent;
using OpsDock.AgentBridge.PowerShell;
using OpsDock.AgentBridge.Processes;

namespace OpsDock.AgentBridge.Tests;

public sealed class AgentControllerTests
{
    [Fact]
    public async Task StartAsync_DoesNotLaunchDuplicateWhenAlreadyRunning()
    {
        var detector = new FakeAgentProcessDetector(Snapshot(AgentStatus.Running, agents: [Process(42, "node.exe")]));
        var runner = new FakePowerShellRunner();
        var controller = CreateController(detector, runner);

        var result = await controller.StartAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(AgentStatus.Running, result.Status);
        Assert.Empty(runner.Scripts);
    }

    [Fact]
    public async Task StartAsync_ConfirmsAgentRunningBeforeReportingSuccess()
    {
        var detector = new FakeAgentProcessDetector(
            Snapshot(AgentStatus.Stopped),
            Snapshot(AgentStatus.Starting, launchers: [Process(11, "cmd.exe")]),
            Snapshot(AgentStatus.Running, agents: [Process(42, "node.exe")]));
        var runner = new FakePowerShellRunner(Success());
        var controller = CreateController(detector, runner);

        var result = await controller.StartAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(AgentStatus.Running, result.Status);
        Assert.Single(runner.Scripts);
        Assert.DoesNotContain("E:\\test path\\Start-DesktopCommander-Agent.cmd", runner.Scripts[0]);
    }

    [Fact]
    public async Task StopAsync_ConfirmsAllAgentProcessesStoppedBeforeReportingSuccess()
    {
        var detector = new FakeAgentProcessDetector(
            Snapshot(AgentStatus.Running, agents: [Process(42, "node.exe")]),
            Snapshot(AgentStatus.Stopping, agents: [Process(42, "node.exe")]),
            Snapshot(AgentStatus.Stopped));
        var runner = new FakePowerShellRunner(Success());
        var controller = CreateController(detector, runner);

        var result = await controller.StopAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(AgentStatus.Stopped, result.Status);
        Assert.Contains("taskkill.exe", runner.Scripts[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RestartAsync_ReportsFailureWhenStartFailsAfterSuccessfulStop()
    {
        var detector = new FakeAgentProcessDetector(
            Snapshot(AgentStatus.Running, agents: [Process(42, "node.exe")]),
            Snapshot(AgentStatus.Stopped),
            Snapshot(AgentStatus.Stopped));
        var runner = new FakePowerShellRunner(Success(), new ProcessResult(1, string.Empty, "Launcher failed", false, TimeSpan.Zero));
        var controller = CreateController(detector, runner);

        var result = await controller.RestartAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(AgentStatus.Stopped, result.Status);
        Assert.Equal("restart_start_failed", result.ErrorCode);
        Assert.Equal(2, runner.Scripts.Count);
    }

    private static AgentController CreateController(IAgentProcessDetector detector, IPowerShellRunner runner) =>
        new(detector, runner, "E:\\test path\\Start-DesktopCommander-Agent.cmd",
            startupTimeout: TimeSpan.FromMilliseconds(100),
            shutdownTimeout: TimeSpan.FromMilliseconds(100),
            pollInterval: TimeSpan.Zero);

    private static AgentProcessInfo Process(int id, string name) => new(id, 1, name, null);

    private static AgentProcessSnapshot Snapshot(
        AgentStatus status,
        IReadOnlyList<AgentProcessInfo>? agents = null,
        IReadOnlyList<AgentProcessInfo>? launchers = null) => new(
            status,
            agents ?? [],
            launchers ?? [],
            [],
            [],
            DateTimeOffset.UtcNow,
            status == AgentStatus.Unknown ? "snapshot unavailable" : null);

    private static ProcessResult Success() => new(0, string.Empty, string.Empty, false, TimeSpan.Zero);
}