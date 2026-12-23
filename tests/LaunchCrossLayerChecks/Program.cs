using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OpsDock.App;
using OpsDock.LaunchOnly;

if(args.Length!=1)throw new ArgumentException("Supply relay_fixture.mjs path");
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(50));
await using var bridge=await ChildRelay.StartAsync(Path.GetFullPath(args[0]),timeout.Token);
using var http=new HttpClient(new PipeHttp(bridge)){Timeout=Timeout.InfiniteTimeSpan};
var origin=new Uri(bridge.Ready.GetProperty("origin").GetString()!);
var binding=new PersistentDeviceBinding(origin,bridge.Ready.GetProperty("deviceId").GetString()!,bridge.Ready.GetProperty("deviceToken").GetString()!,DateTimeOffset.UtcNow.AddHours(1));
var mcpToken=bridge.Ready.GetProperty("mcp").GetString()!;
int count=0;void Check(bool ok,string name){if(!ok)throw new InvalidOperationException(name);Console.WriteLine("PASS "+name);count++;}
async Task<JsonElement> Mcp(string op,object arguments)
{
    using var req=new HttpRequestMessage(HttpMethod.Post,new Uri(origin,"/mcp"));
    req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",mcpToken);
    req.Content=new StringContent(JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="tools/call",@params=new{name="semantic_"+op,arguments}}),Encoding.UTF8,"application/json");
    using var res=await http.SendAsync(req,timeout.Token);
    if(!res.IsSuccessStatusCode)throw new InvalidOperationException("MCP fixture response unavailable");
    using var doc=JsonDocument.Parse(await res.Content.ReadAsStringAsync(timeout.Token));
    var result=doc.RootElement.GetProperty("result");
    using var value=JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
    return value.RootElement.Clone();
}
string Status(JsonElement r)=>r.GetProperty("status").GetString()!;
bool Ok(JsonElement r)=>r.GetProperty("ok").GetBoolean();
long epoch=1;
async Task Run(string url,bool pendingStop)
{
    var fake=new MockLauncher(pendingStop);using var local=new LaunchGrant(fake);
    using var localStop=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
    var caller=local.LocalArm("synthetic-current-user",url);long e=Interlocked.Increment(ref epoch);
    // These are actual native production arm/wire classes, but transport is the child process fixture.
    var paired=await PersistentDeviceClient.ArmLaunchAsync(http,binding,origin,url,e,()=>Interlocked.Read(ref epoch),localStop.Token);
    async Task<object> Dispatch(SemanticRequest q,CancellationToken ct)
    {
        if(q.SessionEpoch!=e||Volatile.Read(ref epoch)!=e||ct.IsCancellationRequested)return new{ok=false,status="access_revoked"};
        if(q.Op=="status"){var r=local.Status(caller);return new{ok=true,status=r.State,capability="launch-only",allowedUri=r.AllowedUri,frameEnabled=false};}
        if(q.Op=="start"){var r=local.Start(caller);return new{ok=r.Ok,status=r.Status};}
        if(q.Op!="open_url")return new{ok=false,status="launch_only"};
        var r2=await local.OpenAsync(caller,JsonSerializer.SerializeToUtf8Bytes(new{url=q.Url}),ct);
        return new{ok=r2.Ok,status=r2.Status,retry=false,loaded_verified=false};
    }
    Task<bool> Revoke(long bound){if(Interlocked.CompareExchange(ref epoch,bound+1,bound)==bound){local.LocalStop();localStop.Cancel();}return Task.FromResult(true);}
    var agent=new SemanticWebAgent(http,paired.AgentEndpoint,paired.AgentToken,paired.Lease,e,()=>Interlocked.Read(ref epoch),Dispatch,Revoke);
    Task loop=agent.RunAsync(localStop.Token);
    var state=await Mcp("status",new{});Check(Status(state)=="armed"&&state.GetProperty("allowedUri").GetString()==url&&!state.GetProperty("frameEnabled").GetBoolean(),"real native parser/agent status exact grant");
    Check(Status(await Mcp("start",new{}))=="active","actual native start receipt accepted by SQL");
    Check(Status(await Mcp("observe",new{}))=="denied","relay rejects observation for launch-only");
    var other=url==LaunchContract.Youtube?LaunchContract.Yandex:LaunchContract.Youtube;
    Check(Status(await Mcp("open_url",new{url=other}))=="denied"&&fake.Count==0,"wrong URL denied before native dispatch");
    if(pendingStop)
    {
        Task<JsonElement> pending=Mcp("open_url",new{url});await fake.Entered.Task.WaitAsync(timeout.Token);
        var stop=await Mcp("stop",new{});Check(Ok(stop)&&Status(stop)=="stopped","real agent Stop preempts mock native launch");
        fake.Complete.TrySetResult(true);var result=await pending;Check(!Ok(result)&&fake.Count==1,"late launch completion not delivered");
    }
    else
    {
        var result=await Mcp("open_url",new{url});Check(Ok(result)&&Status(result)=="launch_accepted"&&!result.GetProperty("loaded_verified").GetBoolean()&&!result.GetProperty("retry").GetBoolean()&&fake.Count==1&&fake.Last==url,"exact receipt crosses actual native and relay, not loaded");
        Check(Status(await Mcp("open_url",new{url}))=="denied"&&fake.Count==1,"cross-layer one-shot replay denied");
        var stop=await Mcp("stop",new{});Check(Ok(stop)&&Status(stop)=="stopped","real agent Stop receipt survives local revoke");
    }
    try{await loop.WaitAsync(timeout.Token);}catch(OperationCanceledException) when(localStop.IsCancellationRequested){}
    Check(Status(await Mcp("status",new{}))=="idle"&&fake.Count==1,"grant revoked, no further launch");
}
await Run(LaunchContract.Youtube,false);await Run(LaunchContract.Yandex,true);
Console.WriteLine($"{count} cross-layer native/relay checks passed; no OS URI launch, no network, no actual desktop.");

