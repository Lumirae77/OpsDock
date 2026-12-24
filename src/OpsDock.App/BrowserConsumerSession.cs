using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Text.Json;
namespace OpsDock.Browser;
public sealed record BrowserTabChoice(int Id,int WindowId,string Url,string Title)
{
    public string Display=>string.IsNullOrWhiteSpace(Title)?Url:Title+" · "+new Uri(Url).Host;
}
public sealed class BrowserConsumerSession : IDisposable
{
    private readonly BrowserConsumerPipe pipe;
    private readonly string session;
    private int seq,busy,disposed,started;
    private BrowserConsumerSession(BrowserConsumerPipe p,string s){pipe=p;session=s;}
    public bool Current=>Volatile.Read(ref disposed)==0&&pipe.Current;
    public bool Active=>Current&&Volatile.Read(ref started)!=0;
    private static bool Ok(JsonElement r)=>r.TryGetProperty("ok",out var ok)&&ok.ValueKind==JsonValueKind.True;
    private static string Status(JsonElement r)=>r.TryGetProperty("status",out var s)&&s.ValueKind==JsonValueKind.String?s.GetString()??"denied":"denied";
    private static object Denied(string status="denied")=>new{ok=false,status,retry=false};
    public static async Task<IReadOnlyList<BrowserTabChoice>> ListLocalAsync(BrowserConsumerPipe p,CancellationToken ct)
    {
        var r=await p.CallLocalAsync(new{op="list"},ct);var result=new List<BrowserTabChoice>();
        if(!Ok(r)||!r.TryGetProperty("tabs",out var tabs)||tabs.ValueKind!=JsonValueKind.Array)return result;
        foreach(var t in tabs.EnumerateArray().Take(100)){
            if(t.ValueKind!=JsonValueKind.Object||!t.TryGetProperty("id",out var id)||!id.TryGetInt32(out int i)||i<0||!t.TryGetProperty("windowId",out var wid)||!wid.TryGetInt32(out int w)||w<0||!t.TryGetProperty("url",out var u)||u.ValueKind!=JsonValueKind.String||!Uri.TryCreate(u.GetString(),UriKind.Absolute,out var url)||(url.Scheme!="http"&&url.Scheme!="https")||url.UserInfo.Length!=0)continue;
            string title=t.TryGetProperty("title",out var label)&&label.ValueKind==JsonValueKind.String?label.GetString()??"":"";
            result.Add(new BrowserTabChoice(i,w,u.GetString()!,title.Length>200?title[..200]:title));
        }
        return result;
    }
    public static async Task<BrowserConsumerSession> BindLocalAsync(BrowserConsumerPipe p,BrowserTabChoice choice,CancellationToken ct)
    {
        var r=await p.CallLocalAsync(new{op="bind",tabId=choice.Id,windowId=choice.WindowId,url=choice.Url},ct);
        if(!Ok(r)||!r.TryGetProperty("session",out var t)||t.ValueKind!=JsonValueKind.String||t.GetString() is not {Length:32} token||!token.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f'))throw new IOException("browser binding refused");
        return new BrowserConsumerSession(p,token);
    }
    public async Task<bool> StartAsync(CancellationToken ct)
    {
        if(Active)return true;if(!Current||Interlocked.Exchange(ref busy,1)!=0)return false;
        try{var r=await pipe.CallLocalAsync(new{op="start",session},ct);if(!Current||!Ok(r))return false;Volatile.Write(ref started,1);return true;}
        catch{Dispose();return false;}finally{Volatile.Write(ref busy,0);}
    }
    public async Task<object> ObserveAsync(CancellationToken ct)
    {
        if(!Active||Interlocked.Exchange(ref busy,1)!=0)return Denied();
        try{
            var r=await pipe.CallLocalAsync(new{op="observe",session,seq=seq+1},ct);if(!Current||!Ok(r)){Dispose();return Denied(Status(r));}
            seq++;
            var controls=new List<object>();bool truncated=false;
            if(r.TryGetProperty("controls",out var c)&&c.ValueKind==JsonValueKind.Array){
                truncated=c.GetArrayLength()>100;
                foreach(var e in c.EnumerateArray().Take(100)){
                    if(e.ValueKind!=JsonValueKind.Object||!e.TryGetProperty("ref",out var re)||re.ValueKind!=JsonValueKind.String||re.GetString() is not {Length:32} reference||!reference.All(x=>x is >= '0' and <= '9' or >= 'a' and <= 'f')||!e.TryGetProperty("name",out var ne)||ne.ValueKind!=JsonValueKind.String||!e.TryGetProperty("actions",out var a)||a.ValueKind!=JsonValueKind.Array)continue;
                    string name=ne.GetString()??"";if(name.Length>160)name=name[..160];
                    var actions=a.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()!).Where(x=>x is "invoke" or "set_text" or "scroll_up" or "scroll_down").Distinct().ToArray();if(actions.Length==0||(actions.Any(x=>x is "scroll_up" or "scroll_down")&&!actions.All(x=>x is "scroll_up" or "scroll_down")))continue;
                    controls.Add(new{@ref=reference,name,role=actions.Any(action=>action is "scroll_up" or "scroll_down")?"Pane":actions.Contains("set_text")?"Edit":"Button",actions});
                }
            }
            return new{ok=true,status="observed",controls,truncated,singleUse=true,expiresInSeconds=30};
        }catch{Dispose();return Denied("observation_failed");}finally{Volatile.Write(ref busy,0);}
    }
    public async Task<object> ActionAsync(string reference,string kind,string? text,CancellationToken ct)
    {
        if(!Active||kind is not ("invoke" or "set_text" or "scroll_up" or "scroll_down")||(kind!="set_text"&&text is not null)||(kind=="set_text"&&text is null)||Interlocked.Exchange(ref busy,1)!=0)return Denied();
        try{
            object command=kind!="set_text"?new{op="action",session,seq=seq+1,@ref=reference,kind}:new{op="action",session,seq=seq+1,@ref=reference,kind,text};
            var r=await pipe.CallLocalAsync(command,ct);
            if(!Current||ct.IsCancellationRequested){Dispose();return Denied("outcome_unknown");}
            string status=Status(r);bool ok=Ok(r);
            if(!ok&&status=="verified_scroll"){Dispose();return Denied("outcome_unknown");}
            if(ok)seq++;else if(status is "outcome_unknown" or "target_changed" or "revoked" or "idle" or "unavailable")Dispose();
            bool verifiedScroll=ok&&(kind is "scroll_up" or "scroll_down")&&status=="verified_scroll"&&
                r.EnumerateObject().Select(x=>x.Name).Order().SequenceEqual(new[]{"mustObserveAgain","ok","status"})&&
                r.TryGetProperty("mustObserveAgain",out var again)&&again.ValueKind==JsonValueKind.True;
            if(ok&&(!Current||ct.IsCancellationRequested)){Dispose();return Denied("outcome_unknown");}
            return new{ok,status=ok?(verifiedScroll?"verified":"dispatched_unverified"):status,mustObserveAgain=true,retry=false};
        }catch(ArgumentException){return Denied("not_dispatched");}catch{Dispose();return Denied("outcome_unknown");}finally{Volatile.Write(ref busy,0);}
    }
    public async Task<bool> StopAsync(CancellationToken ct)
    {
        if(Interlocked.Exchange(ref busy,1)!=0){Dispose();return true;}
        try{if(Current)await pipe.CallLocalAsync(new{op="stop",session},ct);}
        catch{}finally{Dispose();Volatile.Write(ref busy,0);}return true;
    }
    public void Dispose(){if(Interlocked.Exchange(ref disposed,1)==0)pipe.Dispose();}
}
