using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OpsDock.AppLaunchPrototype;
public enum AppKind { RegisteredPackage, ClassicShortcut }
// Local-only typed records. Never serialize AppTarget to MCP or persisted cloud jobs.
public sealed record AppChoice(string CatalogId,string Name,string LocalDetail="");
public sealed record AppTarget(AppKind Kind, string Name, string Identity, string? Shortcut = null, string? Sha256 = null);
public sealed record AppCaller(string Subject,string Lease,long Epoch);
public sealed record AppStatus(string State,string? AppId=null,string? AppName=null);
public sealed record AppReply(bool Ok,string Status,bool Retry=false,bool OpenedVerified=false);

public interface ILocalAppInventory { IReadOnlyList<AppChoice> RefreshLocal(CancellationToken stop=default); }
public interface ILocalAppCatalog
{
    Task<AppTarget?> ResolveLocalAsync(string catalogId,CancellationToken stop);
}
public interface IPreparedAppLaunch : IDisposable
{
    // One typed local dispatch. No arguments, shell expansion, URI, or remote path.
    bool Dispatch(CancellationToken stop);
}
public interface IAppLauncher
{
    Task<IPreparedAppLaunch?> PrepareAsync(AppTarget target,CancellationToken stop);
}
public static class AppLaunchContract
{
    public const string ToolName="semantic_open_app";
    public const string Operation="open_app";
    public static string ToolSchema=>"""
    {"type":"object","properties":{"app_id":{"type":"string","pattern":"^[a-f0-9]{64}$","minLength":64,"maxLength":64}},"required":["app_id"],"additionalProperties":false}
    """;
    public static string NewId()=>Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public static bool IsId(string? value)=>value is {Length:64}&&value.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9');
    public static bool TryArgs(ReadOnlyMemory<byte> bytes,out string? id)
    {
        id=null;
        if(bytes.Length is <2 or >256)return false;
        try{
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=2});
            var x=doc.RootElement;
            if(x.ValueKind!=JsonValueKind.Object||x.EnumerateObject().Count()!=1||
                !x.TryGetProperty("app_id",out var a)||a.ValueKind!=JsonValueKind.String)return false;
            id=a.GetString();
            return IsId(id);
        }catch(Exception e)when(e is JsonException or InvalidOperationException){return false;}
    }
    public static bool ValidName(string? name)=>name is {Length:>0 and <=120} && !string.IsNullOrWhiteSpace(name) &&
        name.EnumerateRunes().All(r=>Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));
    public static bool IsPackagedAumid(string? value)=>value is {Length:>0 and <=200} &&
        Regex.IsMatch(value,@"\A[A-Za-z0-9][A-Za-z0-9.-]{1,120}_[a-z0-9]{13}![A-Za-z0-9._-]{1,64}\z",RegexOptions.CultureInvariant);
    // Initial classic app set deliberately excludes command interpreters,
    // installers, generic runners and arbitrary executable shortcuts.
    private static readonly HashSet<string> GuiNames=new(StringComparer.OrdinalIgnoreCase)
    {"excel.exe","winword.exe","powerpnt.exe","outlook.exe","notepad.exe","explorer.exe","mspaint.exe","calc.exe",
     "chrome.exe","msedge.exe","firefox.exe","code.exe","devenv.exe","thunderbird.exe","vlc.exe","7zfm.exe"};
    private static readonly HashSet<string> WindowsGuiNames=new(StringComparer.OrdinalIgnoreCase)
    {"notepad.exe","explorer.exe","mspaint.exe","calc.exe"};
    public static bool IsSafeClassicPath(string? path,IEnumerable<string> programs,string windows)
    {
        if(!LexicalLocal(path))return false;
        var name=path!.Split('\\')[^1];
        if(!GuiNames.Contains(name))return false;
        foreach(var root in programs)
            if(LexicalLocal(root)&&path.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                return KnownProgramRelativePath(path[(root.TrimEnd('\\').Length+1)..],name);
        if(!LexicalLocal(windows)||!WindowsGuiNames.Contains(name))return false;
        return string.Equals(path,windows.TrimEnd('\\')+"\\"+name,StringComparison.OrdinalIgnoreCase)||
            string.Equals(path,windows.TrimEnd('\\')+"\\System32\\"+name,StringComparison.OrdinalIgnoreCase);
    }
    private static bool KnownProgramRelativePath(string relative,string name)
    {
        string p=relative.Replace('\\','/').ToLowerInvariant();
        return name.ToLowerInvariant() switch
        {
            "excel.exe" or "winword.exe" or "powerpnt.exe" or "outlook.exe" =>
                Regex.IsMatch(p,@"\Amicrosoft office/(?:root/)?office(?:14|15|16)/(?:excel|winword|powerpnt|outlook)\.exe\z"),
            "chrome.exe"=>p=="google/chrome/application/chrome.exe",
            "msedge.exe"=>p=="microsoft/edge/application/msedge.exe",
            "firefox.exe"=>p=="mozilla firefox/firefox.exe",
            "thunderbird.exe"=>p=="mozilla thunderbird/thunderbird.exe",
            "code.exe"=>p=="microsoft vs code/code.exe",
            "devenv.exe"=>Regex.IsMatch(p,@"\Amicrosoft visual studio/(?:2017|2019|2022)/(?:community|professional|enterprise)/common7/ide/devenv\.exe\z"),
            "vlc.exe"=>p=="videolan/vlc/vlc.exe",
            "7zfm.exe"=>p=="7-zip/7zfm.exe",
            _=>false
        };
    }
    private static bool LexicalLocal(string? p)
    {
        if(p is null||p.Length<4||p.Length>512||!char.IsAsciiLetter(p[0])||p[1]!=':'||p[2]!='\\'||
            p.Skip(3).Any(c=>c is ':' or '/' or '"' or '<' or '>' or '|' or '*' or '?'||char.IsControl(c)))return false;
        return p[3..].Split('\\').All(part=>part.Length!=0&&part is not ("." or "..")&&!part.EndsWith(' ')&&!part.EndsWith('.'));
    }
}

