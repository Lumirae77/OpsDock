using OpsDock.VoiceActions;
using OpsDock.WindowsShell;
using OpsDock.WindowsShell.Desktop;

internal sealed class WindowsBridge : IWindowsBridge
{
    private readonly DesktopShell _shell = new(() => 0);
    public (string Status,Result Data) Inspect(bool settings)
    {
        if(!_shell.DefaultDesktop)return ("unavailable",new("interactive_default_desktop_required"));
        var role=settings?Role.Settings:Role.Explorer;
        return _shell.Find(role) is { Valid:true }
            ? ("ok",new("verified_window",verified_window:true))
            : ("unavailable",new("no_unique_verified_window"));
    }
}