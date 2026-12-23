using System.Text;
using System.Text.Json;
using OpsDock.AppLaunchPrototype;
int passed=0;
void Check(bool condition,string name){if(!condition)throw new Exception(name);passed++;Console.WriteLine("PASS "+name);}
const string App="Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
string select=AppLaunchContract.NewId();
byte[] Args(string id)=>JsonSerializer.SerializeToUtf8Bytes(new{app_id=id});
foreach(var bad in new[]{"{}","[]","{\"app_id\":1}","{\"app_id\":\"abc\"}","{\"app_id\":\""+new string('a',64)+"\",\"path\":\"cmd.exe\"}","{\"app_id\":\""+new string('a',64)+"\",\"app_id\":\""+new string('b',64)+"\"}","{\"app_id\":\""+new string('A',64)+"\"}","{\"app_id\":\""+new string('a',64)+"\",\"arguments\":\"/c\"}"})
 Check(!AppLaunchContract.TryArgs(Encoding.UTF8.GetBytes(bad),out _),"strict args rejects "+bad[..Math.Min(40,bad.Length)]);
Check(AppLaunchContract.TryArgs(Args(select),out var id)&&id==select,"opaque app id");
Check(AppLaunchContract.IsPackagedAumid(App),"registered packaged AUMID shape");
foreach(var bad in new[]{"cmd.exe","shell:AppsFolder\\x","C:\\Windows\\explorer.exe","https://example.com","App!App","Microsoft.WindowsCalculator_8wekyb3d8bbwe!App --evil"})
 Check(!AppLaunchContract.IsPackagedAumid(bad),"invalid AUMID "+bad);
