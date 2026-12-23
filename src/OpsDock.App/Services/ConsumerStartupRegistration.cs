using System.IO;
using Microsoft.Win32;

namespace OpsDock.App.Services;
internal enum StartupState { Disabled, Enabled, PreviousBuild, Conflict, Unavailable }
internal interface IStartupEntryStore
{
    string? Read();
    // expected is compared again before a write; never replace a value we did not own.
    bool TryChange(string? expected,string? next);
}
internal sealed class StartupRegistration(IStartupEntryStore store,string? processPath)
{
    internal const string Argument="--windows-startup";
    internal static string? CommandFor(string? path)
    {
        if(string.IsNullOrWhiteSpace(path)||path.Length+Argument.Length+3>260||path.Length<4||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\'||
            path.Any(c=>char.IsControl(c)||c is '"' or '/' or '<' or '>' or '|' or '*' or '?')||path.Skip(2).Contains(':'))return null;
        var parts=path[3..].Split('\\');
        if(parts.Any(p=>p.Length==0||p is "." or ".."||p.EndsWith(' ')||p.EndsWith('.')))return null;
        if(!parts[^1].Equals("OpsDock.exe",StringComparison.OrdinalIgnoreCase)&&!parts[^1].Equals("OpsDock.App.exe",StringComparison.OrdinalIgnoreCase))return null;
        return "\""+path+"\" "+Argument;
    }
    private static bool Owned(string value)
    {
        const string suffix="\" "+Argument;
        return value.StartsWith('"')&&value.EndsWith(suffix,StringComparison.Ordinal)&&
            CommandFor(value[1..^suffix.Length])==value;
    }
    internal StartupState Read()
    {
        try{
            string? expected=CommandFor(processPath);
            if(expected is null)return StartupState.Unavailable;
            string? current=store.Read();
            return current is null?StartupState.Disabled:current==expected?StartupState.Enabled:
                Owned(current)?StartupState.PreviousBuild:StartupState.Conflict;
        }catch{return StartupState.Unavailable;}
    }
    internal bool TrySet(bool enabled)
    {
        try{
            string? expected=CommandFor(processPath);
            if(expected is null)return false;
            string? current=store.Read();
            if(current is not null&&!Owned(current))return false;
            string? next=enabled?expected:null;
            return current==next||store.TryChange(current,next);
        }catch{return false;}
    }
}

// The only registry writes are from the explicit settings checkbox after Done.
// No startup-time registration, elevation, scheduled task, session or control.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class CurrentUserStartupStore:IStartupEntryStore
{
    private const string KeyName=@"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName="OpsDock.Consumer";
    public string? Read()
    {
        using var key=Registry.CurrentUser.OpenSubKey(KeyName,false);
        object? value=key?.GetValue(ValueName,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value is null?null:value as string??"<non-string entry>";
    }
    public bool TryChange(string? expected,string? next)
    {
        using var key=next is null?Registry.CurrentUser.OpenSubKey(KeyName,true):Registry.CurrentUser.CreateSubKey(KeyName,true);
        if(key is null)return next is null&&expected is null;
        object? value=key.GetValue(ValueName,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        if(value is not null&&value is not string)return false;
        if(!string.Equals(value as string,expected,StringComparison.Ordinal))return false;
        if(next is null)key.DeleteValue(ValueName,false);else key.SetValue(ValueName,next,RegistryValueKind.String);
        return true;
    }
}
