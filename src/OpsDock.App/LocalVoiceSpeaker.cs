using System.Runtime.InteropServices;

namespace OpsDock.App;

internal interface ILocalVoiceSpeaker : IDisposable
{
    void Speak(string text);
    void Cancel();
    void Configure(string? voiceName,int rate);
}

/// <summary>Windows desktop SAPI: local installed voices, owned by a dedicated STA. No network TTS.</summary>
internal sealed class LocalVoiceSpeaker : ILocalVoiceSpeaker
{
    private readonly Action<string> status;
    private readonly string? outputId;
    private readonly object gate=new();
    private readonly AutoResetEvent changed=new(false);
    private Thread? worker;
    private bool disposed;
    private string? pending,voiceName;
    private int rate=-1,epoch;
    internal LocalVoiceSpeaker(Action<string> status,string? outputId=null){this.status=status;this.outputId=outputId;}
    public void Configure(string? name,int speechRate)
    {
        lock(gate){if(disposed)return;voiceName=string.IsNullOrWhiteSpace(name)?null:name;rate=Math.Clamp(speechRate,-5,5);epoch++;pending=null;changed.Set();}
    }
    public void Speak(string text)
    {
        if(string.IsNullOrWhiteSpace(text))return;
        if(text.Length>500)text=text[..500];
        lock(gate)
        {
            if(disposed)return; pending=text;epoch++;
            if(worker is null){worker=new Thread(Run){IsBackground=true,Name="OpsDock local SAPI"};worker.SetApartmentState(ApartmentState.STA);worker.Start();}
            changed.Set();
        }
    }
    public void Cancel(){lock(gate){if(disposed)return;pending=null;epoch++;changed.Set();}}
    public void Dispose()
    {
        lock(gate){if(disposed)return;disposed=true;pending=null;epoch++;changed.Set();if(worker is null)changed.Dispose();}
    }

    private void Run()
    {
        dynamic? voice=null;
        try
        {
            var type=Type.GetTypeFromProgID("SAPI.SpVoice",throwOnError:false);
            if(type is null){status("Локальная озвучка Windows недоступна.");return;}
            voice=Activator.CreateInstance(type);
            if(voice is null){status("Локальная озвучка Windows недоступна.");return;}
            while(true)
            {
                changed.WaitOne();
                string? text,chosen;int speed,version;bool done;
                lock(gate){done=disposed;text=pending;pending=null;chosen=voiceName;speed=rate;version=epoch;}
                voice.Speak("",19); // ASYNC | PURGE_BEFORE_SPEAK | IS_NOT_XML
                if(done)return;
                if(text is null)continue;
                if(!LocalVoiceDevices.SetOutput(voice,outputId)){status("Выбранное устройство воспроизведения недоступно. Проверь настройки OpsDock.");continue;}
                ConfigureVoice(voice,chosen,speed);
                lock(gate){if(disposed || version!=epoch)continue;}
                voice.Speak(text,19);
                // Only this STA calls SAPI; cancel within one short polling interval.
                while(!voice.WaitUntilDone(50))
                {
                    bool cancel;
                    lock(gate){cancel=disposed || version!=epoch;}
                    if(cancel){voice.Speak("",19);break;}
                }
            }
        }
        catch(Exception ex) when(ex is COMException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException)
        {
            status("Не удалось озвучить локально: проверь установленные голоса Windows.");
        }
        finally
        {
            object? rawVoice=voice;
            if(rawVoice is not null && Marshal.IsComObject(rawVoice)){try{((dynamic)rawVoice).Speak("",19);}catch(Exception){} Marshal.FinalReleaseComObject(rawVoice);}
            lock(gate){worker=null;if(disposed)changed.Dispose();}
        }
    }
    private void ConfigureVoice(dynamic voice,string? name,int speed)
    {
        voice.Rate=speed;
        dynamic? tokens=null;dynamic? all=null;dynamic? chosen=null;
        try
        {
            // SAPI enumerates installed desktop voices; Russian first, explicit selected voice preferred.
            tokens=voice.GetVoices("Language=419","");
            if(name is not null)
            {
                all=voice.GetVoices("","");
                for(int i=0;i<(int)all.Count;i++)
                {
                    dynamic t=all.Item(i);
                    if(string.Equals((string)t.GetDescription(0),name,StringComparison.OrdinalIgnoreCase)){chosen=t;break;}
                    if(Marshal.IsComObject(t))Marshal.ReleaseComObject(t);
                }
            }
            if(chosen is null)
            {
                for(int i=0;i<(int)tokens.Count;i++)
                {
                    dynamic t=tokens.Item(i);
                    if(((string)t.GetDescription(0)).Contains("Irina",StringComparison.OrdinalIgnoreCase)){chosen=t;break;}
                    if(Marshal.IsComObject(t))Marshal.ReleaseComObject(t);
                }
            }
            if(chosen is null && (int)tokens.Count>0)chosen=tokens.Item(0);
            if(chosen is not null)voice.Voice=chosen;
            else status("Русский голос Windows не найден; используется системный голос.");
        }
        finally
        {
            if(chosen is not null && Marshal.IsComObject(chosen))Marshal.ReleaseComObject(chosen);
            if(tokens is not null && Marshal.IsComObject(tokens))Marshal.ReleaseComObject(tokens);
            if(all is not null && Marshal.IsComObject(all))Marshal.ReleaseComObject(all);
        }
    }
}
