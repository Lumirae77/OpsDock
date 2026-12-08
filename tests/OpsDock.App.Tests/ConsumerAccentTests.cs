using OpsDock.App.Services;

namespace OpsDock.App.Tests;

public sealed class ConsumerAccentTests
{
    [Theory]
    [InlineData("#FB7185", "#D78398")]
    [InlineData("#38bdf8", "#65B5D9")]
    [InlineData("#FBBF24", "#D1A758")]
    [InlineData("#A78BFA", "#A78BFA")]
    [InlineData("#334466", "#334466")]
    [InlineData("system", "system")]
    public void SoftenedPresetsKeepTheExistingChoice(string oldValue, string expected) =>
        Assert.Equal(expected, ConsumerAppearance.NormalizeAccent(oldValue));
}