using Microsoft.Win32;

namespace OpsDock.Infrastructure.Windows;

public interface IAutostartRegistry
{
    string? ReadValue(string name);

    void WriteValue(string name, string value);

    void DeleteValue(string name);
}

public sealed class WindowsAutostartRegistry : IAutostartRegistry
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string? ReadValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
        return key?.GetValue(name) as string;
    }

    public void WriteValue(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true)
            ?? throw new InvalidOperationException("The current-user Run registry key could not be opened.");
        key.SetValue(name, value, RegistryValueKind.String);
    }

    public void DeleteValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}

public sealed class AutostartService(IAutostartRegistry registry, string executablePath)
{
    public const string ValueName = "OpsDock ScreenView";

    private readonly string _command = $"\"{Path.GetFullPath(executablePath)}\"";

    public bool IsEnabled => string.Equals(registry.ReadValue(ValueName), _command, StringComparison.OrdinalIgnoreCase);

    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            registry.WriteValue(ValueName, _command);
        }
        else
        {
            registry.DeleteValue(ValueName);
        }
    }
}