// Standalone v7-shaped grant. Caller comes only from authenticated transport
// and local lease binding, never from model-specified arguments.
public sealed class AppLaunchGrant(ILocalAppCatalog catalog,IAppLauncher launcher,TimeProvider? clock=null):IDisposable
{
    private readonly object gate=new();
    private readonly TimeProvider time=clock??TimeProvider.System;
    private State? current;
    private long epoch;
    private bool disposed;
    private sealed class State(AppCaller caller,AppTarget target,DateTimeOffset expires)
    {
        internal readonly AppCaller Caller=caller;
        internal readonly AppTarget Target=target;
        internal readonly DateTimeOffset Expires=expires;
        internal readonly string AppId=AppLaunchContract.NewId();
        internal readonly CancellationTokenSource Stop=new();
        internal bool Active,Used;
    }

    // Only the visible local chooser may call this, with catalog ID selected
    // locally. Resolve app identity before minting the scoped remote receipt.
    public async Task<AppCaller?> LocalArmAsync(string authenticatedSubject,string localCatalogId,CancellationToken stop=default)
    {
        if(string.IsNullOrWhiteSpace(authenticatedSubject)||authenticatedSubject.Length>128||
           !AppLaunchContract.IsId(localCatalogId)||stop.IsCancellationRequested)return null;
        long generation;
        State? old;
        lock(gate){ObjectDisposedException.ThrowIf(disposed,this);old=current;current=null;generation=checked(++epoch);}
        Cancel(old);
        AppTarget? target;
        try{target=await catalog.ResolveLocalAsync(localCatalogId,stop).ConfigureAwait(false);}
        catch{return null;}
        if(target is null||!AppLaunchContract.ValidName(target.Name)||stop.IsCancellationRequested||
            (target.Kind==AppKind.RegisteredPackage ? !AppLaunchContract.IsPackagedAumid(target.Identity)||target.Shortcut is not null||target.Sha256 is not null :
             target.Kind!=AppKind.ClassicShortcut||string.IsNullOrWhiteSpace(target.Identity)||string.IsNullOrWhiteSpace(target.Shortcut)||!AppLaunchContract.IsId(target.Sha256)))return null;
        lock(gate)
        {
            if(disposed||generation!=epoch||stop.IsCancellationRequested)return null;
            var caller=new AppCaller(authenticatedSubject,AppLaunchContract.NewId(),epoch);
            current=new State(caller,target,time.GetUtcNow().AddMinutes(2));return caller;
        }
    }
    private State? Allowed(AppCaller caller)=>current is {} g&&!g.Stop.IsCancellationRequested&&
        g.Expires>time.GetUtcNow()&&g.Caller==caller?g:null;
    public AppStatus Status(AppCaller caller)
    {
        lock(gate){var g=Allowed(caller);return g is null?new("idle"):new(g.Used?"used":g.Active?"active":"armed",g.AppId,g.Target.Name);}
    }
    public AppReply Start(AppCaller caller)
    {
        lock(gate){var g=Allowed(caller);if(g is null||g.Used)return new(false,"denied");g.Active=true;return new(true,"active");}
    }
    public async Task<AppReply> OpenAsync(AppCaller caller,ReadOnlyMemory<byte> args,CancellationToken requestStop=default)
    {
        if(!AppLaunchContract.TryArgs(args,out var id))return new(false,"invalid_app_id");
        State g;CancellationTokenSource linked;
        lock(gate)
        {
            if(Allowed(caller) is not {} found||!found.Active||found.Used||found.AppId!=id||requestStop.IsCancellationRequested)
                return new(false,"denied");
            g=found;g.Used=true;
            linked=CancellationTokenSource.CreateLinkedTokenSource(g.Stop.Token,requestStop);
            linked.CancelAfter(TimeSpan.FromSeconds(15));
        }
        try
        {
            // Verify package registration or pin the chosen EXE without holding
            // the grant lock: Stop/rearm can revoke before real dispatch.
            var preparing=launcher.PrepareAsync(g.Target,linked.Token);
            IPreparedAppLaunch? prepared;
            try{prepared=await preparing.WaitAsync(linked.Token).ConfigureAwait(false);}
            catch
            {
                _=preparing.ContinueWith(t=>{
                    if(t.Status==TaskStatus.RanToCompletion)t.Result?.Dispose();else _=t.Exception;
                },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
                throw;
            }
            using var ready=prepared;
            lock(gate)
            {
                if(!ReferenceEquals(Allowed(caller),g)||linked.IsCancellationRequested)return new(false,"outcome_unknown");
                if(ready is null)return new(false,"app_unavailable");
                linked.Token.ThrowIfCancellationRequested();
                bool accepted=ready.Dispatch(linked.Token);
                return linked.IsCancellationRequested?new(false,"outcome_unknown"):
                    new(accepted,accepted?"launch_accepted":"launch_refused");
            }
        }
        catch{return new(false,"outcome_unknown");}
        finally{linked.Dispose();}
    }
    public AppReply Stop(AppCaller caller)
    {
        State? old;
        lock(gate){if(current is not {} g||g.Caller!=caller)return new(false,"denied");old=g;current=null;checked{epoch++;}}
        Cancel(old);return new(true,"stopped");
    }
    public void LocalStop()
    {
        State? old;lock(gate){old=current;current=null;checked{epoch++;}}Cancel(old);
    }
    private static void Cancel(State? old){if(old is null)return;try{old.Stop.Cancel();}catch(AggregateException){}old.Stop.Dispose();}
    public void Dispose(){lock(gate){disposed=true;}LocalStop();}
}