string[] roots=[@"C:\Program Files",@"C:\Program Files (x86)"];const string win=@"C:\Windows";
bool Safe(string p)=>AppLaunchContract.IsSafeClassicPath(p,roots,win);
Check(Safe(@"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE"),"registered classic EXCEL path policy");
Check(Safe(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"),"classic Edge path policy");
Check(Safe(@"C:\Windows\explorer.exe"),"known Windows GUI path");
foreach(var bad in new[]{@"C:\Windows\System32\cmd.exe",@"C:\Windows\System32\powershell.exe",@"C:\Program Files\Malicious\excel.exe",@"C:\Program Files\Generic\rundll32.exe",@"\\server\share\notepad.exe",@"C:\Users\TEMP\notepad.exe",@"C:\Program Files\..\Windows\explorer.exe",@"C:\Program Files\Google\Chrome\Application\chrome.exe:payload",@"C:\Program Files\Google\Chrome\Application\chrome.exe ",@"C:\Program FilesX\Google\Chrome\Application\chrome.exe",@"C:\Windows\Temp\explorer.exe",@"C:\Windows\notepad.bat"})
 Check(!Safe(bad),"classic path rejected "+bad);
var catalog=new FakeCatalog(select,new(AppKind.RegisteredPackage,"Calculator",App));
var launcher=new FakeLauncher();
var time=new FixtureClock();
using var grant=new AppLaunchGrant(catalog,launcher,time);
var caller=(await grant.LocalArmAsync("user-a",select))!;
var status=grant.Status(caller);
Check(status.State=="armed"&&AppLaunchContract.IsId(status.AppId)&&status.AppName=="Calculator"&&status.AppId!=select,"only selected app public metadata");
string json=JsonSerializer.Serialize(status);
Check(!json.Contains(App)&&!json.Contains(select)&&!json.Contains(caller.Lease),"no raw identity/lease/catalog id in status");
Check(grant.Status(caller with{Subject="user-b"}).State=="idle","wrong caller hidden");
Check(!(await grant.OpenAsync(caller,Args(status.AppId!))).Ok&&launcher.Prepares==0,"cannot open before start");
Check(grant.Start(caller).Ok,"start local grant");
Check(!(await grant.OpenAsync(caller,Args(AppLaunchContract.NewId()))).Ok&&launcher.Prepares==0,"wrong ID refused without dispatch");
var reply=await grant.OpenAsync(caller,Args(status.AppId!));
Check(reply.Ok&&reply.Status=="launch_accepted"&&!reply.OpenedVerified&&!reply.Retry&&launcher.Dispatches==1,"one typed acceptance not verified opened");
Check(launcher.Last?.Identity==App,"launcher receives only local resolved target");
Check(!(await grant.OpenAsync(caller,Args(status.AppId!))).Ok&&launcher.Dispatches==1,"replay denied");
Check(grant.Stop(caller).Ok&&grant.Status(caller).State=="idle","Stop invalidates");
Check(!(await grant.OpenAsync(caller,Args(status.AppId!))).Ok,"old grant stale");
caller=(await grant.LocalArmAsync("user-a",select))!;status=grant.Status(caller);
Check(grant.Start(caller).Ok,"fresh start");
time.Now=time.Now.AddMinutes(3);
Check(!(await grant.OpenAsync(caller,Args(status.AppId!))).Ok,"expiry denies");
caller=(await grant.LocalArmAsync("user-a",select))!;status=grant.Status(caller);grant.Start(caller);
launcher.Unavailable=true;
Check((await grant.OpenAsync(caller,Args(status.AppId!))).Status=="app_unavailable","removed/changed local app denied");
Check(!(await grant.OpenAsync(caller,Args(status.AppId!))).Ok,"failed attempt cannot retry");
launcher.Unavailable=false;
caller=(await grant.LocalArmAsync("user-a",select))!;status=grant.Status(caller);grant.Start(caller);
launcher.Pending=new TaskCompletionSource<IPreparedAppLaunch?>(TaskCreationOptions.RunContinuationsAsynchronously);
var pending=grant.OpenAsync(caller,Args(status.AppId!));
Check(grant.Stop(caller).Ok,"Stop while verification pending");
Check((await pending).Status=="outcome_unknown","Stop returns unknown without dispatch");
var late=new FakePrepared(launcher);launcher.Pending.SetResult(late);
for(int i=0;i<20&&!late.Disposed;i++)await Task.Delay(10);
Check(late.Disposed&&launcher.Dispatches==1,"late handle disposed no app dispatch");
launcher.Pending=null;
caller=(await grant.LocalArmAsync("user-a",select))!;status=grant.Status(caller);grant.Start(caller);
launcher.FailDispatch=true;
Check((await grant.OpenAsync(caller,Args(status.AppId!))).Status=="outcome_unknown","unknown dispatch no false success");
Check(!(await grant.OpenAsync(caller,Args(status.AppId!))).Ok,"unknown no auto retry");
launcher.FailDispatch=false;
Check(await grant.LocalArmAsync("user-a",AppLaunchContract.NewId()) is null,"no arbitrary local choice");
catalog.Pending=new TaskCompletionSource<AppTarget?>(TaskCreationOptions.RunContinuationsAsynchronously);
var arm=grant.LocalArmAsync("user-a",select);grant.LocalStop();catalog.Pending.SetResult(catalog.Target);
Check(await arm is null,"Stop during catalog resolution cannot revive grant");
catalog.Pending=null;
using var session=new AppLaunchSession(catalog,launcher,time);
var prepared=await session.PrepareLocalAsync("bound-user",select,17);
Check(prepared.State=="armed","host local preparation");
async Task<JsonElement> Route(object value,long epoch=17,bool auth=true)=>JsonSerializer.SerializeToElement(await session.RouteAsync(JsonSerializer.SerializeToUtf8Bytes(value),epoch,auth));
bool Ok(JsonElement e)=>e.GetProperty("ok").GetBoolean();
Check(!Ok(await Route(new{op="status"},16)),"host stale epoch rejected");
Check(!Ok(await Route(new{op="status"},17,false)),"host caller not authenticated");
Check(Ok(await Route(new{op="status"})),"status selected app");
Check(!Ok(await Route(new{op="open_app",app_id=prepared.AppId})),"host start required");
Check(!Ok(await Route(new{op="observe"})),"no ordinary window operations");
Check(Ok(await Route(new{op="start"})),"host start");
Check(!Ok(await Route(new{op="open_app",app_id=prepared.AppId,path="cmd"})),"host extra path refused");
var launched=await Route(new{op="open_app",app_id=prepared.AppId});
Check(Ok(launched)&&!launched.GetProperty("opened_verified").GetBoolean(),"host dispatch receipt not visual proof");
Check(!Ok(await Route(new{op="open_app",app_id=prepared.AppId})),"host replay denied");
Check(Ok(await Route(new{op="stop"})),"host stop");
Check(!Ok(await Route(new{op="status"})),"host idle after stop");
prepared=await session.PrepareLocalAsync("bound-user",select,18);
session.Revoke();
Check(!Ok(await Route(new{op="start"},18)),"local revoke blocks host");
Console.WriteLine(passed+" app launch synthetic checks passed; no actual process or COM calls");

sealed class FixtureClock:TimeProvider{public DateTimeOffset Now=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>Now;}
sealed class FakeCatalog(string id,AppTarget target):ILocalAppCatalog
{
 public AppTarget Target=target;public TaskCompletionSource<AppTarget?>? Pending;
 public Task<AppTarget?> ResolveLocalAsync(string catalogId,CancellationToken stop)=>Pending?.Task??Task.FromResult(catalogId==id?Target:null);
}
sealed class FakeLauncher:IAppLauncher
{
 public int Prepares,Dispatches;public bool Unavailable,FailDispatch;public AppTarget? Last;public TaskCompletionSource<IPreparedAppLaunch?>? Pending;
 public Task<IPreparedAppLaunch?> PrepareAsync(AppTarget target,CancellationToken stop)
 {Prepares++;Last=target;return Pending?.Task??Task.FromResult<IPreparedAppLaunch?>(Unavailable?null:new FakePrepared(this));}
}
sealed class FakePrepared(FakeLauncher launcher):IPreparedAppLaunch
{
 public bool Disposed;
 public bool Dispatch(CancellationToken stop){stop.ThrowIfCancellationRequested();launcher.Dispatches++;if(launcher.FailDispatch)throw new Exception("fixture");return true;}
 public void Dispose()=>Disposed=true;
}
