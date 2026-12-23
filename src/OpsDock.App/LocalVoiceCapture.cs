using System.Runtime.InteropServices;
using System.Diagnostics;

namespace OpsDock.App;

internal interface ILocalVoiceCapture : IDisposable
{
    Task<float[]> Completion { get; }
    void Release();
    void Discard();
}

/// <summary>Selected Windows microphone. PCM16, streaming conversion to 16 kHz, in-memory, bounded PTT. No callback P/Invoke; one owner thread.</summary>
internal sealed class LocalVoiceCapture : ILocalVoiceCapture
{
    private const int Rate=16000, MaxSamples=Rate*15, Buffers=4;
    private const uint Done=0x1;
    private static int nativeFault;
    private readonly CancellationTokenSource stop=new();
    private int discard;
    public Task<float[]> Completion {get;}
    internal LocalVoiceCapture(Action<double> level,CancellationToken token,string? inputId=null)
    {
        if(Volatile.Read(ref nativeFault)!=0)throw new InvalidOperationException("Microphone driver cleanup failed; restart OpsDock before recording again.");
        Completion=Task.Run(()=>Run(level,token,inputId),CancellationToken.None);
    }
    public void Release(){try{stop.Cancel();}catch(ObjectDisposedException){}}
    public void Discard(){Interlocked.Exchange(ref discard,1);Release();}
    public void Dispose(){Discard();_ = Completion.ContinueWith(_=>stop.Dispose(),TaskScheduler.Default);}

    private float[] Run(Action<double> level,CancellationToken token,string? inputId)
    {
        var data=new float[MaxSamples];int count=0;IntPtr device=IntPtr.Zero;
        var headers=new List<(IntPtr Header,IntPtr Bytes)>();
        bool closed=true;int BufferBytes=0;
        try
        {
            if(stop.Token.WaitHandle.WaitOne(120) || token.IsCancellationRequested)return []; // let local TTS purge before opening the microphone
            uint id=LocalVoiceDevices.ResolveInput(inputId,inputId is null?[]:LocalVoiceDevices.Inputs());
            var format=new WaveFormat();uint error=32;
            foreach(var candidate in new[]{(16000,1),(48000,1),(48000,2),(44100,1),(44100,2),(16000,2)})
            {
                int rate=candidate.Item1,channels=candidate.Item2;
                format=new WaveFormat{FormatTag=1,Channels=(ushort)channels,SamplesPerSec=(uint)rate,AvgBytesPerSec=(uint)(rate*channels*2),BlockAlign=(ushort)(channels*2),BitsPerSample=16,Size=0};
                error=waveInOpen(out device,id,ref format,IntPtr.Zero,IntPtr.Zero,0);
                if(error==0)break;device=IntPtr.Zero;
                if(error!=32)break;
            }
            Check(error,"open");closed=false;BufferBytes=(int)format.AvgBytesPerSec/10;
            var pcm=new LocalVoicePcm((int)format.SamplesPerSec,format.Channels);
            uint size=(uint)Marshal.SizeOf<WaveHeader>();
            for(int i=0;i<Buffers;i++)
            {
                var bytes=Marshal.AllocHGlobal(BufferBytes);var header=Marshal.AllocHGlobal((int)size);
                Marshal.StructureToPtr(new WaveHeader{Data=bytes,BufferLength=(uint)BufferBytes},header,false);
                headers.Add((header,bytes));Check(waveInPrepareHeader(device,header,size),"prepare");Check(waveInAddBuffer(device,header,size),"queue");
            }
            if(token.IsCancellationRequested || stop.IsCancellationRequested)return [];
            Check(waveInStart(device),"start");
            var clock=Stopwatch.StartNew();
            while(!token.IsCancellationRequested && !stop.IsCancellationRequested && count<MaxSamples && clock.ElapsedMilliseconds<15000)
            {
                foreach(var pair in headers)
                {
                    if(token.IsCancellationRequested || stop.IsCancellationRequested || count>=MaxSamples)break;
                    var h=Marshal.PtrToStructure<WaveHeader>(pair.Header);
                    if((h.Flags&Done)==0)continue;
                    int n=Math.Min((int)h.BytesRecorded,BufferBytes)/2;
                    n-=n%format.Channels;
                    var samples=new short[n];
                    Marshal.Copy(pair.Bytes,samples,0,n);
                    count=pcm.Append(samples,data,count,out double measured);Array.Clear(samples);
                    if(n>0)level(measured);
                    Check(waveInAddBuffer(device,pair.Header,size),"requeue");
                }
                stop.Token.WaitHandle.WaitOne(15);
            }
            if(token.IsCancellationRequested || Volatile.Read(ref discard)!=0)return [];
            return data[..count];
        }
        finally
        {
            // Drivers retain the buffers until reset & close. Do not free until safely detached.
            if(device!=IntPtr.Zero)
            {
                _=waveInStop(device);_=waveInReset(device);
                uint size=(uint)Marshal.SizeOf<WaveHeader>();bool unprepared=true;
                foreach(var pair in headers)
                {
                    var result=waveInUnprepareHeader(device,pair.Header,size);
                    for(int i=0;result==33 && i<5;i++){Thread.Sleep(20);result=waveInUnprepareHeader(device,pair.Header,size);}
                    if(result!=0 && result!=34)unprepared=false; // WAVERR_UNPREPARED: no retained buffer
                }
                closed=unprepared && waveInClose(device)==0;
            }
            if(closed)
                foreach(var pair in headers){ for(int i=0;i<BufferBytes;i++)Marshal.WriteByte(pair.Bytes,i,0);Marshal.FreeHGlobal(pair.Header);Marshal.FreeHGlobal(pair.Bytes); }
            Array.Clear(data);level(0);
            if(!closed){Interlocked.Exchange(ref nativeFault,1);throw new InvalidOperationException("Microphone driver did not release its buffers; future recording is disabled until restart.");}
        }
    }
    private static void Check(uint error,string operation){if(error!=0)throw new InvalidOperationException($"Microphone {operation} failed ({error}).");}
    [StructLayout(LayoutKind.Sequential,Pack=2)] private struct WaveFormat {internal ushort FormatTag,Channels;internal uint SamplesPerSec,AvgBytesPerSec;internal ushort BlockAlign,BitsPerSample,Size;}
    [StructLayout(LayoutKind.Sequential)] private struct WaveHeader {internal IntPtr Data;internal uint BufferLength,BytesRecorded;internal UIntPtr User;internal uint Flags,Loops;internal IntPtr Next;internal UIntPtr Reserved;}
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInOpen(out IntPtr device,uint id,ref WaveFormat format,IntPtr callback,IntPtr instance,uint flags);
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInPrepareHeader(IntPtr device,IntPtr header,uint size);
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInAddBuffer(IntPtr device,IntPtr header,uint size);
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInStart(IntPtr device);
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInStop(IntPtr device);
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInReset(IntPtr device);
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInUnprepareHeader(IntPtr device,IntPtr header,uint size);
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInClose(IntPtr device);
}
