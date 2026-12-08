using OpsDock.AgentBridge.Diagnostics;
using OpsDock.AgentBridge.PowerShell;
using OpsDock.AgentBridge.Processes;

namespace OpsDock.AgentBridge.Tests;

public sealed class AgentDiagnosticsServiceTests
{
    [Fact]
    public async Task GetReportAsync_ReturnsAvailabilityFlagsWithoutExposingProcessCommandLines()
    {
        await using var directory = new TestUpstreamDirectory();
        await File.WriteAllTextAsync(directory.Paths.ConfigPath, "{}");
        await File.WriteAllTextAsync(directory.Paths.HistoryPath, string.Empty);
        var launcher = Path.Combine(directory.UserProfilePath, "Start-DesktopCommander-Agent.cmd");
        var log = Path.Combine(directory.UserProfilePath, "RemoteAgent.log");
        await File.WriteAllTextAsync(launcher, "@echo off");
        await File.WriteAllTextAsync(log, "sanitized log fixture");
        const string runtime = """{"nodeAvailable":true,"npxAvailable":true}""";
        var detector = new FakeAgentProcessDetector(new AgentProcessSnapshot(OpsDock.Core.Agent.AgentStatus.Stopped, [], [], [], [], DateTimeOffset.UtcNow));
        var runner = new FakePowerShellRunner(new ProcessResult(0, runtime, string.Empty, false, TimeSpan.Zero));
        var service = new AgentDiagnosticsService(detector, runner, directory.Paths, launcher, log);

        var report = await service.GetReportAsync();

        Assert.Equal(OpsDock.Core.Agent.AgentStatus.Stopped, report.ProcessSnapshot.Status);
        Assert.True(report.NodeAvailable);
        Assert.True(report.NpxAvailable);
        Assert.True(report.LauncherAvailable);
        Assert.True(report.ConfigAvailable);
        Assert.True(report.HistoryAvailable);
        Assert.True(report.AgentLogAvailable);
        Assert.Empty(report.Warnings);
        Assert.DoesNotContain("CommandLine", string.Join(' ', report.Warnings), StringComparison.OrdinalIgnoreCase);
    }
}