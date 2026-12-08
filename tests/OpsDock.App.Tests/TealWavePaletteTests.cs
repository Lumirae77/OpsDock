using OpsDock.App.Services;
using System.Windows.Media;

namespace OpsDock.App.Tests;

public sealed class TealWavePaletteTests
{
    [Fact]
    public void TealSoftensInSelectedSurfacesWithoutChangingTheSelectedPreset()
    {
        var teal = Color.FromRgb(45, 212, 191);
        var softened = ThemeManager.SoftenTeal(teal);
        Assert.Equal("#2DD4BF", ConsumerAppearance.AccentChoices[2]);
        Assert.Equal("#2DD4BF", ConsumerAppearance.NormalizeAccent("#2dd4bf"));
        Assert.Equal(Color.FromRgb(100, 197, 184), softened);
        static double Luma(Color c) => .2126 * c.R + .7152 * c.G + .0722 * c.B;
        Assert.InRange(Math.Abs(Luma(softened) - Luma(teal)), 0, 2);
        var rose = Color.FromRgb(215, 131, 152);
        Assert.Equal(rose, ThemeManager.SoftenTeal(rose));
    }
}