using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
namespace OpsDock.Browser;
// Call only from the local UI/session controller; never expose CallLocalAsync to MCP.
public sealed class BrowserConsumerPipe:IDisposable
{
    private readonly NamedPipeServerStream pipe;private readonly int pid;private readonly long birth;
    private readonly SemaphoreSlim gate=new(1,1);private int disposed;
    private BrowserConsumerPipe(NamedPipeServerStream p,int id,long started){pipe=p;pid=id;birth=started;}
    public static async Task<BrowserConsumerPipe> ConnectAsync(CancellationToken token)
    {
        var p=new NamedPipeServerStream(Wire.PipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try{
            await p.WaitForConnectionAsync(token);
            if(!GetNamedPipeClientProcessId(p.SafePipeHandle,out uint id)||id==0||id>int.MaxValue)throw new IOException("helper identity");
            using var proc=Process.GetProcessById((int)id);using var own=Process.GetCurrentProcess();
            string expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"BrowserConsumerAdapter","NativeHost","OpsDock.BrowserConsumerBridge.exe"));
            if(proc.HasExited||proc.SessionId!=own.SessionId||!string.Equals(Path.GetFullPath(proc.MainModule?.FileName??""),expected,StringComparison.OrdinalIgnoreCase))throw new IOException("helper identity");
            long birth=proc.StartTime.ToUniversalTime().Ticks;
            using var hello=await Wire.Read(p,token);if(!Wire.Hello(hello.RootElement))throw new IOException("hello");
            return new BrowserConsumerPipe(p,(int)id,birth);
        }catch{p.Dispose();throw;}
    }
    public bool Current{get{try{if(Volatile.Read(ref disposed)!=0||!pipe.IsConnected)return false;using var p=Process.GetProcessById(pid);return !p.HasExited&&p.StartTime.ToUniversalTime().Ticks==birth;}catch{return false;}}}
    public async Task<JsonElement> CallLocalAsync(object command,CancellationToken token)
    {
        var id=Guid.NewGuid().ToString("N");var envelope=JsonSerializer.SerializeToElement(new{id,command});
        if(!Wire.Command(envelope,id))throw new ArgumentException("invalid command");
        await gate.WaitAsync(token);
        try{
            if(!Current)throw new IOException("disconnected");
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(10));
            await Wire.Write(pipe,envelope,deadline.Token);using var r=await Wire.Read(pipe,deadline.Token);
            if(!Current||!Wire.Response(r.RootElement,id))throw new IOException("invalid response");
            return r.RootElement.GetProperty("result").Clone();
        }catch{Dispose();throw;}finally{gate.Release();}
    }
    public void Dispose(){if(Interlocked.Exchange(ref disposed,1)==0)pipe.Dispose();}
    [DllImport("kernel32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);
}
