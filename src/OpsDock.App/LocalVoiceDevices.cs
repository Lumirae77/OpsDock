using System.Runtime.InteropServices;
using System.IO;
using System.Text.Json;
using OpsDock.Infrastructure;

namespace OpsDock.App;

internal sealed record LocalAudioPreferences(string? InputId=null,string? OutputId=null)
{
    internal static LocalAudioPreferences Read()
    {
        try
        {
            var path=Path.Combine(AppPaths.DataDirectory,"local-audio.json");
            if(!File.Exists(path))return new();
            return JsonSerializer.Deserialize<LocalAudioPreferences>(File.ReadAllText(path))??new();
        }
        catch(Exception){return new();}
    }
    internal bool Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            var path=Path.Combine(AppPaths.DataDirectory,"local-audio.json");
            var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{File.WriteAllText(temporary,JsonSerializer.Serialize(this));File.Move(temporary,path,true);return true;}
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        catch(Exception){return false;}
    }
}

internal sealed record LocalAudioDevice(string? Id,string Name,uint WaveId=uint.MaxValue);
internal static class LocalVoiceDevices
{
    // SDK mmddk.h: system-intercepted messages; device ID, not an opened handle.
    private const uint QueryInterface=0x0800+12,QueryInterfaceSize=0x0800+13;
    internal static IReadOnlyList<LocalAudioDevice> Inputs()
    {
        var devices=new List<LocalAudioDevice>();
        for(uint i=0,count=waveInGetNumDevs();i<count;i++)
        {
            if(waveInGetDevCapsW((UIntPtr)i,out var caps,(uint)Marshal.SizeOf<WaveInCaps>())!=0)continue;
            var id=InterfaceId(i);
            if(!string.IsNullOrEmpty(id))devices.Add(new(id,caps.Name,i));
        }
        return devices;
    }
    internal static uint ResolveInput(string? id,IReadOnlyList<LocalAudioDevice> devices)
    {
        if(id is null)return uint.MaxValue;
        var matches=devices.Where(x=>string.Equals(x.Id,id,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(matches.Length!=1)throw new InvalidOperationException("Selected microphone is unavailable.");
        return matches[0].WaveId;
    }
    private static string? InterfaceId(uint id)
    {
        IntPtr size=Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(size,0);
            if(waveInMessage((IntPtr)(long)id,QueryInterfaceSize,size,IntPtr.Zero)!=0)return null;
            int bytes=Marshal.ReadInt32(size);
            if(bytes<2||bytes>65536)return null;
            IntPtr buffer=Marshal.AllocHGlobal(bytes);
            try{return waveInMessage((IntPtr)(long)id,QueryInterface,buffer,(IntPtr)bytes)==0?Marshal.PtrToStringUni(buffer,bytes/2)?.TrimEnd('\0'):null;}
            finally{Marshal.FreeHGlobal(buffer);}
        }
        finally{Marshal.FreeHGlobal(size);}
    }
    internal static IReadOnlyList<LocalAudioDevice> Outputs()
    {
        dynamic? voice=null,tokens=null;
        var result=new List<LocalAudioDevice>();
        try
        {
            var type=Type.GetTypeFromProgID("SAPI.SpVoice",false);
            if(type is null)return result;
            voice=Activator.CreateInstance(type);
            if(voice is null)return result;
            tokens=voice.GetAudioOutputs("","");
            for(int i=0;i<(int)tokens.Count;i++)
            {
                dynamic token=tokens.Item(i);
                try{result.Add(new((string)token.Id,(string)token.GetDescription(0)));}
                finally{Release(token);}
            }
        }
        catch(Exception){result.Clear();}
        finally{Release(tokens);Release(voice);}
        return result;
    }
    internal static bool SetOutput(dynamic voice,string? id)
    {
        if(id is null)return true; // newly created SAPI voice already uses the Windows default
        dynamic? tokens=null;
        try
        {
            tokens=voice.GetAudioOutputs("","");
            for(int i=0;i<(int)tokens.Count;i++)
            {
                dynamic token=tokens.Item(i);
                try
                {
                    if(!string.Equals((string)token.Id,id,StringComparison.OrdinalIgnoreCase))continue;
                    voice.AudioOutput=token;return true;
                }
                finally{Release(token);}
            }
            return false;
        }
        finally{Release(tokens);}
    }
    internal static LocalAudioDevice[] Choices(IReadOnlyList<LocalAudioDevice> live,string? selected,string defaultLabel,string unavailableLabel)
    {
        var choices=new List<LocalAudioDevice>{new(null,defaultLabel)};
        choices.AddRange(live.Where(x=>x.Id is not null).GroupBy(x=>x.Id,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).Select(g=>g.First()));
        if(selected is not null&&!choices.Any(x=>string.Equals(x.Id,selected,StringComparison.OrdinalIgnoreCase)))
            choices.Add(new(selected,unavailableLabel));
        return choices.ToArray();
    }
    internal static int SelectedIndex(LocalAudioDevice[] devices,string? id)=>Math.Max(0,Array.FindIndex(devices,x=>string.Equals(x.Id,id,StringComparison.OrdinalIgnoreCase)));
    private static void Release(object? value){if(value is not null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct WaveInCaps {internal ushort Mid,Pid;internal uint Version;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]internal string Name;internal uint Formats;internal ushort Channels,Reserved;}
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInGetDevCapsW(UIntPtr id,out WaveInCaps caps,uint size);
    [DllImport("winmm.dll",ExactSpelling=true)]private static extern uint waveInMessage(IntPtr id,uint message,IntPtr p1,IntPtr p2);
}

// Streaming fractional-rate PCM downsampling; a bounded average of source frames.
// The same real input frames provide RMS for the overlay, no synthetic idle animation.
internal sealed class LocalVoicePcm(int rate,int channels)
{
    private int phase,group;
    private double sum;
    internal int Append(short[] frames,float[] output,int start,out double level)
    {
        int count=start;double energy=0;
        for(int i=0;i+channels<=frames.Length&&count<output.Length;i+=channels)
        {
            double sample=0;
            for(int c=0;c<channels;c++){double x=frames[i+c]/32768.0;sample+=x;energy+=x*x;}
            sum+=sample/channels;group++;phase+=16000;
            if(phase>=rate){output[count++]=(float)(sum/group);phase-=rate;sum=0;group=0;}
        }
        level=frames.Length==0?0:Math.Clamp(Math.Sqrt(energy/frames.Length)*3,0,1);
        return count;
    }
}
