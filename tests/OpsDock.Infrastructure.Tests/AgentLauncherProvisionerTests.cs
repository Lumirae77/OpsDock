using OpsDock.Infrastructure;

namespace OpsDock.Infrastructure.Tests;

public sealed class AgentLauncherProvisionerTests
{
    [Fact]
    public void FreshProfile_GetsBundledLauncher_AndExistingFileIsPreserved()
    {
        var root = Path.Combine(Path.GetTempPath(), "OpsDockLauncher-" + Guid.NewGuid().ToString("N"));
        var launcher = Path.Combine(root, "profile", "Start-DesktopCommander-Agent.cmd");
        try
        {
            Assert.True(AgentLauncherProvisioner.Ensure(launcher));
            var text = File.ReadAllText(launcher);
            Assert.StartsWith("@echo off", text);
            Assert.Contains("@wonderwhy-er/desktop-commander@latest remote", text);
            Assert.Contains("%~dp0RemoteAgent.log", text);
            File.WriteAllText(launcher, "custom launcher");
            Assert.False(AgentLauncherProvisioner.Ensure(launcher));
            Assert.Equal("custom launcher", File.ReadAllText(launcher));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(launcher)!));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
