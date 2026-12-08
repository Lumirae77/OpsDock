using System.Text.Json;

namespace OpsDock.VoiceActions;

public sealed class AppHints(string profile)
{
    public const string VolumeHover="yandex-volume-hover";
    public const string PlaylistScroll="yandex-playlist-scroll-play";
    public const string RevealControls="thorium-reveal-player-controls";
    private const int MaxBytes=16_384;
    private static readonly object Gate=new();
    private readonly string file=Path.Combine(profile,"pult-app-hints.v1.json");
    private sealed record Entry(string App,string Build,string Hint);
    public static bool Context(string? v)=>v is "volume" or "choose-track" or "seek-video" or "player-controls" or
        "dismiss-panel" or "window-layout" or "settings" or "open-item" or "text-edit" or "navigation" or "pinterest-choose-image" or "pinterest-download-image";
    private static bool Pattern(string? p)=>p is "hover-then-click" or "scroll-then-click" or "menu-then-click" or
        "drag-control" or "shortcut-then-click" or "feed-item-opened" or "menu-download-verified";
    private static (string Goal,string Pattern)? Parts(string? id)
    {
        if(id is null)return null;
        var tokens=id.Split(':');
        return tokens is ["learned",var goal,var pattern]&&Context(goal)&&Pattern(pattern)?(goal,pattern):null;
    }
    private static bool GenericApp(string app)=>app is "yandex-music" or "thorium" or "steam" or "windows-settings";
    public static string? Learn(string app,string? goal,string? previous,string? latest,string? milestone=null)
    {
        if(!GenericApp(app)||!Context(goal))return null;
        if(goal=="pinterest-choose-image")
            return app=="thorium"&&latest=="click"&&milestone=="pin-opened"?"learned:pinterest-choose-image:feed-item-opened":null;
        if(goal=="pinterest-download-image")
            return app=="thorium"&&previous=="menu-opened"&&latest=="click"&&milestone=="image-file-verified"?
                "learned:pinterest-download-image:menu-download-verified":null;
        if(app=="yandex-music"&&goal=="volume"&&previous=="move"&&latest=="click")return VolumeHover;
        if(app=="yandex-music"&&goal=="choose-track"&&previous=="scroll"&&latest=="click")return PlaylistScroll;
        if(app=="thorium"&&goal=="player-controls"&&latest=="move")return RevealControls;
        string? pattern=(previous,latest) switch
        {
            ("move","click")=>"hover-then-click",
            ("scroll","click")=>"scroll-then-click",
            ("right-click","click")=>"menu-then-click",
            ("keys","click")=>"shortcut-then-click",
            (_,"drag")=>"drag-control",
            _=>null
        };
        return pattern is null?null:$"learned:{goal}:{pattern}";
    }
    private static string? Purpose(string? hint)=>hint switch
    {
        VolumeHover=>"volume",PlaylistScroll=>"choose-track",RevealControls=>"player-controls",
        _=>Parts(hint)?.Goal
    };
    public static bool Known(string? hint)=>hint is VolumeHover or PlaylistScroll or RevealControls;
    public static bool Milestone(string? v)=>v is "menu-opened" or "pin-opened" or "image-file-verified";
    private static bool Allowed(string app,string? hint)=>Parts(hint) is not null?GenericApp(app):app switch
    {
        "yandex-music"=>hint is VolumeHover or PlaylistScroll,
        "thorium"=>hint is RevealControls,
        _=>false
    };
    public static bool Evidence(string app,string? hint,string? previous,string? latest,string? milestone=null)=>Allowed(app,hint)&&hint switch
    {
        VolumeHover=>previous=="move"&&latest=="click",
        PlaylistScroll=>previous=="scroll"&&latest=="click",
        RevealControls=>latest=="move",
        _=>Parts(hint) is {} p&&Learn(app,p.Goal,previous,latest,milestone)==hint
    };
    private static bool ValidBuild(string? build)=>build is {Length:>0 and <=96}&&build.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-');
    private List<Entry> Read()
    {
        try
        {
            using var stream=File.OpenRead(file);
            if(stream.Length>MaxBytes)return [];
            return (JsonSerializer.Deserialize<List<Entry>>(stream,new JsonSerializerOptions{MaxDepth=4})??[])
                .Where(e=>e is not null&&Allowed(e.App,e.Hint)&&ValidBuild(e.Build))
                .Distinct().Take(80).ToList();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return [];}
    }
    // Compact machine-readable guidance, not an executable macro and never permission to bypass fresh checks.
    public static string[] Plan(string? hint)=>hint switch
    {
        VolumeHover=>["locate-player-volume","hover-volume-icon","wait-for-slider","capture-fresh-frame",
            "adjust-player-slider","verify-player-volume","leave-system-volume"],
        PlaylistScroll=>["locate-playlist","scroll-playlist","capture-fresh-frame","choose-visible-track","verify-track-playing"],
        RevealControls=>["check-player-controls","if-hidden-move-pointer-only","wait-for-controls","capture-fresh-frame","locate-requested-control"],
        "learned:pinterest-choose-image:feed-item-opened"=>["locate-image-in-pinterest","open-selected-pin","verify-selected-image"],
        "learned:pinterest-download-image:menu-download-verified"=>["verify-pin-image","open-pin-menu","capture-fresh-frame","choose-download-image","verify-new-image-file"],
        _=>Parts(hint)?.Pattern switch
        {
            "hover-then-click"=>["locate-trigger","hover","capture-fresh-frame","locate-and-click","verify-result"],
            "scroll-then-click"=>["locate-scroll-area","scroll","capture-fresh-frame","locate-and-click","verify-result"],
            "menu-then-click"=>["locate-menu-trigger","open-context-menu","capture-fresh-frame","locate-and-click","verify-result"],
            "drag-control"=>["locate-control","verify-drag-target","drag","verify-result"],
            "shortcut-then-click"=>["verify-shortcut","send-shortcut","capture-fresh-frame","locate-and-click","verify-result"],
            _=>[]
        }
    };
    public string[] For(string app,string? build,string? goal=null)
    {
        if(!ValidBuild(build))return [];
        lock(Gate)return Read().Where(e=>e.App==app&&e.Build==build&&(goal is null||Purpose(e.Hint)==goal)).Select(e=>e.Hint).Distinct().ToArray();
    }
    public bool Observe(string app,string? build,string? hint,string? previous,string? latest,bool confirmed,string? milestone=null)
    {
        if(!ValidBuild(build)||!Allowed(app,hint)||confirmed&&!Evidence(app,hint,previous,latest,milestone))return false;
        lock(Gate)
        {
            var rows=Read();
            if(confirmed&&rows.Any(e=>e.App==app&&e.Build==build&&e.Hint==hint))return true;
            int removed=rows.RemoveAll(e=>e.App==app&&
                (confirmed?Purpose(e.Hint)==Purpose(hint):e.Hint==hint&&e.Build==build));
            if(!confirmed&&removed==0)return false;
            if(confirmed)rows.Add(new(app,build!,hint!));
            string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Directory.CreateDirectory(profile);
                using(var writer=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    JsonSerializer.Serialize(writer,rows);
                File.Move(temp,file,true);
                return true;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
            finally{try{File.Delete(temp);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}}
        }
    }
}