using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpsDock.App;
if(!OperatingSystem.IsWindows()||args.Length<1||args[0]!=BrowserQaWire.Origin)return 1;
using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(180));var ct=deadline.Token;
using var input=Console.OpenStandardInput();using var output=Console.OpenStandardOutput();
using var pipe=new NamedPipeClientStream(".",BrowserQaWire.PipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
try
{
    using var hello=await BrowserQaWire.Read(input,ct);var session=BrowserQaWire.Hello(hello.RootElement);if(session is null)return 1;
    await pipe.ConnectAsync(25000,ct);if(!Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint id)||id==0||id>int.MaxValue)return 1;
    using var app=Process.GetProcessById((int)id);using var own=Process.GetCurrentProcess();string expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","OpsDock.App.exe"));if(app.HasExited||app.SessionId!=own.SessionId||!string.Equals(Path.GetFullPath(app.MainModule?.FileName??""),expected,StringComparison.OrdinalIgnoreCase))return 1;
    await BrowserQaWire.Write(pipe,hello.RootElement,ct);
    string[] commands=["observe","click","observe","stop"];
    for(int i=1;i<=4;i++)
    {
        var incoming=BrowserQaWire.Read(input,ct);var planned=BrowserQaWire.Read(pipe,ct);
        if(await Task.WhenAny(incoming,planned)==incoming){using var unexpected=await incoming;return 1;}
        using var cmd=await planned;if(!BrowserQaWire.Command(cmd.RootElement,commands[i-1],i,session))return 1;
        await BrowserQaWire.Write(output,cmd.RootElement,ct);
        using var r=await incoming;
        if(i==4){if(!BrowserQaWire.Command(r.RootElement,"stopped",4,session))return 1;}else if(!BrowserQaWire.Result(r.RootElement,i,session,i==1?0:1))return 1;
        await BrowserQaWire.Write(pipe,r.RootElement,ct);
    }
    using var done=await BrowserQaWire.Read(pipe,ct);if(!BrowserQaWire.Command(done.RootElement,"done",4,session))return 1;await BrowserQaWire.Write(output,done.RootElement,ct);return 0;
}
catch(Exception){return 1;}
internal static class Native{[DllImport("kernel32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);}
