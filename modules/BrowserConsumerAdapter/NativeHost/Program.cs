using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpsDock.Browser;
if(!OperatingSystem.IsWindows()||args.Length<1||args[0]!=Wire.Origin)return 1;
using var lifetime=new CancellationTokenSource(TimeSpan.FromMinutes(20));
var ct=lifetime.Token;
using var input=Console.OpenStandardInput();using var output=Console.OpenStandardOutput();
using var pipe=new NamedPipeClientStream(".",Wire.PipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
try
{
    using var hello=await Wire.Read(input,ct);if(!Wire.Hello(hello.RootElement))return 1;
    await pipe.ConnectAsync(25000,ct);
    if(!Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint id)||id==0||id>int.MaxValue)return 1;
    using var app=Process.GetProcessById((int)id);using var own=Process.GetCurrentProcess();
    string expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","OpsDock.App.exe"));
    if(app.HasExited||app.SessionId!=own.SessionId||!string.Equals(Path.GetFullPath(app.MainModule?.FileName??""),expected,StringComparison.OrdinalIgnoreCase))return 1;
    await Wire.Write(pipe,hello.RootElement,ct);
    while(!ct.IsCancellationRequested)
    {
        var incoming=Wire.Read(input,ct);var planned=Wire.Read(pipe,ct);
        if(await Task.WhenAny(incoming,planned)==incoming){using var unexpected=await incoming;return 1;}
        using var cmd=await planned;var requestId=Wire.Id(cmd.RootElement);
        if(requestId is null||!Wire.Command(cmd.RootElement,requestId))return 1;
        await Wire.Write(output,cmd.RootElement,ct);
        using var response=await incoming.WaitAsync(TimeSpan.FromSeconds(10),ct);
        if(!Wire.Response(response.RootElement,requestId))return 1;
        await Wire.Write(pipe,response.RootElement,ct);
    }
    return 0;
}
catch(EndOfStreamException){return 0;}
catch(Exception){return 1;}
internal static class Native{[DllImport("kernel32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);}
