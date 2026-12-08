using OpsDock.Infrastructure.Windows;

namespace OpsDock.Infrastructure.Tests;

internal sealed class FakeAutostartRegistry : IAutostartRegistry
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? ReadValue(string name) => Values.TryGetValue(name, out var value) ? value : null;

    public void WriteValue(string name, string value) => Values[name] = value;

    public void DeleteValue(string name) => Values.Remove(name);
}