namespace OpsDock.WindowActions;

public static class ViewingRoute
{
    // With one fullscreen display protect it; with both occupied, the system primary takes priority.
    public static string? PriorityScreen(IEnumerable<string> fullscreen,IEnumerable<string> displays,string primary)
    {
        var all=displays.Distinct(StringComparer.Ordinal).ToArray();
        var full=fullscreen.Distinct(StringComparer.Ordinal).ToArray();
        if(full.Length==0)return null;
        if(full.Any(x=>!all.Contains(x,StringComparer.Ordinal)))return "";
        if(full is [var one])return one;
        return full.Length==2&&all.Length==2&&full.Contains(primary,StringComparer.Ordinal)?primary:"";
    }
    public static bool Video(string? intent)=>intent is "seek-video" or "player-controls";
    public static string? WorkScreen(IEnumerable<string> displays,string current,string? reserved,bool reservedWindow,bool videoIntent)
    {
        var all=displays.Distinct(StringComparer.Ordinal).ToArray();
        if(!all.Contains(current,StringComparer.Ordinal))return null;
        if(reserved is null)return current;
        if(!all.Contains(reserved,StringComparer.Ordinal))return null;
        if(reservedWindow)return videoIntent&&current==reserved?current:null;
        if(current!=reserved)return current;
        return all.Where(d=>d!=reserved).Take(2).ToArray() is [var one]?one:null;
    }
}