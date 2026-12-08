using System.Runtime.InteropServices;
using OpsDock.WindowActions;
using OpsDock.WindowsShell;
using OpsDock.WindowsShell.Desktop;
using Forms=System.Windows.Forms;

namespace OpsDock.App;

internal static class ViewingProtection
{
    internal readonly record struct Reserved(AppTarget App,string Screen,bool Both=false);
    private static readonly object Gate=new();

    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd,int value);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    internal static Reserved? ForWindow(AppTarget app)
    {
        if(app.App!=UserApp.Thorium||!AppWindowRegistry.StillSame(app))return null;
        var screen=Forms.Screen.FromHandle(app.Handle);var b=screen.Bounds;uint dpi=GetDpiForWindow(app.Handle);
        if(dpi==0||AppFullScreen.IsFullScreen(app,new(screen.DeviceName,b.Left,b.Top,b.Width,b.Height,dpi))!=true)return null;
        return new(app,screen.DeviceName);
    }
    internal static Reserved? Snapshot()
    {
        lock(Gate)
        {

            var apps=AppWindowRegistry.ForViewingProtection(UserApp.Thorium);
            if(apps.Any(x=>x.Handle==0))return new(default,"");
            var full=apps.Select(ForWindow).Where(x=>x.HasValue).Select(x=>x!.Value).ToArray();
            var screens=Forms.Screen.AllScreens;
            var primary=screens.FirstOrDefault(x=>x.Primary)?.DeviceName??"";
            string? screen=ViewingRoute.PriorityScreen(full.Select(x=>x.Screen),screens.Select(x=>x.DeviceName),primary);
            if(screen is null)return null;
            if(screen.Length==0)return new(default,"");
            var pinned=full.Where(x=>x.Screen==screen).Take(2).ToArray();
            return pinned is [var one]?one with{Both=full.Any(x=>x.Screen!=screen)}:new(default,"");
        }
    }

    internal static async Task<bool> MoveWithoutFocus(AppTarget app,string target,Func<bool> allowed)
    {
        var id=new WindowIdentity(app.Handle,app.Pid,app.ProcessBirth);
        if(!allowed())return false;
        if(WindowLayout.ReadMode(id)==WindowMode.Minimized)
        {
            if(!ShowWindowAsync(app.Handle,4))return false;
            for(int i=0;i<12&&allowed()&&WindowLayout.ReadMode(id)==WindowMode.Minimized;i++)await Task.Delay(35);
        }
        if(!allowed()||WindowLayout.ReadMode(id)!=WindowMode.Normal)return false;
        var moved=await Task.Run(()=>WindowLayout.Run(id,WindowPlacementAction.MoveAcross,allowed,target));
        return moved==LayoutResult.Confirmed&&allowed()&&Forms.Screen.FromHandle(app.Handle).DeviceName==target;
    }
    private static string Label(Forms.Screen screen)=>screen.Primary?
        "\u043e\u0441\u043d\u043e\u0432\u043d\u043e\u0439":"\u0432\u0442\u043e\u0440\u043e\u0439";
    internal static string Describe()
    {
        if(Snapshot() is not {} saved)return "\u041d\u0435 \u043c\u0435\u0448\u0430\u0442\u044c \u043f\u0440\u043e\u0441\u043c\u043e\u0442\u0440\u0443: \u0430\u0432\u0442\u043e. \u0417\u0430\u0449\u0438\u0449\u0451\u043d\u043d\u043e\u0433\u043e \u044d\u043a\u0440\u0430\u043d\u0430 \u043d\u0435\u0442.";
        if(string.IsNullOrEmpty(saved.Screen))return "\u041d\u0435\u0442 \u0441\u0432\u043e\u0431\u043e\u0434\u043d\u043e\u0433\u043e \u044d\u043a\u0440\u0430\u043d\u0430: \u0437\u0430\u0449\u0438\u0449\u0435\u043d\u043e \u043d\u0435\u0441\u043a\u043e\u043b\u044c\u043a\u043e \u043e\u043a\u043e\u043d.";
        if(saved.Both)return "\u0412\u0438\u0434\u0435\u043e \u043d\u0430 \u043e\u0431\u043e\u0438\u0445 \u044d\u043a\u0440\u0430\u043d\u0430\u0445. \u041f\u0440\u0438\u043e\u0440\u0438\u0442\u0435\u0442: \u043e\u0441\u043d\u043e\u0432\u043d\u043e\u0439. \u0414\u0435\u0439\u0441\u0442\u0432\u0438\u044f: \u0432\u0442\u043e\u0440\u043e\u0439.";
        var screens=Forms.Screen.AllScreens;
        var origin=screens.FirstOrDefault(x=>x.DeviceName==saved.Screen);
        var other=screens.Where(x=>x.DeviceName!=saved.Screen).ToArray();
        return origin is null?"\u042d\u043a\u0440\u0430\u043d \u0438\u0437\u043c\u0435\u043d\u0438\u043b\u0441\u044f.":
            $"\u0417\u0430\u0449\u0438\u0449\u0451\u043d: {Label(origin)}. "+
            (other is [var one]?$"\u0414\u0435\u0439\u0441\u0442\u0432\u0438\u044f: {Label(one)} \u044d\u043a\u0440\u0430\u043d.":
                "\u041d\u0435\u0442 \u043e\u0434\u043d\u043e\u0437\u043d\u0430\u0447\u043d\u043e\u0433\u043e \u0441\u0432\u043e\u0431\u043e\u0434\u043d\u043e\u0433\u043e \u044d\u043a\u0440\u0430\u043d\u0430.");
    }
}