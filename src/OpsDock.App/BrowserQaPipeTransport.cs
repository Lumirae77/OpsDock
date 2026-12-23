using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace OpsDock.App;
// QA-only caller; a current-user pipe never grants remote authority. Peer is exact published helper.
internal sealed class BrowserQaPipeTransport:IBrowserQaTransport
{
    private readonly NamedPipeServerStream pipe;private readonly string session;private readonly int pid;private readonly long birth;private int seq,disposed;
    private BrowserQaPipeTransport(NamedPipeServerStream p,string s,int id,long started){pipe=p;session=s;pid=id;birth=started;}
    internal static async Task<BrowserQaPipeTransport> ConnectAsync(CancellationToken token)
    {
        var p=new NamedPipeServerStream(BrowserQaWire.PipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try{await p.WaitForConnectionAsync(token);if(!GetNamedPipeClientProcessId(p.SafePipeHandle,out uint id)||id==0||id>int.MaxValue)throw new IOException("helper identity");using var proc=Process.GetProcessById((int)id);using var own=Process.GetCurrentProcess();string expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"BrowserTabBridgeQA","NativeHost","OpsDock.BrowserQaBridge.exe"));if(proc.HasExited||proc.SessionId!=own.SessionId||!string.Equals(Path.GetFullPath(proc.MainModule?.FileName??""),expected,StringComparison.OrdinalIgnoreCase))throw new IOException("helper identity");long birth=proc.StartTime.ToUniversalTime().Ticks;using var hello=await BrowserQaWire.Read(p,token);var s=BrowserQaWire.Hello(hello.RootElement)??throw new IOException("hello");return new(p,s,(int)id,birth);}
        catch{p.Dispose();throw;}
    }
    public bool Current{get{try{if(Volatile.Read(ref disposed)!=0||!pipe.IsConnected)return false;using var p=Process.GetProcessById(pid);return !p.HasExited&&p.StartTime.ToUniversalTime().Ticks==birth;}catch{return false;}}}
    private async Task<int> Op(string op,int expectedSeq,int expectedCount,CancellationToken token){if(!Current||token.IsCancellationRequested||Interlocked.Increment(ref seq)!=expectedSeq)throw new IOException("sequence");await BrowserQaWire.Write(pipe,new{op,seq=expectedSeq,session},token);using var response=await BrowserQaWire.Read(pipe,token);if(!BrowserQaWire.Result(response.RootElement,expectedSeq,session,expectedCount))throw new IOException("refused");return expectedCount;}
    public Task<int> ObserveAsync(CancellationToken token)=>Volatile.Read(ref seq)==0?Op("observe",1,0,token):Op("observe",3,1,token);
    public Task<int> ClickAsync(CancellationToken token)=>Op("click",2,1,token);
    public async Task<bool> StopAsync(CancellationToken token){if(!Current||Interlocked.Increment(ref seq)!=4)return false;await BrowserQaWire.Write(pipe,new{op="stop",seq=4,session},token);using var r=await BrowserQaWire.Read(pipe,token);if(!BrowserQaWire.Command(r.RootElement,"stopped",4,session))return false;await BrowserQaWire.Write(pipe,new{op="done",seq=4,session},token);return true;}
    public void Dispose(){if(Interlocked.Exchange(ref disposed,1)==0)pipe.Dispose();}
    [DllImport("kernel32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);
}
