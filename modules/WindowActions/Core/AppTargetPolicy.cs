namespace OpsDock.WindowActions;

public enum UserApp { Thorium, YandexMusic, Steam, WindowsSettings }
public readonly record struct AppTarget(UserApp App,string Executable,nint Handle,int Pid,long ProcessBirth,bool Visible);
public static class AppTargetPolicy
{
    public static bool Matches(AppTarget candidate,UserApp expected,string verifiedPath)
    {
        if(candidate.App!=expected||candidate.Handle==0||candidate.Pid<=0||candidate.ProcessBirth<=0||!candidate.Visible||
           string.IsNullOrWhiteSpace(candidate.Executable)||string.IsNullOrWhiteSpace(verifiedPath))return false;
        return string.Equals(candidate.Executable,verifiedPath,StringComparison.OrdinalIgnoreCase);
    }
    public static AppTarget? Select(IEnumerable<AppTarget> candidates,UserApp requested,string verifiedPath)
    {
        var pool=candidates.Where(x=>Matches(x,requested,verifiedPath)).Distinct().Take(2).ToArray();
        return pool is [var one]?one:null;
    }

    // If more than one verified top-level window exists, only a positively matched foreground window can disambiguate.
    public static AppTarget? SelectActive(IEnumerable<AppTarget> candidates,UserApp requested,string verifiedPath,nint foreground)
    {
        var pool=candidates.Where(x=>Matches(x,requested,verifiedPath)).Distinct().ToArray();
        if(pool is [var one])return one;
        if(foreground==0)return null;
        return pool.Where(x=>x.Handle==foreground).Take(2).ToArray() is [var active]?active:null;
    }

    // True app fullscreen is not equivalent to maximizing the top-level window.
    public static VisualGesture.Key? FullScreenToggle(UserApp app)=>app==UserApp.Thorium?new(0x7A):null;
}