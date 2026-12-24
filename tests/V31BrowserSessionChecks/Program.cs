using System.Text.Json;
using OpsDock.Browser;
static JsonElement J(object value)=>JsonSerializer.SerializeToElement(value);
static bool Ok(JsonElement r)=>r.GetProperty("ok").GetBoolean();
static string Status(JsonElement r)=>r.GetProperty("status").GetString()!;
int n=0;void Check(bool v,string label){if(!v)throw new Exception(label);Console.WriteLine("PASS "+(++n)+" "+label);}
string refId=new('a',32),badRef=new('c',32),token=new('b',32);
async Task<(BrowserConsumerSession,BrowserConsumerPipe)> Start()
{
 var p=new BrowserConsumerPipe();p.Responses.Enqueue(J(new{ok=true,session=token}));p.Responses.Enqueue(J(new{ok=true,status="active"}));
 var s=await BrowserConsumerSession.BindLocalAsync(p,new(1,1,"https://fixture.invalid/","fixture"),default);Check(await s.StartAsync(default),"start fixture");return(s,p);
}
var (session,pipe)=await Start();pipe.Responses.Enqueue(J(new{ok=true,controls=new[]{new{@ref=refId,name="Page scroll",actions=new[]{"scroll_up","scroll_down"}},new{@ref=badRef,name="invalid",actions=new[]{"scroll_down","set_text"}}}}));
var observed=J(await session.ObserveAsync(default));var controls=observed.GetProperty("controls");Check(controls.GetArrayLength()==1&&controls[0].GetProperty("role").GetString()=="Pane"&&controls[0].GetProperty("actions").GetArrayLength()==2,"exact scroll pane; mixed action rejected");
int calls=pipe.Calls.Count;Check(!Ok(J(await session.ActionAsync(refId,"scroll_down","forbidden",default)))&&pipe.Calls.Count==calls,"extra scroll text refused before pipe");Check(!Ok(J(await session.ActionAsync(refId,"eval",null,default)))&&pipe.Calls.Count==calls,"unknown kind refused");
pipe.Responses.Enqueue(J(new{ok=true,status="verified_scroll",mustObserveAgain=true}));var r=J(await session.ActionAsync(refId,"scroll_down",null,default));Check(Ok(r)&&Status(r)=="verified"&&!r.GetProperty("retry").GetBoolean(),"verified scroll exact typed receipt");var command=pipe.Calls.Last();Check(command.GetProperty("kind").GetString()=="scroll_down"&&!command.TryGetProperty("text",out _)&&command.GetProperty("seq").GetInt32()==2,"exact sequence and no text");
pipe.Responses.Enqueue(J(new{ok=true,status="verified_scroll",mustObserveAgain=true}));r=J(await session.ActionAsync(refId,"invoke",null,default));Check(Ok(r)&&Status(r)=="dispatched_unverified","invoke cannot claim verified scroll");
foreach(var forged in new[]{J(new{ok=true,status="verified_scroll",mustObserveAgain=false}),J(new{ok=true,status="verified_scroll",mustObserveAgain=true,extra="synthetic"}),J(new{ok=true,status="dispatched_unverified",mustObserveAgain=true})}){pipe.Responses.Enqueue(forged);r=J(await session.ActionAsync(refId,"scroll_down",null,default));Check(Ok(r)&&Status(r)=="dispatched_unverified","malformed scroll success is unverified");}
var(s2,p2)=await Start();var pending=new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);p2.Pending=pending;var t=s2.ActionAsync(refId,"scroll_up",null,default);await s2.StopAsync(default);pending.SetResult(J(new{ok=true,status="verified_scroll",mustObserveAgain=true}));r=J(await t);Check(!Ok(r)&&Status(r)!="verified"&&Status(r)!="verified_scroll","Stop suppresses any verified receipt");
var(s3,p3)=await Start();p3.Responses.Enqueue(J(new{ok=false,status="verified_scroll",mustObserveAgain=true}));r=J(await s3.ActionAsync(refId,"scroll_up",null,default));Check(!Ok(r)&&Status(r)=="outcome_unknown"&&!s3.Current,"inconsistent failed verification rejected");
var(s4,p4)=await Start();var late=new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);p4.Pending=late;using(var ct=new CancellationTokenSource()){var wait=s4.ActionAsync(refId,"scroll_down",null,ct.Token);ct.Cancel();late.SetResult(J(new{ok=true,status="verified_scroll",mustObserveAgain=true}));r=J(await wait);Check(!Ok(r)&&Status(r)=="outcome_unknown","cancelled action suppresses scroll verification");}
Console.WriteLine(n+" native session fixture checks passed");
namespace OpsDock.Browser{
 public sealed class BrowserConsumerPipe:IDisposable{
   public bool Current{get;private set;}=true;public Queue<JsonElement> Responses{get;}=new();public List<JsonElement> Calls{get;}=new();public TaskCompletionSource<JsonElement>? Pending{get;set;}
   public Task<JsonElement> CallLocalAsync(object command,CancellationToken ct){var value=JsonSerializer.SerializeToElement(command);var id=new string('d',32);if(!Wire.Command(JsonSerializer.SerializeToElement(new{id,command=value}),id))throw new ArgumentException("actual app wire denied");Calls.Add(value);return Pending is { } p?p.Task:Task.FromResult(Responses.Dequeue());}
   public void Dispose()=>Current=false;
 }
}
