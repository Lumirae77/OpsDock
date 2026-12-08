using OpsDock.AgentBridge.Processes;

namespace OpsDock.AgentBridge.Tests;

public sealed class CommanderStartupLogTests
{
    private const string Marker = "==== [now] Remote agent launcher started ====\n";

    [Theory]
    [InlineData("[19:33:04] \u2705 Desktop Commander Remote is connected")]
    [InlineData("[19:33:04] \u2705 Device ready (device 01234567-89ab-cdef-0123-456789abcdef)")]
    public void LiveCliTimestampedReadyRequiresCurrentLaunch(string line)
    {
        Assert.Equal(CommanderStartupPhase.Ready, CommanderStartupLog.Parse(Marker + line).Phase);
        Assert.Equal(CommanderStartupPhase.Waiting, CommanderStartupLog.Parse(line + "\n" + Marker).Phase);
        Assert.Equal(CommanderStartupPhase.Waiting, CommanderStartupLog.Parse(Marker + "[19:33:04] waiting for Device ready:").Phase);
    }

    [Fact]
    public void StartsOnlyAfterCurrentLauncherMarker()
    {
        Assert.Equal(CommanderStartupPhase.Waiting,
            CommanderStartupLog.Parse("Desktop Commander Remote is connected\n" + Marker).Phase);
    }

    [Fact]
    public void BrowserCodeIsNarrowlyRecognized()
    {
        var result = CommanderStartupLog.Parse(Marker + """
              1. Verify this device in your browser:
                 https://example.invalid/anything
              2. Make sure the code matches:
                 AB12-CD34
              - Waiting for authorization...
            """);
        Assert.Equal(CommanderStartupPhase.NeedsBrowser, result.Phase);
        Assert.Equal("AB12-CD34", result.PairingCode);
    }

    [Fact]
    public void DeviceVerifiedAndUnreachableAreNotReady()
    {
        var result = CommanderStartupLog.Parse(Marker + """
              1. Verify this device in your browser:
              2. Make sure the code matches:
                 AB12-CD34
            Device verified
            Device registered, but NOT reachable
            Retrying in the background; commands start working once you see "Device ready".
            """);
        Assert.Equal(CommanderStartupPhase.NeedsBrowser, result.Phase);
    }

    [Fact]
    public void ReadinessAndExitClearCode()
    {
        var started = Marker + "1. Verify this device in your browser:\n2. Make sure the code matches:\nAB12-CD34\n";
        var ready = CommanderStartupLog.Parse(started + "✅: Device ready:\n");
        Assert.Equal(CommanderStartupPhase.Ready, ready.Phase);
        Assert.Null(ready.PairingCode);
        var stopped = CommanderStartupLog.Parse(started + "==== Remote launcher exited with code 1 ====\n");
        Assert.Equal(CommanderStartupPhase.Exited, stopped.Phase);
        Assert.Null(stopped.PairingCode);
    }

    [Fact]
    public void ReaderIgnoresOldLaunch()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, Marker + "✅: Device ready:\n");
            var log = new CommanderStartupLog(path);
            Assert.Equal(CommanderStartupPhase.Waiting, log.Read().Phase);
            File.AppendAllText(path, Marker + "1. Verify this device in your browser:\n");
            Assert.Equal(CommanderStartupPhase.NeedsBrowser, log.Read().Phase);
        }
        finally { File.Delete(path); }
    }
}