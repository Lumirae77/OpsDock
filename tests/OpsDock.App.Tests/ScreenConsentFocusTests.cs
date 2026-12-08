using System.Reflection;

namespace OpsDock.App.Tests;

public sealed class ScreenConsentFocusTests
{
    [Fact]
    public void SharingPanelHasNoSeparateFocusButton()
    {
        Assert.Null(typeof(ScreenViewWindow).GetField("FocusBoundWindow",
            BindingFlags.Instance | BindingFlags.NonPublic));
    }

    [Theory]
    [InlineData(10, true, true, 1, true)]
    [InlineData(10, true, false, 1, false)]
    [InlineData(20, true, true, 0, true)]
    [InlineData(30, true, true, 0, false)]
    [InlineData(10, false, true, 0, false)]
    public void FocusOnlyTransfersFromPanelToCurrentApprovedWindow(
        int startingForeground, bool targetCurrent, bool windowsAllows, int attempts, bool expected)
    {
        nint foreground = startingForeground;
        int actual = 0;
        var result = ScreenViewWindow.TryHandoffControlFocus(10, 20, () => targetCurrent,
            () => foreground, target =>
            {
                Assert.Equal((nint)20, target);
                actual++;
                if (windowsAllows) foreground = target;
            });
        Assert.Equal(expected, result);
        Assert.Equal(attempts, actual);
    }

    [Fact]
    public void ATargetThatClosesDuringHandoffIsNotConfirmed()
    {
        nint foreground = 10;
        bool current = true;
        Assert.False(ScreenViewWindow.TryHandoffControlFocus(10, 20, () => current,
            () => foreground, target => { foreground = target; current = false; }));
    }
}
