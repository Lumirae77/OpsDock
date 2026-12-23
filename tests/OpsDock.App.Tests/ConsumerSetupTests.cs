using OpsDock.App.Services;
namespace OpsDock.App.Tests;
public sealed class ConsumerSetupTests
{
    [Fact] public void FirstSetupVisibleAndLinkedCollapsed()
    {
        var state=new ConnectionDetailsState();
        Assert.True(state.Update(true,false,false));
        Assert.False(state.Update(true,true,false));
        Assert.False(state.Update(true,true,false));
    }
    [Fact] public void ManualExpansionSurvivesRefreshAndModeChangesResetIt()
    {
        var state=new ConnectionDetailsState();
        Assert.False(state.Update(true,true,false));
        state.SetUserExpanded(true,true,false);
        Assert.True(state.Update(true,true,false));
        Assert.True(state.Update(true,true,false));
        state.Update(false,true,false);
        Assert.False(state.Update(true,true,false));
    }
    [Fact] public void PairingNeverHidesCodeAndSuccessfulRelinkCollapses()
    {
        var state=new ConnectionDetailsState();
        state.Update(true,true,false);
        state.SetUserExpanded(true,true,false);
        Assert.True(state.Update(true,true,true));
        state.SetUserExpanded(false,true,true);
        Assert.True(state.Update(true,true,true));
        Assert.True(state.Update(true,true,false)); // cancelled or failed relink stays open
        state.Update(true,true,true);
        state.MarkLinkSucceeded();
        Assert.False(state.Update(true,true,false));
        Assert.True(state.Update(true,false,false)); // unlink
        state.SetUserExpanded(false,false,false);
        Assert.True(state.Update(true,false,false));
    }
    [Theory]
    [InlineData(false,false,false,true)]
    [InlineData(true,false,false,false)]
    [InlineData(false,true,false,false)]
    [InlineData(false,false,true,false)]
    public void WelcomeOnlyNormalFirstRun(bool seen,bool linked,bool internalMode,bool expected)
    {
        string[] args=internalMode?["--verify-consumer-intro"]:[];
        Assert.Equal(expected,FirstRunSetupPolicy.ShouldShow(args,seen,linked));
    }
}
