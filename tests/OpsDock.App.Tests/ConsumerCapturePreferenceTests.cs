using System.Text.Json;
using OpsDock.App.Services;

namespace OpsDock.App.Tests;

public sealed class ConsumerCapturePreferenceTests
{
    [Fact]
    public void ExistingSettingsDefaultToOptimizationWhenAvailable()
    {
        var old = JsonSerializer.Deserialize<ConsumerAppearance>(
            """{"Language":"ru","Theme":"dark","Accent":"system","LiveBackground":false}""")!.Normalize();
        Assert.True(old.OptimizedCapture);
        Assert.False(old.LiveBackground);
    }

    [Fact]
    public void CompatibilityChoiceSurvivesNormalizationAndSerialization()
    {
        var selected = (ConsumerAppearance.Default with { OptimizedCapture = false }).Normalize();
        var loaded = JsonSerializer.Deserialize<ConsumerAppearance>(JsonSerializer.Serialize(selected))!.Normalize();
        Assert.False(loaded.OptimizedCapture);
    }
}
