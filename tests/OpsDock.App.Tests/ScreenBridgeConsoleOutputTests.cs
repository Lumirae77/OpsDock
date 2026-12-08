using System.IO;
using System.Text;
using OpsDock.App;

namespace OpsDock.App.Tests;

public sealed class ScreenBridgeConsoleOutputTests
{
    [Fact]
    public void BrowserAndReadyRequireTrustedStatusLines()
    {
        Assert.Equal(ScreenBridgeConsoleEvent.AwaitingBrowser,
            ScreenBridgeConsoleOutput.Classify("[00:40:00]   1. Verify this device in your browser:"));
        Assert.Equal(ScreenBridgeConsoleEvent.BrowserOpenFailed,
            ScreenBridgeConsoleOutput.Classify("[00:40:00]   - Could not open browser automatically."));
        Assert.Equal(ScreenBridgeConsoleEvent.Ready,
            ScreenBridgeConsoleOutput.Classify("[00:40:01] \u2705 Device ready:"));
        Assert.Equal(ScreenBridgeConsoleEvent.Ready,
            ScreenBridgeConsoleOutput.Classify("Desktop Commander Remote is connected"));
        Assert.Equal(ScreenBridgeConsoleEvent.Unrecognized,
            ScreenBridgeConsoleOutput.Classify("Device registered, but NOT reachable - no command can arrive yet:"));
        Assert.Equal(ScreenBridgeConsoleEvent.Unrecognized,
            ScreenBridgeConsoleOutput.Classify("Existing process reused."));
        Assert.Equal(ScreenBridgeConsoleEvent.Unrecognized,
            ScreenBridgeConsoleOutput.Classify("Untrusted note: Please complete authentication:"));
    }

    [Fact]
    public async Task DrainReportsOnlyRecognizedStatusesAndSeparatesPairingCodeFromConsole()
    {
        const string privateUrl = "https://example.test/verification?code=SYNTHETIC";
        var lines = "[00:45:00] \u001B[32m1. Verify this device in your browser:\u001B[0m\n" + privateUrl +
            "\nFAKE-BARE\n2. Make sure the code matches:\r\n\nTEST-CODE\n" +
            "2. Make sure the code matches:\n" + new string('x', 4000) +
            "Please complete authentication:\nFAKE-LATE\n" +
            "[00:45:07] \u2705 Device verified\n[00:45:08] \u2705 Device ready:\n";
        using var stream = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(lines)));
        var console = new List<ScreenBridgeConsoleEvent>();
        var verification = new List<string>();
        await ScreenBridgeConsoleOutput.DrainAsync(stream, console.Add, verification.Add);
        Assert.Equal(
            new[] { ScreenBridgeConsoleEvent.AwaitingBrowser, ScreenBridgeConsoleEvent.Verified, ScreenBridgeConsoleEvent.Ready },
            console);
        Assert.Equal("TEST-CODE", Assert.Single(verification));
        Assert.Equal(ScreenBridgeConsoleEvent.Unrecognized, ScreenBridgeConsoleOutput.Classify(privateUrl));
    }
}