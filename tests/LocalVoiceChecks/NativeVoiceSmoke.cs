using OpsDock.App;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>Explicit synthetic Windows-only smoke: SAPI writes a generated phrase to a unique temporary WAV, no microphone.</summary>
internal static class NativeVoiceSmoke
{
    internal static async Task RunAsync(string path)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows native smoke only.");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var recognizer=new LocalVoiceWhisper();
        await recognizer.VerifyAsync(path,limit.Token);
        Console.WriteLine("PASS pinned model exists and SHA matches");
        var temp=Path.Combine(Path.GetTempPath(),"OpsDock-voice-synthetic-"+Guid.NewGuid().ToString("N")+".wav");
        float[]? samples=null;
        try
        {
            var generated=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread=new Thread(()=>{try{Generate(temp);generated.TrySetResult();}catch(Exception ex){generated.TrySetException(ex);}}){IsBackground=true};
            thread.SetApartmentState(ApartmentState.STA);thread.Start();
            await generated.Task.WaitAsync(limit.Token).ConfigureAwait(false);
            samples=ReadWave(temp);
            Console.WriteLine("PASS local Russian SAPI synthetic wave (no microphone)");
            var text=await recognizer.RecognizeAsync(path,samples,limit.Token);
            var intent=LocalVoiceParser.Parse(text);
            if(intent.Kind!=LocalVoiceCommand.Invoke || intent.Index!=2)throw new InvalidOperationException("Synthetic phrase not recognized as expected: "+text);
            Console.WriteLine("PASS local Whisper recognized synthetic command; no callback dispatched");
        }
        finally{if(samples is not null)Array.Clear(samples);try{File.Delete(temp);}catch(IOException){}}
    }
    private static void Generate(string path)
    {
        dynamic? voice=null,stream=null,format=null,tokens=null,token=null;
        try
        {
            voice=Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice",true)!);
            stream=Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpFileStream",true)!);
            format=Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpAudioFormat",true)!);
            if(voice is null||stream is null||format is null)throw new InvalidOperationException("SAPI unavailable.");
            tokens=voice.GetVoices("Language=419","");
            if(tokens is null||(int)tokens.Count==0)throw new InvalidOperationException("No Russian SAPI voice.");
            token=tokens.Item(0);voice.Voice=token;voice.Rate=-1;
            format.Type=18; // SAFT16kHz16BitMono
            stream.Format=format;stream.Open(path,3,false);
            voice.AudioOutputStream=stream;voice.Speak("нажми два",16);stream.Close();
        }
        finally{Release(token);Release(tokens);Release(voice);Release(stream);Release(format);}
    }
    private static void Release(object? obj){if(obj is not null&&Marshal.IsComObject(obj))Marshal.FinalReleaseComObject(obj);}
    private static float[] ReadWave(string path)
    {
        using var f=File.OpenRead(path);using var r=new BinaryReader(f,Encoding.ASCII);
        string ReadTag()=>Encoding.ASCII.GetString(r.ReadBytes(4));
        if(ReadTag()!="RIFF")throw new InvalidDataException("RIFF required.");_=r.ReadUInt32();
        if(ReadTag()!="WAVE")throw new InvalidDataException("WAVE required.");
        bool valid=false;
        while(f.Position+8<=f.Length)
        {
            string tag=ReadTag();uint length=r.ReadUInt32();long end=f.Position+length;
            if(end>f.Length)throw new InvalidDataException("Invalid WAV chunk.");
            if(tag=="fmt " && length>=16)
            {valid=r.ReadUInt16()==1&&r.ReadUInt16()==1&&r.ReadUInt32()==16000;_=r.ReadUInt32();_=r.ReadUInt16();valid&=r.ReadUInt16()==16;}
            if(tag=="data"&&valid)
            {
                if(length>16000*2*15 || length<8000 || length%2!=0)throw new InvalidDataException("Unexpected synthetic WAV duration.");
                float[] samples=new float[length/2];for(int i=0;i<samples.Length;i++)samples[i]=r.ReadInt16()/32768f;return samples;
            }
            f.Position=end+(length&1);
        }
        throw new InvalidDataException("Expected 16 kHz PCM mono data not found.");
    }
}
