using System.Text;
using System.Text.Json;
using OpsDock.LaunchOnly;

int n=0;
void Check(bool ok,string name){if(!ok)throw new InvalidOperationException(name);Console.WriteLine("PASS "+name);n++;}
byte[] Args(string url)=>JsonSerializer.SerializeToUtf8Bytes(new {url});
byte[] B(string value)=>Encoding.UTF8.GetBytes(value);
var fake=new Fake();var time=new TestClock();using var grant=new LaunchGrant(fake,time);var router=new LaunchToolBroker(grant);
var empty=B("{}");
var absent=new Caller("other","missing",0);
Check(grant.Status(absent).State=="idle"&&!grant.Start(absent).Ok&&!(await grant.OpenAsync(absent,Args(LaunchContract.Youtube))).Ok&&fake.Count==0,"idle/offline or no launch grant denies");
var a=grant.LocalArm("fixture-user",LaunchContract.Youtube);
Check(grant.Status(a).State=="armed"&&grant.Status(a).AllowedUri==LaunchContract.Youtube,"local exact grant only");
Check(!(await grant.OpenAsync(a,Args(LaunchContract.Youtube))).Ok&&fake.Count==0,"armed not active denies");
Check(!grant.Start(a with {Subject="other"}).Ok&&!grant.Start(a with {Lease="wrong"}).Ok&&!grant.Start(a with {Epoch=a.Epoch+1}).Ok&&grant.Status(a with {Subject="other"}).AllowedUri is null,"cross-subject/lease/epoch denied and no URI leaked");
Check(grant.Start(a).Ok,"matching locally armed start");
Check(!(await grant.OpenAsync(a,Args(LaunchContract.Yandex))).Ok&&fake.Count==0,"second domain not in grant");
foreach(var u in new[]{"http://www.youtube.com/","file:///x","javascript:alert(1)","ms-settings:","https://www.youtube.com@evil.invalid/","https://www.youtube.com.evil.invalid/","https://music.yandex.ru:444/","https://www.youtube.com:443/","https://www.youtube.com/?x=1","https://www.youtube.com/#x","https://www.youtube.com/%2f","https://127.0.0.1/","https://localhost/","https://ｗｗｗ.youtube.com/"," https://www.youtube.com/","https://www.youtube.com/\n","https://www.youtube.com/path"})
    Check(!(await grant.OpenAsync(a,Args(u))).Ok&&fake.Count==0,"reject "+u.Replace("\n","[newline]"));
foreach(var json in new[]{"{}","[]","null","{\"url\":\"https://www.youtube.com/\",\"url\":\"https://www.youtube.com/\"}","{\"url\":\"https://www.youtube.com/\",\"ref\":\"x\"}","{\"url\":null}"})
    Check(!(await grant.OpenAsync(a,B(json))).Ok&&fake.Count==0,"reject invalid schema");
