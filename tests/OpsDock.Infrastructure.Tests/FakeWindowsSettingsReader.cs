using OpsDock.Infrastructure.Windows;

namespace OpsDock.Infrastructure.Tests;

internal sealed class FakeWindowsSettingsReader : IWindowsSettingsReader
{
    public Dictionary<(string Key, string Name), int> Values { get; } = [];

    public int? ReadDword(string subKey, string valueName) =>
        Values.TryGetValue((subKey, valueName), out var value) ? value : null;
}