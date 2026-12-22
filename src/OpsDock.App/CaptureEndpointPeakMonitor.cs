using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OpsDock.App;

// Meter-only capability. There is deliberately no audio client, buffer, input
// stream, recording/recognition, device mute, or audio destination in this API.
internal interface ICapturePeakSource : IDisposable
{
    bool TryRead(out double peak);
}

internal sealed class CaptureEndpointPeakMonitor : IDisposable
{
    private readonly Func<ICapturePeakSource?> open;
    private readonly Action<double?> update;
    private readonly object gate=new();
    private CancellationTokenSource? active;
    private bool disposed;

    internal CaptureEndpointPeakMonitor(Action<double?> update,Func<ICapturePeakSource?>? open=null)
    {
        this.update=update;
        this.open=open??(()=>OperatingSystem.IsWindows()?CoreAudioSource.OpenDefaultCommunications():null);
    }

    internal void Start()
    {
        CancellationTokenSource session;
        lock(gate)
        {
            if(disposed||active is not null)return;
            session=active=new();
        }
        _=Task.Run(()=>ReadLoopAsync(session));
    }

    private async Task ReadLoopAsync(CancellationTokenSource session)
    {
        try
        {
            // Poll only while enabled; reopen periodically for a changed default
            // communications endpoint. 20 Hz is ample for a visual peak meter.
            while(!session.IsCancellationRequested)
            {
                using var source=open();
                if(source is null)
                {
                    Publish(null,session);
                    await Task.Delay(1500,session.Token).ConfigureAwait(false);
                    continue;
                }
                bool unavailable=false;
                for(int i=0;i<100&&!session.IsCancellationRequested;i++)
                {
                    if(!source.TryRead(out double peak)){Publish(null,session);unavailable=true;break;}
                    Publish(double.IsFinite(peak)?Math.Clamp(peak,0,1):null,session);
                    await Task.Delay(50,session.Token).ConfigureAwait(false);
                }
                if(unavailable)await Task.Delay(750,session.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception) { Publish(null,session); }
        finally
        {
            lock(gate){if(ReferenceEquals(active,session))active=null;}
            session.Dispose();
        }
    }

    private void Publish(double? value,CancellationTokenSource session)
    {
        lock(gate)
        {
            if(ReferenceEquals(active,session)&&!session.IsCancellationRequested&&!disposed)
                update(value);
        }
    }
    internal void Stop()
    {
        lock(gate)
        {
            var session=active;active=null;
            session?.Cancel();
        }
    }
    public void Dispose()
    {
        lock(gate){disposed=true;}
        Stop();
    }

    [SupportedOSPlatform("windows")]
    private sealed class CoreAudioSource:ICapturePeakSource
    {
        private readonly object enumerator,endpoint,raw;
        private readonly IMeter meter;
        private CoreAudioSource(object enumerator,object endpoint,object raw,IMeter meter)
        {this.enumerator=enumerator;this.endpoint=endpoint;this.raw=raw;this.meter=meter;}
        [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevices
        {
            [PreserveSig] int EnumAudioEndpoints(int flow,int mask,out nint collection);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow,int role,out IDevice device);
        }
        [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            [PreserveSig] int Activate(ref Guid iid,uint clsctx,nint act,[MarshalAs(UnmanagedType.IUnknown)]out object value);
        }
        [ComImport,Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMeter
        {
            [PreserveSig] int GetPeakValue(out float value);
        }

        internal static ICapturePeakSource? OpenDefaultCommunications()
        {
            object? devices=null,endpoint=null,raw=null;
            bool handedOff=false;
            try
            {
                var type=Type.GetTypeFromCLSID(new("BCDE0395-E52F-467C-8E3D-C4579291692E"));
                if(type is null||(devices=Activator.CreateInstance(type)) is not IDevices enumerator)return null;
                // eCapture=1, eCommunications=2. This only reads the endpoint's
                // already available peak; it neither starts nor mutates audio.
                if(enumerator.GetDefaultAudioEndpoint(1,2,out IDevice mic)<0)return null;
                endpoint=mic;
                Guid iid=typeof(IMeter).GUID;
                if(mic.Activate(ref iid,23,0,out object obj)<0)return null;
                raw=obj;
                if(raw is not IMeter meter)return null;
                var source=new CoreAudioSource(devices,endpoint,raw,meter);
                handedOff=true;return source;
            }
            catch(COMException){return null;}
            finally {if(!handedOff){Release(raw);Release(endpoint);Release(devices);}}
        }
        public bool TryRead(out double peak)
        {
            peak=0;
            try
            {
                if(meter.GetPeakValue(out float value)<0||!float.IsFinite(value)||value<0||value>1)return false;
                peak=value;return true;
            }
            catch(COMException){return false;}
        }
        public void Dispose(){Release(raw);Release(endpoint);Release(enumerator);}
        private static void Release(object? obj)
        {
            if(obj is not null&&Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);
        }
    }
}
