using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.IO;
using System.Windows.Threading;
using OpsDock.Infrastructure;

namespace OpsDock.App;

// One current-user pipe per application profile. The persistent connection ID
// is not authorization. Scope grants and all references remain ephemeral.
internal sealed class SemanticConnectionHost : IAsyncDisposable
{
    private readonly Dispatcher dispatcher;
    private readonly CancellationTokenSource lifetime=new();
    private readonly SemanticPipeEndpoint endpoint;
    private SemanticControlWindow? panel;
    private long epoch;
    private int disposed;
    private int webPairing;
    private readonly object helperGate=new();
    private int helperPid;
    private long helperBirth,helperSeen;
    internal bool LocalHelperConnected
    {
        get
        {
            lock(helperGate)
            {
                if(helperSeen==0||Stopwatch.GetElapsedTime(helperSeen)>=TimeSpan.FromSeconds(12))return false;
                try{using var p=Process.GetProcessById(helperPid);return !p.HasExited&&p.StartTime.ToUniversalTime().Ticks==helperBirth;}
                catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
            }
        }
    }
    private bool ObserveHelper(NamedPipeServerStream pipe)
    {
        if(lifetime.IsCancellationRequested||!OperatingSystem.IsWindows()||
           !GetNamedPipeClientProcessId(pipe.SafePipeHandle,out uint pid)||pid==0||pid>int.MaxValue)return false;
        try
        {
            using var p=Process.GetProcessById((int)pid);
            using var own=Process.GetCurrentProcess();
            string expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"SemanticMcp","OpsDock.SemanticMcp.exe"));
            string? actual=p.MainModule?.FileName;
            if(p.HasExited||p.SessionId!=own.SessionId||actual is null||
               !string.Equals(Path.GetFullPath(actual),expected,StringComparison.OrdinalIgnoreCase))return false;
            long birth=p.StartTime.ToUniversalTime().Ticks;
            lock(helperGate){helperPid=(int)pid;helperBirth=birth;helperSeen=Stopwatch.GetTimestamp();}
            return true;
        }
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or NotSupportedException)
        {return false;}
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint pid);
    internal string PipeName=>endpoint.Name;
    internal string ConfigPath {get;}
    internal long Epoch=>Interlocked.Read(ref epoch);

    internal SemanticConnectionHost(Dispatcher dispatcher)
    {
        this.dispatcher=dispatcher;
        ConfigPath=Path.Combine(AppPaths.DataDirectory,"semantic-connection.json");
        var name=SemanticConnectionConfig.GetOrCreate(ConfigPath);
        endpoint=new SemanticPipeEndpoint(DispatchAsync,lifetime.Token,
            ()=>Volatile.Read(ref panel)?.ConnectionAuthorized()??true,
            ()=>Volatile.Read(ref panel)?.ConnectionFrameEnabled()??false,
            ()=>Volatile.Read(ref panel)?.ConnectionFrameEpoch()??0,
            pipeName:name,sessionGeneration:()=>Epoch,helperHealth:ObserveHelper);
    }

    internal void Attach(SemanticControlWindow next)
    {
        Volatile.Write(ref panel,next);
        Advance();
    }
    internal void Detach(SemanticControlWindow current)
    {
        if(ReferenceEquals(Volatile.Read(ref panel),current))
        {Volatile.Write(ref panel,null);Advance();}
    }
    internal void Advance()=>Interlocked.Increment(ref epoch);

    // Called only by an explicit local pairing UI for the currently armed
    // ChatGPT share. No connection is opened at application startup.
    internal Task RunWebPairingAsync(Uri endpoint, string agentToken, string lease, CancellationToken localStop)
    {
        dispatcher.VerifyAccess();
        if(panel is not {HasRemoteShare:true}||!panel.ConnectionAuthorized())
            throw new InvalidOperationException("Arm a local share before pairing.");
        if(Interlocked.CompareExchange(ref webPairing,1,0)!=0)throw new InvalidOperationException("Web pairing already active.");
        return RunWebLeaseAsync(endpoint,agentToken,lease,Epoch,localStop);
    }

#if OPSDOCK_CONSUMER_VALIDATION
    internal Task RunWebPairingForQaAsync(Uri endpoint,string agent,string lease,CancellationToken stop,System.Net.Http.HttpClient syntheticHttp)
    {
        dispatcher.VerifyAccess();
        if(panel is not {HasRemoteShare:true}||!panel.ConnectionAuthorized())
            throw new InvalidOperationException("Arm fixture share before QA pairing.");
        if(Interlocked.CompareExchange(ref webPairing,1,0)!=0)throw new InvalidOperationException("Web pairing already active.");
        return RunWebLeaseAsync(endpoint,agent,lease,Epoch,stop,syntheticHttp);
    }
#endif
    private async Task RunWebLeaseAsync(Uri endpoint,string agent,string lease,long boundEpoch,CancellationToken localStop,System.Net.Http.HttpClient? testHttp=null)
    {
        try
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(localStop,lifetime.Token);
            using var http=testHttp??SemanticWebAgent.NewClient();
            var bridge=new SemanticWebAgent(http,endpoint,agent,lease,boundEpoch,()=>Epoch,
                (request,ct)=>dispatcher.InvokeAsync(()=>RouteBoundWebAsync(request,boundEpoch,ct)).Task.Unwrap(),
                e=>dispatcher.InvokeAsync(()=>RevokeWebAsync(e)).Task.Unwrap());
            await bridge.RunAsync(linked.Token);
        }
        finally {Interlocked.Exchange(ref webPairing,0);}
    }

    private async Task<object> RouteBoundWebAsync(SemanticRequest request,long boundEpoch,CancellationToken ct)
    {
        if(Epoch!=boundEpoch||ct.IsCancellationRequested||panel is not {HasRemoteShare:true})
            return SemanticPipeEndpoint.Error("access_revoked");
        return await RouteAsync(request with {SessionEpoch=boundEpoch},ct);
    }

    private async Task<bool> RevokeWebAsync(long boundEpoch)
    {
        if(Epoch!=boundEpoch||panel is not {HasRemoteShare:true})return true;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        _=await RouteAsync(new SemanticRequest("stop"){SessionEpoch=boundEpoch},deadline.Token);
        return Epoch!=boundEpoch||panel is not {HasRemoteShare:true};
    }

    private Task<object> DispatchAsync(SemanticRequest request,CancellationToken token)=>
        dispatcher.InvokeAsync(()=>RouteAsync(request,token)).Task.Unwrap();

    private async Task<object> RouteAsync(SemanticRequest request,CancellationToken token)
    {
        if(token.IsCancellationRequested||lifetime.IsCancellationRequested)
            return SemanticPipeEndpoint.Error("offline");
        // Even a queued Stop cannot revoke a newer locally armed share.
        if(request.Op!="status"&&request.SessionEpoch!=Epoch)
            return SemanticPipeEndpoint.Error("access_revoked");
        var current=Volatile.Read(ref panel);
        if(current is null||!current.HasRemoteShare)
        {
            if(request.Op is "status" or "stop")
                return new {ok=true,status="idle",frameEnabled=false};
            return SemanticPipeEndpoint.Error(request.Op=="start"?"remote_start_not_armed":"access_revoked");
        }
        return await current.RouteEndpointAsync(request,token);
    }

    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        Advance();
        lifetime.Cancel();
        Volatile.Write(ref panel,null);
        await endpoint.DisposeAsync();
        lifetime.Dispose();
    }
}
