using OpsDock.AgentBridge.PowerShell;

namespace OpsDock.AgentBridge.Tests;

public sealed class PowerShellRunnerTests
{
    [Fact]
    public async Task RunAsync_PreservesQuotesUnicodeAndShellMetacharacters()
    {
        var runner = new PowerShellRunner();
        const string script = "$value = 'literal \"quotes\"; $env:USERNAME'; Write-Output $value; Write-Output 'Мурманск';";

        var result = await runner.RunAsync(script, TimeSpan.FromSeconds(10));

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Contains("literal \"quotes\"; $env:USERNAME", result.StandardOutput);
        Assert.Contains("Мурманск", result.StandardOutput);
    }

    [Fact]
    public async Task RunAsync_KillsProcessWhenTimeoutExpires()
    {
        var runner = new PowerShellRunner();

        var result = await runner.RunAsync("Start-Sleep -Seconds 10", TimeSpan.FromMilliseconds(250));

        Assert.True(result.TimedOut);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task RunAsync_KillsProcessAndPropagatesCallerCancellation()
    {
        var runner = new PowerShellRunner();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => runner.RunAsync("Start-Sleep -Seconds 10", TimeSpan.FromSeconds(20), cancellation.Token));
    }
}