sealed class MockLauncher(bool hold):IUriLauncher
{
    public int Count;public string? Last;
    public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> Complete {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<bool> OpenAsync(Uri uri,CancellationToken stop){stop.ThrowIfCancellationRequested();Count++;Last=uri.AbsoluteUri;Entered.TrySetResult();return hold?Complete.Task:Task.FromResult(true);}
}
sealed class PipeHttp(ChildRelay bridge):HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
    {
        if(req.RequestUri is not {IsAbsoluteUri:true,Scheme:"https",Host:"opsdock-example.invalid"} uri||uri.Query.Length!=0)throw new InvalidOperationException("Only synthetic origin allowed");
        using var args=JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
        var r=await bridge.Call(uri.AbsolutePath,req.Headers.Authorization?.Parameter,args.RootElement.Clone(),ct);
        return new HttpResponseMessage((HttpStatusCode)r.GetProperty("status").GetInt32()){RequestMessage=req,Content=new StringContent(r.GetProperty("body").GetRawText(),Encoding.UTF8,"application/json")};
    }
}
sealed class ChildRelay:IAsyncDisposable
{
    private readonly Process process;private readonly SemaphoreSlim writer=new(1,1);
    private readonly ConcurrentDictionary<int,TaskCompletionSource<JsonElement>> waits=new();private int id;private readonly Task read;private readonly Task stderr;
    public JsonElement Ready {get;}
    private ChildRelay(Process p,JsonElement ready,Task error){process=p;Ready=ready;stderr=error;read=Read();}
    public static async Task<ChildRelay> StartAsync(string script,CancellationToken ct)
    {
        var psi=new ProcessStartInfo("node"){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};psi.ArgumentList.Add(script);
        var p=Process.Start(psi)??throw new InvalidOperationException("Node fixture unavailable");
        Task err=Task.Run(async()=>{while(await p.StandardError.ReadLineAsync() is not null){}});
        try{var line=await p.StandardOutput.ReadLineAsync(ct)??throw new InvalidOperationException("No relay fixture startup");using var doc=JsonDocument.Parse(line);if(!doc.RootElement.GetProperty("ready").GetBoolean())throw new InvalidOperationException("No ready");return new ChildRelay(p,doc.RootElement.Clone(),err);}
        catch{if(!p.HasExited)p.Kill(entireProcessTree:true);p.Dispose();throw;}
    }
    private async Task Read()
    {
        try{while(await process.StandardOutput.ReadLineAsync() is { } line){using var doc=JsonDocument.Parse(line);var r=doc.RootElement;if(waits.TryRemove(r.GetProperty("id").GetInt32(),out var waiter))waiter.TrySetResult(r.Clone());}}
        finally{foreach(var waiter in waits.Values)waiter.TrySetException(new IOException("Fixture closed"));}
    }
    public async Task<JsonElement> Call(string path,string? token,JsonElement body,CancellationToken ct)
    {
        int key=Interlocked.Increment(ref id);var signal=new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);if(!waits.TryAdd(key,signal))throw new InvalidOperationException("Duplicate fixture id");
        try{await writer.WaitAsync(ct);try{await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{id=key,path,token,body}).AsMemory(),ct);await process.StandardInput.FlushAsync(ct);}finally{writer.Release();}return await signal.Task.WaitAsync(ct);}finally{waits.TryRemove(key,out _);}
    }
    public async ValueTask DisposeAsync()
    {
        process.StandardInput.Close();try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));}catch(TimeoutException){if(!process.HasExited)process.Kill(entireProcessTree:true);}
        try{await read.WaitAsync(TimeSpan.FromSeconds(2));await stderr.WaitAsync(TimeSpan.FromSeconds(2));}catch(Exception){}
        writer.Dispose();process.Dispose();
    }
}
