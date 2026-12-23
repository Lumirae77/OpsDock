using System.Text.Json;
namespace OpsDock.AppLaunchPrototype;

// The host owns authentication/epoch and must call Revoke on global Stop,
// mode switch, disconnect, expiry or window close. No remote arming route.
public sealed class AppLaunchSession(ILocalAppCatalog catalog,IAppLauncher launcher,TimeProvider? clock=null):IDisposable
{
    private readonly AppLaunchGrant grant=new(catalog,launcher,clock);
    private readonly object gate=new();
    private AppCaller? caller;
    private long epoch;
    private long generation;
    public async Task<AppStatus> PrepareLocalAsync(string subject,string catalogId,long hostEpoch,CancellationToken stop=default)
    {
        long stamp;Task<AppCaller?> pending;
        lock(gate){caller=null;epoch=hostEpoch;stamp=++generation;grant.LocalStop();pending=grant.LocalArmAsync(subject,catalogId,stop);}
        var next=await pending.ConfigureAwait(false);
        lock(gate)
        {
            if(stamp!=generation||next is null||stop.IsCancellationRequested)
                return new("idle");
            caller=next;
            return grant.Status(next);
        }
    }
    public AppStatus LocalStatus()
    {
        lock(gate)return caller is {} c?grant.Status(c):new("idle");
    }
    public async Task<object> RouteAsync(ReadOnlyMemory<byte> wire,long stampedHostEpoch,bool authorized,CancellationToken stop=default)
    {
        if(wire.Length is <2 or >512)return Denied("malformed");
        string op;string? id=null;
        try{
            using var doc=JsonDocument.Parse(wire,new JsonDocumentOptions{MaxDepth=2});
            var x=doc.RootElement;
            if(x.ValueKind!=JsonValueKind.Object||!x.TryGetProperty("op",out var o)||o.ValueKind!=JsonValueKind.String)return Denied("malformed");
            op=o.GetString()!;
            int count=x.EnumerateObject().Count();
            if(op=="open_app"){
                if(count!=2||!x.TryGetProperty("app_id",out var a)||a.ValueKind!=JsonValueKind.String||!AppLaunchContract.IsId(id=a.GetString()))return Denied("malformed");
            }else if(count!=1)return Denied("malformed");
        }catch(Exception e)when(e is JsonException or InvalidOperationException){return Denied("malformed");}
        AppCaller c;
        lock(gate){
            if(!authorized||stop.IsCancellationRequested||epoch!=stampedHostEpoch||caller is null)return Denied("access_revoked");
            c=caller;
            if(op=="status"){
                var s=grant.Status(c);
                return s.State=="idle"?Denied("idle"):new{ok=true,status=s.State,app_id=s.AppId,app_name=s.AppName};
            }
            if(op=="start"){
                var s=grant.Start(c);return new{ok=s.Ok,status=s.Status};
            }
            if(op=="stop"){
                var s=grant.Stop(c);caller=null;++generation;return new{ok=s.Ok,status=s.Status};
            }
            if(op!="open_app")return Denied("app_launch_only");
        }
        var result=await grant.OpenAsync(c,JsonSerializer.SerializeToUtf8Bytes(new{app_id=id}),stop).ConfigureAwait(false);
        lock(gate){
            if(caller!=c||epoch!=stampedHostEpoch||stop.IsCancellationRequested)return new{ok=false,status="outcome_unknown",retry=false,opened_verified=false};
            return new{ok=result.Ok,status=result.Status,retry=false,opened_verified=false};
        }
    }
    private static object Denied(string status)=>new{ok=false,status};
    public void Revoke(){lock(gate){caller=null;++generation;grant.LocalStop();}}
    public void Dispose(){Revoke();grant.Dispose();}
}
