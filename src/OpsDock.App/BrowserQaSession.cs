using System.Diagnostics;

namespace OpsDock.App;
// Fixed synthetic QA tab only. The transport is locally selected and authenticated.
internal interface IBrowserQaTransport:IDisposable
{
    bool Current {get;}
    Task<int> ObserveAsync(CancellationToken token);
    Task<int> ClickAsync(CancellationToken token);
    Task<bool> StopAsync(CancellationToken token);
}
internal readonly record struct BrowserQaResult(bool Ok,string Status,int? Count=null,string? Ref=null);
internal sealed class BrowserQaSession(IBrowserQaTransport transport):IDisposable
{
    private readonly CancellationTokenSource life=new();
    private readonly object gate=new();
    private int disposed,stage,busy;
    private string? reference;private long observedAt;
    internal bool Current=>Volatile.Read(ref disposed)==0&&transport.Current;
    internal bool Active=>Current&&Volatile.Read(ref stage)>0;
    internal bool Start(){lock(gate){if(!Current||stage!=0)return false;stage=1;return true;}}
    private static BrowserQaResult No(string why)=>new(false,why);
    internal async Task<BrowserQaResult> ObserveAsync(CancellationToken token)
    {
        int expected;
        lock(gate){if(!Current||token.IsCancellationRequested||busy!=0||stage is not (1 or 3))return No("denied");busy=1;expected=stage==1?0:1;}
        try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(life.Token,token);timeout.CancelAfter(TimeSpan.FromSeconds(8));int count=await transport.ObserveAsync(timeout.Token);lock(gate){if(!Current||timeout.IsCancellationRequested||count!=expected){Dispose();return No("observation_failed");}stage=expected==0?2:4;reference=expected==0?Guid.NewGuid().ToString("N"):null;observedAt=Stopwatch.GetTimestamp();return new(true,"observed",count,reference);}}
        catch(Exception){Dispose();return No("observation_failed");}finally{lock(gate)busy=0;}
    }
    internal async Task<BrowserQaResult> InvokeAsync(string requested,string kind,CancellationToken token)
    {
        lock(gate){if(!Current||token.IsCancellationRequested||busy!=0||stage!=2||kind!="invoke"||reference is null||requested!=reference||Stopwatch.GetElapsedTime(observedAt)>=TimeSpan.FromSeconds(30))return No("denied");reference=null;busy=1;stage=3;}
        try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(life.Token,token);timeout.CancelAfter(TimeSpan.FromSeconds(8));if(!Current||timeout.IsCancellationRequested){Dispose();return No("access_revoked");}int count=await transport.ClickAsync(timeout.Token);if(!Current||timeout.IsCancellationRequested||count!=1){Dispose();return No("outcome_unknown");}return new(true,"dispatched_unverified");}
        catch(Exception){Dispose();return No("outcome_unknown");}finally{lock(gate)busy=0;}
    }
    internal async Task<bool> StopAsync(CancellationToken token)
    {
        bool orderly;lock(gate){orderly=Current&&stage==4&&busy==0;reference=null;if(orderly)busy=1;}
        try{if(orderly){using var timeout=CancellationTokenSource.CreateLinkedTokenSource(life.Token,token);timeout.CancelAfter(TimeSpan.FromSeconds(2));_ = await transport.StopAsync(timeout.Token);}}
        catch(Exception){}finally{Dispose();}return true; // Local capability revoked even if transport receipt missing.
    }
    public void Dispose(){if(Interlocked.Exchange(ref disposed,1)!=0)return;try{life.Cancel();}catch{}transport.Dispose();}
}
