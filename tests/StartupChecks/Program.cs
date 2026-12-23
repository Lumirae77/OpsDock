using OpsDock.App.Services;
int n=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);n++;Console.WriteLine("PASS "+name);}
const string path=@"C:\Program Files\OpsDock\OpsDock.App.exe";
const string old=@"C:\Old\OpsDock.exe";
var exact=StartupRegistration.CommandFor(path);
Check(exact=="\""+path+"\" --windows-startup","exact quoted app-only command");
foreach(var p in new string?[]{null,"", "dotnet.exe",@"C:\Windows\cmd.exe",@"\\server\share\OpsDock.exe",@"C:\x\..\OpsDock.exe",@"C:\x\OpsDock.exe:stream",@"C:\x\OpsDock.exe ","C:\\bad\"\\OpsDock.exe"})
 Check(StartupRegistration.CommandFor(p) is null,"reject non-owned path");
Check(StartupRegistration.CommandFor(@"C:\"+new string('x',260)+@"\OpsDock.exe") is null,"Run command length limit");
var store=new FakeStore();var setting=new StartupRegistration(store,path);
Check(setting.Read()==StartupState.Disabled&&store.Writes==0,"default off and read-only");
Check(setting.TrySet(false)&&store.Writes==0,"unchanged off no write");
Check(setting.TrySet(true)&&store.Value==exact&&store.Writes==1,"explicit enable writes one entry");
Check(setting.Read()==StartupState.Enabled&&store.Writes==1,"read actual state");
Check(setting.TrySet(true)&&store.Writes==1,"unchanged on no write");
Check(setting.TrySet(false)&&store.Value is null&&store.Writes==2,"explicit off deletes only owned entry");
store.Value=StartupRegistration.CommandFor(old);
Check(setting.Read()==StartupState.PreviousBuild,"previous build detected");
Check(setting.TrySet(true)&&store.Value==exact&&store.Writes==3,"explicit reenable updates path");
store.Value="C:\\Windows\\cmd.exe /c other";
Check(setting.Read()==StartupState.Conflict,"foreign entry detected");
Check(!setting.TrySet(false)&&!setting.TrySet(true)&&store.Writes==3,"never overwrite/delete foreign value");
store.Value=null;store.Deny=true;
Check(!setting.TrySet(true)&&store.Value is null&&store.Writes==3,"failure leaves state untouched");
store.Deny=false;store.Race=true;
Check(!setting.TrySet(true)&&store.Value=="foreign"&&store.Writes==3,"concurrent foreign value retained");
store.Throw=true;
Check(setting.Read()==StartupState.Unavailable&&!setting.TrySet(true),"registry unavailable handled without success claim");
Console.WriteLine(n+" synthetic startup checks passed; no registry opened");
sealed class FakeStore:IStartupEntryStore
{
 public string? Value;
 public int Writes;
 public bool Deny,Race,Throw;
 public string? Read()=>Throw?throw new UnauthorizedAccessException():Value;
 public bool TryChange(string? expected,string? next){if(Race)Value="foreign";if(Deny||Value!=expected)return false;Value=next;Writes++;return true;}
}
