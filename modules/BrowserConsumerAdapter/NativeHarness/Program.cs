using System.Text.Json;
using OpsDock.Browser;
using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(110));
using var transport=await BrowserConsumerPipe.ConnectAsync(ct.Token);
static bool Ok(JsonElement r)=>r.TryGetProperty("ok",out var ok)&&ok.GetBoolean();
static void Check(bool yes,string msg){if(!yes)throw new IOException(msg);}
JsonElement chosen=default;
for(int n=0;n<20;n++){
 var list=await transport.CallLocalAsync(new{op="list"},ct.Token);
 if(Ok(list)){foreach(var item in list.GetProperty("tabs").EnumerateArray())if(item.GetProperty("url").GetString()=="http://127.0.0.1:8767/BrowserConsumerQA.html"){chosen=item;break;}}
 if(chosen.ValueKind==JsonValueKind.Object)break;await Task.Delay(500,ct.Token);
}
Check(chosen.ValueKind==JsonValueKind.Object,"fixture tab missing");
var bound=await transport.CallLocalAsync(new{op="bind",tabId=chosen.GetProperty("id").GetInt32(),windowId=chosen.GetProperty("windowId").GetInt32(),url=chosen.GetProperty("url").GetString()},ct.Token);
Check(Ok(bound),"bind failed");string session=bound.GetProperty("session").GetString()!;
Check(Ok(await transport.CallLocalAsync(new{op="start",session},ct.Token)),"start failed");
var obs=await transport.CallLocalAsync(new{op="observe",session,seq=1},ct.Token);Check(Ok(obs),"observe failed");
string? add=null;bool zero=false;
foreach(var el in obs.GetProperty("controls").EnumerateArray()){
 string? name=el.GetProperty("name").GetString();if(name=="Add")add=el.GetProperty("ref").GetString();if(name=="Counter: 0")zero=true;
}
Check(add!=null&&zero,"fixture initial state");
var act=await transport.CallLocalAsync(new{op="action",session,seq=2,@ref=add,kind="invoke"},ct.Token);Check(Ok(act),"invoke failed");
var replay=await transport.CallLocalAsync(new{op="action",session,seq=2,@ref=add,kind="invoke"},ct.Token);Check(!Ok(replay),"replay unexpectedly accepted");
var after=await transport.CallLocalAsync(new{op="observe",session,seq=3},ct.Token);Check(Ok(after),"after observe failed");
Check(after.GetProperty("controls").EnumerateArray().Any(el=>el.GetProperty("name").GetString()=="Counter: 1"),"counter not 1");
Check(Ok(await transport.CallLocalAsync(new{op="stop",session},ct.Token)),"stop failed");
Check(!Ok(await transport.CallLocalAsync(new{op="observe",session,seq=4},ct.Token)),"post-stop accepted");
Console.WriteLine("PASS consumer adapter native browser: local list/bind, observe counter 0, one invoke, replay refused, counter 1, Stop, no toolbar click");
