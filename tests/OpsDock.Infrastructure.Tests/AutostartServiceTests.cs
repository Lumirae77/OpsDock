using OpsDock.Infrastructure.Windows;

namespace OpsDock.Infrastructure.Tests;

public sealed class AutostartServiceTests
{
    [Fact]
    public void IsEnabled_DefaultsToFalseWithoutChangingRegistry()
    {
        var registry = new FakeAutostartRegistry();
        var service = new AutostartService(registry, "C:\\Apps\\OpsDock\\OpsDock.exe");

        Assert.False(service.IsEnabled);
        Assert.Empty(registry.Values);
    }

    [Fact]
    public void SetEnabled_UsesQuotedExecutablePathAndLeavesOtherStartupEntriesUntouched()
    {
        var registry = new FakeAutostartRegistry();
        registry.Values["DesktopCommanderRemote"] = "legacy-startup-command";
        var service = new AutostartService(registry, "C:\\Program Files\\OpsDock\\OpsDock.exe");

        service.SetEnabled(true);

        Assert.True(service.IsEnabled);
        Assert.Equal("\"C:\\Program Files\\OpsDock\\OpsDock.exe\"", registry.Values[AutostartService.ValueName]);
        Assert.Equal("legacy-startup-command", registry.Values["DesktopCommanderRemote"]);

        service.SetEnabled(false);

        Assert.False(service.IsEnabled);
        Assert.False(registry.Values.ContainsKey(AutostartService.ValueName));
        Assert.Equal("legacy-startup-command", registry.Values["DesktopCommanderRemote"]);
    }
}