Check(((LaunchReply)await router.CallAsync(a,"semantic_action",empty)).Status=="unsupported"&&((LaunchReply)await router.CallAsync(a,"semantic_frame",empty)).Status=="unsupported"&&((LaunchReply)await router.CallAsync(a,"semantic_observe",empty)).Status=="unsupported","launch-only no window/control/frame tools");
Check(((LaunchReply)await router.CallAsync(a,"semantic_start",B("{\"scope\":\"desktop\"}"))).Status=="invalid_arguments","cannot widen scope in start");
var first=(LaunchReply)await router.CallAsync(a,LaunchContract.ToolName,Args(LaunchContract.Youtube));
Check(first.Ok&&first.Status=="launch_accepted"&&!first.LoadedVerified&&!first.Retry&&fake.Count==1&&fake.Last==LaunchContract.Youtube,"YouTube exactly one accepted URI, never verified loaded");
Check(!(await grant.OpenAsync(a,Args(LaunchContract.Youtube))).Ok&&fake.Count==1&&!grant.Start(a).Ok,"replay and restart denied");
Check(grant.Stop(a).Ok&&grant.Status(a).State=="idle"&&!(await grant.OpenAsync(a,Args(LaunchContract.Youtube))).Ok&&fake.Count==1,"Stop removes grant");
var b=grant.LocalArm("fixture-user",LaunchContract.Yandex);
Check(b.Lease!=a.Lease&&b.Epoch>a.Epoch&&!grant.Stop(a).Ok&&grant.Status(b).State=="armed","new local epoch/lease old stop denied");
Check(grant.Start(b).Ok&&(await grant.OpenAsync(b,Args(LaunchContract.Yandex))).Status=="launch_accepted"&&fake.Last==LaunchContract.Yandex&&fake.Count==2,"Yandex allowed exact URI");
var c=grant.LocalArm("fixture-user",LaunchContract.Youtube);grant.Start(c);time.Advance(TimeSpan.FromMinutes(3));
Check(grant.Status(c).State=="idle"&&!(await grant.OpenAsync(c,Args(LaunchContract.Youtube))).Ok&&fake.Count==2&&grant.Stop(c).Ok,"expiry denies dispatch and allows matching stop");
var d=grant.LocalArm("fixture-user",LaunchContract.Youtube);grant.Start(d);grant.LocalStop();
Check(!(await grant.OpenAsync(d,Args(LaunchContract.Youtube))).Ok&&fake.Count==2,"local Stop before dispatch");
var e=grant.LocalArm("fixture-user",LaunchContract.Youtube);grant.Start(e);using var canceled=new CancellationTokenSource();canceled.Cancel();
Check(!(await grant.OpenAsync(e,Args(LaunchContract.Youtube),canceled.Token)).Ok&&fake.Count==2,"canceled request before dispatch");
fake.Result=false;var f=grant.LocalArm("fixture-user",LaunchContract.Youtube);grant.Start(f);
var refused=await grant.OpenAsync(f,Args(LaunchContract.Youtube));
Check(!refused.Ok&&refused.Status=="launch_refused"&&!refused.LoadedVerified&&!refused.Retry&&fake.Count==3&&!(await grant.OpenAsync(f,Args(LaunchContract.Youtube))).Ok,"OS false is refusal and consumed");
fake.Throws=true;var h=grant.LocalArm("fixture-user",LaunchContract.Youtube);grant.Start(h);
var unknown=await grant.OpenAsync(h,Args(LaunchContract.Youtube));
Check(!unknown.Ok&&unknown.Status=="outcome_unknown"&&!unknown.Retry&&fake.Count==4&&!(await grant.OpenAsync(h,Args(LaunchContract.Youtube))).Ok,"launcher exception unknown no retry");
fake.Throws=false;fake.Pending=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var i=grant.LocalArm("fixture-user",LaunchContract.Youtube);grant.Start(i);
var pend=grant.OpenAsync(i,Args(LaunchContract.Youtube));
Check(fake.Count==5&&!(await grant.OpenAsync(i,Args(LaunchContract.Youtube))).Ok,"concurrent duplicate consumes once");
Check(grant.Stop(i).Ok&&grant.Status(i).State=="idle","Stop can revoke while pending");
fake.Pending.TrySetResult(true);var late=await pend;
Check(!late.Ok&&late.Status=="outcome_unknown"&&!late.LoadedVerified&&!late.Retry,"late accepted result withheld after Stop");
fake.Pending=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var j=grant.LocalArm("fixture-user",LaunchContract.Youtube);grant.Start(j);var old=grant.OpenAsync(j,Args(LaunchContract.Youtube));
var k=grant.LocalArm("fixture-user",LaunchContract.Yandex);fake.Pending.TrySetResult(true);
Check(!(await old).Ok&&!grant.Stop(j).Ok&&grant.Status(k).State=="armed","rearm cancels old in-flight epoch and stale stop cannot revoke new");
var tool=JsonSerializer.SerializeToElement(LaunchToolBroker.ToolDefinition);
Check(tool.GetProperty("name").GetString()==LaunchContract.ToolName&&tool.GetProperty("inputSchema").GetProperty("properties").GetProperty("url").GetProperty("enum").GetArrayLength()==2&&!tool.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean(),"bounded schema exact two URLs");
Check(((LaunchReply)await router.CallAsync(k,"local_arm",empty)).Status=="unsupported","no remote arm tool");
Console.WriteLine($"{n} launch-only checks passed; no OS launcher or desktop was used.");
sealed class Fake:IUriLauncher
{
 public int Count;public string? Last;public bool Result=true,Throws;public TaskCompletionSource<bool>? Pending;
 public Task<bool> OpenAsync(Uri uri,CancellationToken stop){stop.ThrowIfCancellationRequested();Count++;Last=uri.AbsoluteUri;if(Throws)throw new IOException("fixture");return Pending?.Task??Task.FromResult(Result);}
}
sealed class TestClock:TimeProvider
{
 private DateTimeOffset now=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>now;public void Advance(TimeSpan span)=>now+=span;
}
