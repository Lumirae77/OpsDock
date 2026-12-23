using OpsDock.App;
using System.Collections.Concurrent;

static class Program
{
    static int checks;
    static void Check(bool success,string label){if(!success)throw new Exception(label);Console.WriteLine("PASS "+label);checks++;}
    static async Task Eventually(Func<bool> condition)
    {
        for(int i=0;i<200&&!condition();i++)await Task.Delay(10);
        if(!condition())throw new TimeoutException("state timeout");
    }
    sealed class Recognizer : ILocalVoiceRecognizer
    {
        internal string Output="нажми два";
        internal bool HasModel=true,Wait;
        internal TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? FindModel(string? path)=>HasModel?"fake-local-model":null;
        public Task VerifyAsync(string path,CancellationToken t)=>Task.CompletedTask;
        public async Task<string> RecognizeAsync(string path,float[] samples,CancellationToken t)
        {Started.TrySetResult();if(Wait)await Task.Delay(TimeSpan.FromSeconds(30),t);t.ThrowIfCancellationRequested();return Output;}
    }
    sealed class Capture : ILocalVoiceCapture
    {
        private readonly TaskCompletionSource<float[]> tcs=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Discarded;
        public Task<float[]> Completion=>tcs.Task;
        public void Release()=>tcs.TrySetResult([0.3f,0.2f]);
        public void Discard(){Discarded=true;tcs.TrySetResult([]);}
        public void Dispose()=>Discard();
    }
    sealed class Speaker : ILocalVoiceSpeaker
    {
        internal ConcurrentQueue<string> Words=new();internal int Cancels;
        public void Speak(string t)=>Words.Enqueue(t);
        public void Cancel()=>Interlocked.Increment(ref Cancels);
        public void Configure(string? n,int r){}
        public void Dispose(){}
    }
    static async Task Main(string[] args)
    {
        if(args.Length==2&&args[0]=="--native-smoke"){await NativeVoiceSmoke.RunAsync(args[1]);return;}
        Check(LocalVoiceParser.Parse("СПИСОК!").Kind==LocalVoiceCommand.Observe,"observe");
        Check(LocalVoiceParser.Parse("Нажми элемент 3.").Index==3,"indexed invoke");
        Check(LocalVoiceParser.Parse("выбери два").Kind==LocalVoiceCommand.Select,"Russian number");
        Check(LocalVoiceParser.Parse("scroll down").Kind==LocalVoiceCommand.ScrollDown,"scroll");
        Check(LocalVoiceParser.Parse("переключи 6").Kind==LocalVoiceCommand.Toggle,"toggle");
        Check(LocalVoiceParser.Parse("раскрой").Kind==LocalVoiceCommand.Expand,"expand current");
        Check(LocalVoiceParser.Parse("сверни").Kind==LocalVoiceCommand.Collapse,"collapse current");
        Check(LocalVoiceParser.Parse("Введи Привет Мир!").Text=="Привет Мир","dictation preserves case");
        Check(LocalVoiceParser.Parse("стоп").Kind==LocalVoiceCommand.Stop,"stop");
        Check(LocalVoiceParser.Parse("повтори").Kind==LocalVoiceCommand.Repeat,"repeat");
        Check(LocalVoiceParser.Parse("нажми 0").Kind==LocalVoiceCommand.Unknown,"zero ref rejected");
        Check(LocalVoiceParser.Parse("нажми 100").Kind==LocalVoiceCommand.Unknown,"large ref rejected");
        Check(LocalVoiceParser.Parse("нажми два и открой терминал").Kind==LocalVoiceCommand.Unknown,"compound command rejected");
        Check(LocalVoiceParser.Parse("пожалуйста нажми 2").Kind==LocalVoiceCommand.Unknown,"unknown not guessed");
        Check(LocalVoiceParser.Parse("нажми\u202e2").Kind==LocalVoiceCommand.Unknown,"format char rejected");
        Check(LocalVoiceParser.Parse("запусти powershell").Kind==LocalVoiceCommand.Unknown,"shell rejected");
        Check(LocalVoiceParser.Parse("введи").Kind==LocalVoiceCommand.Unknown,"empty dictation rejected");
        Check(LocalVoiceParser.Parse(new string('x',1025)).Kind==LocalVoiceCommand.Unknown,"length bound");
        var devices=new[]{new LocalAudioDevice("mic-a","Mic",9),new LocalAudioDevice("mic-b","Mic",4)};
        Check(LocalVoiceDevices.ResolveInput("mic-b",devices)==4,"selected microphone actual waveIn ID");
        Check(LocalVoiceDevices.ResolveInput(null,devices)==uint.MaxValue,"default microphone mapper");
        bool missing=false;try{LocalVoiceDevices.ResolveInput("missing",devices);}catch(InvalidOperationException){missing=true;}
        Check(missing,"missing selected microphone fails closed");
        var choices=LocalVoiceDevices.Choices(devices,"missing","Default","Unavailable");
        Check(choices.Length==4&&choices[LocalVoiceDevices.SelectedIndex(choices,"missing")].Id=="missing","missing device visible and selection retained");
        var fakeVoice=new FakeVoice();
        Check(LocalVoiceDevices.SetOutput(fakeVoice,"output-b")&&fakeVoice.AudioOutput.Id=="output-b","selected SAPI output is assigned");
        Check(!LocalVoiceDevices.SetOutput(fakeVoice,"missing")&&fakeVoice.AudioOutput.Id=="output-b","missing SAPI output rejects, no fallback");
        var output=new float[16000];
        var pcm=new LocalVoicePcm(48000,2);
        var samples=Enumerable.Repeat((short)8192,96000).ToArray();
        int produced=pcm.Append(samples,output,0,out double measured);
        Check(produced==16000&&Math.Abs(output[123]-.25)<.001&&Math.Abs(measured-.75)<.001,"48k stereo becomes 16k and actual RMS");
        pcm=new LocalVoicePcm(44100,1);
        Check(pcm.Append(new short[44100],output,0,out measured)==16000&&measured==0,"44.1k mono silence remains zero");
        var rec=new Recognizer();var speaker=new Speaker();Capture? last=null;int created=0,commands=0;LocalVoiceIntent? routed=null;
        using var c=new LocalVoiceController(_=>{},_=>{},_=>{},(i,t)=>{t.ThrowIfCancellationRequested();routed=i;commands++;return Task.FromResult("отчёт");},rec,(_,_)=>{created++;return last=new();},speaker);
        c.Start();await Eventually(()=>c.IsModelReady);
        Check(c.IsMuted,"session starts muted");c.BeginPushToTalk();Check(created==0,"no implicit microphone");
        c.SetMuted(false);Check(created==0,"unmute does not capture");
        c.BeginPushToTalk();Check(created==1&&c.IsRecording&&c.HasPendingUtterance,"explicit PTT");
        last!.Release();Check(!c.IsRecording&&c.HasPendingUtterance,"expired capture remains ready for Done");
        await c.EndPushToTalkAsync();Check(commands==1&&routed?.Index==2,"route selected intent exactly once");
        Check(speaker.Words.IsEmpty,"reports muted by default");
        c.SetReportSpeech(true);c.BeginPushToTalk();await c.EndPushToTalkAsync();Check(commands==2&&speaker.Words.TryDequeue(out var report)&&report=="отчёт","report speech toggle");
        rec.Output="unknown";c.BeginPushToTalk();await c.EndPushToTalkAsync();Check(commands==2&&speaker.Words.TryDequeue(out var question)&&question.Contains("Не понял"),"unknown clarification only");
        c.BeginPushToTalk();c.SetMuted(true);Check(last!.Discarded&&!c.HasPendingUtterance&&!c.IsRecording,"mute discards and clears capture");
        await c.EndPushToTalkAsync();Check(commands==2,"mute prevents pending command");
        c.SetMuted(false);rec.Output="нажми 1";rec.Wait=true;rec.Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        c.BeginPushToTalk();var ending=c.EndPushToTalkAsync();await rec.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));c.Stop();await ending;
        Check(commands==2&&!c.IsEnabled&&!c.HasPendingUtterance,"Stop cancels active recognition");
        c.StartSpeechOnly();c.SetMuted(false);c.BeginPushToTalk();Check(c.IsMuted&&!c.IsModelReady&&!c.HasPendingUtterance,"speech-only cannot capture");
        c.Stop();rec.HasModel=false;rec.Wait=false;c.Start();await Task.Delay(30);c.SetMuted(false);c.BeginPushToTalk();Check(!c.IsModelReady&&!c.HasPendingUtterance,"absent model fail closed");
        Console.WriteLine($"{checks} local voice checks passed (fake capture/STT/speaker; no native microphone or SAPI).");
    }
}

public sealed class FakeVoice
{
    public FakeToken AudioOutput {get;set;}=new("default");
    public FakeTokens GetAudioOutputs(string required,string optional)=>new();
}
public sealed class FakeTokens
{
    public int Count=>2;
    public FakeToken Item(int i)=>new(i==0?"output-a":"output-b");
}
public sealed record FakeToken(string Id);