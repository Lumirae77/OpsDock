using System.Diagnostics;
using OpsDock.App;
if(!OperatingSystem.IsWindows())throw new Exception("Windows only test");
using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));var ct=deadline.Token;
var helper=Path.Combine(AppContext.BaseDirectory,"BrowserTabBridgeQA","NativeHost","OpsDock.BrowserQaBridge.exe");if(!File.Exists(helper))throw new Exception("Published helper not in test layout");
var connecting=BrowserQaPipeTransport.ConnectAsync(ct);
using var proc=Process.Start(new ProcessStartInfo(helper){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,ArgumentList={BrowserQaWire.Origin}})??throw new Exception("start helper");
const string token="0123456789abcdef0123456789abcdef";
try
{
    await BrowserQaWire.Write(proc.StandardInput.BaseStream,new{op="hello",session=token,protocol=1},ct);
    using var transport=await connecting;using var session=new BrowserQaSession(transport);if(!session.Start())throw new Exception("not armed");
    async Task Reply(string op,int seq,int expected){using var cmd=await BrowserQaWire.Read(proc.StandardOutput.BaseStream,ct);if(!BrowserQaWire.Command(cmd.RootElement,op,seq,token))throw new Exception("unexpected command");await BrowserQaWire.Write(proc.StandardInput.BaseStream,new{op="result",seq,session=token,count=expected},ct);}
    var first=session.ObserveAsync(ct);await Reply("observe",1,0);var o=await first;if(!o.Ok||o.Count!=0||o.Ref is null)throw new Exception("observe");
    if((await session.InvokeAsync("wrong","invoke",ct)).Ok)throw new Exception("bad ref");
    var action=session.InvokeAsync(o.Ref,"invoke",ct);await Reply("click",2,1);if(!(await action).Ok)throw new Exception("click");
    if((await session.InvokeAsync(o.Ref,"invoke",ct)).Ok)throw new Exception("replay");
    var last=session.ObserveAsync(ct);await Reply("observe",3,1);var after=await last;if(!after.Ok||after.Count!=1||after.Ref is not null)throw new Exception("post-observe");
    var stop=session.StopAsync(ct);using var cmdStop=await BrowserQaWire.Read(proc.StandardOutput.BaseStream,ct);if(!BrowserQaWire.Command(cmdStop.RootElement,"stop",4,token))throw new Exception("stop");await BrowserQaWire.Write(proc.StandardInput.BaseStream,new{op="stopped",seq=4,session=token},ct);using var done=await BrowserQaWire.Read(proc.StandardOutput.BaseStream,ct);if(!BrowserQaWire.Command(done.RootElement,"done",4,token)||!await stop||session.Current)throw new Exception("done");
    await proc.WaitForExitAsync(ct);if(proc.ExitCode!=0)throw new Exception("helper exit");Console.WriteLine("PASS real Windows named pipe, mutual executable/session identity, one typed action, counter=1, replay refused, Stop/done; simulated browser only");
}
finally{if(!proc.HasExited){proc.Kill();await proc.WaitForExitAsync();}}
