using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OpsDock.WindowsShell.Desktop;

[SupportedOSPlatform("windows")]
public static class SystemVolume
{
    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices
    {
        [PreserveSig] int EnumAudioEndpoints(int flow,int mask,out nint collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow,int role,out IDevice device);
    }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid,uint clsctx,nint act,[MarshalAs(UnmanagedType.IUnknown)] out object value);
        [PreserveSig] int OpenPropertyStore(int mode,out nint store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)]out string id);
    }
    [ComImport,Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint sink);
        [PreserveSig] int UnregisterControlChangeNotify(nint sink);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db,ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float scalar,ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float scalar);
    }
    public readonly record struct Reading(string Endpoint,int Percent);
    public readonly record struct Adjustment(string Status,int? Before,int? After);

    private static T WithVolume<T>(T unavailable,Func<string,IEndpointVolume,T> use)
    {
        object? enumerator=null,device=null,raw=null;
        try
        {
            var type=Type.GetTypeFromCLSID(new("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if(type is null||(enumerator=Activator.CreateInstance(type)) is not IDevices devices||
                devices.GetDefaultAudioEndpoint(0,1,out var endpoint)<0)return unavailable;
            device=endpoint;
            if(endpoint.GetId(out string id)<0||string.IsNullOrWhiteSpace(id))return unavailable;
            var iid=typeof(IEndpointVolume).GUID;
            if(endpoint.Activate(ref iid,23,0,out object obj)<0)return unavailable;
            raw=obj;
            return raw is IEndpointVolume volume?use(id,volume):unavailable;
        }
        catch(COMException){return unavailable;}
        finally
        {
            foreach(var value in new[]{raw,device,enumerator})
                if(value is not null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);
        }
    }

    private static int? Percent(IEndpointVolume v)=>v.GetMasterVolumeLevelScalar(out float value)>=0&&
        float.IsFinite(value)&&value is >=0 and <=1?(int)Math.Round(value*100):null;

    public static Reading? Read()=>WithVolume<Reading?>(null,(id,v)=>Percent(v) is {} p?new(id,p):null);

    public static Adjustment Change(string expectedEndpoint,int? level,int? delta,Func<bool> approved)
    {
        if(string.IsNullOrWhiteSpace(expectedEndpoint)||level.HasValue==delta.HasValue||
            level is <0 or >100||delta is <-100 or >100||!approved())return new("rejected",null,null);
        int? applied=null,wanted=null;
        var dispatched=WithVolume(false,(id,v)=>{
            if(id!=expectedEndpoint||!approved()||Percent(v) is not {} p)return false;
            applied=p;wanted=level??Math.Clamp(p+delta!.Value,0,100);
            if(wanted==p)return true;
            var context=Guid.Empty;
            return approved()&&v.SetMasterVolumeLevelScalar(wanted.Value/100f,ref context)>=0;
        });
        if(!dispatched)return new("not_dispatched",applied,null);
        var after=Read();
        return after is {} a&&a.Endpoint==expectedEndpoint&&Math.Abs(a.Percent-wanted!.Value)<=1
            ?new("confirmed",applied,a.Percent):new("requested_unverified",applied,after?.Percent);
    }
}