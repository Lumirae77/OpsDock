using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace OpsDock.VoiceActions;

public static class FrameBuffer
{
    private static readonly object Gate=new();
    private static Lease? holding;
    private const int MaxFrame=12_000_000;
    public const int MaxChunk=24_576;
    public readonly record struct Chunk(int Offset,int Total,byte[] Data);
    private sealed class Lease(string id,byte[] bytes,Action<bool>? onTransfer)
    {
        public string Id {get;}=id;
        public byte[] Bytes {get;}=bytes;
        public CancellationTokenSource Deadline {get;}=new(TimeSpan.FromSeconds(75));
        public int Next {get;set;}
        public Action<bool>? OnTransfer {get;}=onTransfer;
    }

    private static string Pipe(string id)=>"OpsDock.VisualFrame."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));

    // Ownership of the supplied buffer passes to this store, which never writes to the filesystem.
    public static bool Publish(string id,byte[] bytes,Action<bool>? onTransfer=null)
    {
        if(!Router.ValidId(id)||bytes.Length is <24 or >MaxFrame)return false;
        lock(Gate)
        {
            if(holding is {} old)old.Deadline.Cancel();
            holding=new(id,bytes,onTransfer);
            _=Serve(holding);
        }
        return true;
    }

    public static void Cancel()
    {
        lock(Gate){holding?.Deadline.Cancel();holding=null;}
    }

    private static async Task Serve(Lease image)
    {
        var stop=image.Deadline.Token;
        try
        {
            while(image.Next<image.Bytes.Length&&!stop.IsCancellationRequested)
            {
                await using var pipe=new NamedPipeServerStream(Pipe(image.Id),PipeDirection.InOut,1,
                    PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                var request=new byte[8];
                try{await pipe.ReadExactlyAsync(request,stop).ConfigureAwait(false);}
                catch(EndOfStreamException){continue;}
                int offset=BinaryPrimitives.ReadInt32LittleEndian(request),want=BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(4));
                if(offset!=image.Next||want is <1 or >MaxChunk)continue;
                int count=Math.Min(want,image.Bytes.Length-offset);
                var header=new byte[8];
                BinaryPrimitives.WriteInt32LittleEndian(header,image.Bytes.Length);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4),count);
                try
                {
                    await pipe.WriteAsync(header,stop).ConfigureAwait(false);
                    await pipe.WriteAsync(image.Bytes.AsMemory(offset,count),stop).ConfigureAwait(false);
                    await pipe.FlushAsync(stop).ConfigureAwait(false);
                }
                catch(IOException){continue;}
                image.Next+=count;
            }
        }
        catch(Exception ex) when(ex is OperationCanceledException or IOException or UnauthorizedAccessException or PlatformNotSupportedException){}
        finally
        {
            CryptographicOperations.ZeroMemory(image.Bytes);
            image.OnTransfer?.Invoke(image.Next==image.Bytes.Length);
            lock(Gate)
            {
                if(ReferenceEquals(holding,image))holding=null;
                image.Deadline.Dispose();
            }
        }
    }

    public static async Task<Chunk?> Read(string id,int offset,int size,CancellationToken cancel=default)
    {
        if(!Router.ValidId(id)||offset<0||offset>=MaxFrame||size is <1 or >MaxChunk)return null;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        var stop=limit.Token;
        try
        {
            await using var pipe=new NamedPipeClientStream(".",Pipe(id),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(stop).ConfigureAwait(false);
            byte[] request=new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(request,offset);
            BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(4),size);
            await pipe.WriteAsync(request,stop).ConfigureAwait(false);
            await pipe.ReadExactlyAsync(request,stop).ConfigureAwait(false);
            int total=BinaryPrimitives.ReadInt32LittleEndian(request),count=BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(4));
            if(total is <24 or >MaxFrame||count<1||count>size||offset+count>total)return null;
            byte[] result=new byte[count];
            await pipe.ReadExactlyAsync(result,stop).ConfigureAwait(false);
            return new(offset,total,result);
        }
        catch(Exception ex) when(ex is OperationCanceledException or IOException or UnauthorizedAccessException or PlatformNotSupportedException){return null;}
    }
}