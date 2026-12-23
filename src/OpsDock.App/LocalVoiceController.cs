namespace OpsDock.App;

/// <summary>Explicit, bounded push-to-talk session; semantic-only callback. No screen APIs, cloud calls or global input.</summary>
internal sealed class LocalVoiceController : IDisposable
{
    private sealed class Utterance(CancellationTokenSource cancel,ILocalVoiceCapture source)
    {internal readonly CancellationTokenSource Cancel=cancel;internal readonly ILocalVoiceCapture Source=source;internal bool Ending;}
    private static readonly SemaphoreSlim WhisperGate=new(1,1);
    private readonly object gate=new();
    private readonly Action<double> level;
    private readonly Action<string> transcript,status;
    private readonly Func<LocalVoiceIntent,CancellationToken,Task<string>> command;
    private readonly ILocalVoiceRecognizer recognizer;
    private readonly Func<Action<double>,CancellationToken,ILocalVoiceCapture> capture;
    private readonly ILocalVoiceSpeaker speaker;
    private CancellationTokenSource? session;
    private Utterance? active;
    private bool enabled,muted=true,ready,speechOnly,reportSpeech,disposed;
    private string? model,lastReport;

    internal LocalVoiceController(Action<double> level,Action<string> transcript,Action<string> status,Func<LocalVoiceIntent,CancellationToken,Task<string>> command)
        : this(level,transcript,status,command,LocalAudioPreferences.Read()) {}
    private LocalVoiceController(Action<double> level,Action<string> transcript,Action<string> status,Func<LocalVoiceIntent,CancellationToken,Task<string>> command,LocalAudioPreferences audio)
        : this(level,transcript,status,command,new LocalVoiceWhisper(),(l,t)=>new LocalVoiceCapture(l,t,audio.InputId),new LocalVoiceSpeaker(status,audio.OutputId)) {}
    internal LocalVoiceController(Action<double> level,Action<string> transcript,Action<string> status,Func<LocalVoiceIntent,CancellationToken,Task<string>> command,ILocalVoiceRecognizer recognizer,Func<Action<double>,CancellationToken,ILocalVoiceCapture> capture,ILocalVoiceSpeaker speaker)
    {this.level=level;this.transcript=transcript;this.status=status;this.command=command;this.recognizer=recognizer;this.capture=capture;this.speaker=speaker;}

    internal bool IsEnabled{get{lock(gate)return enabled;}}
    internal bool IsMuted{get{lock(gate)return muted;}}
    internal bool IsModelReady{get{lock(gate)return ready;}}
    internal bool IsRecording{get{lock(gate)return active is {Ending:false} u && !u.Source.Completion.IsCompleted;}}
    internal bool HasPendingUtterance{get{lock(gate)return active is {Ending:false};}}
    internal void StartSpeechOnly()
    {
        Stop();lock(gate){if(disposed)return;session=new();enabled=true;speechOnly=true;muted=true;}
        status("Локальная озвучка. Микрофон не используется.");
    }
    internal void Start(string? modelPath=null)
    {
        Stop();
        CancellationTokenSource current;
        lock(gate){if(disposed)return;current=session=new();enabled=true;muted=true;speechOnly=false;ready=false;}
        status("Проверяю локальную модель Whisper… Микрофон выключен.");
        _=Task.Run(async()=>
        {
            try
            {
                var path=recognizer.FindModel(modelPath);
                if(path is null){if(IsCurrent(current))status("Модель ggml-base.bin не найдена. Укажи уже скачанную модель OpsDock; микрофон не запущен.");return;}
                await recognizer.VerifyAsync(path,current.Token).ConfigureAwait(false);
                lock(gate){if(!ReferenceEquals(session,current)||current.IsCancellationRequested)return;model=path;ready=true;}
                if(IsCurrent(current))status("Whisper готов локально. Разреши микрофон и нажми запись.");
            }
            catch(OperationCanceledException){}
            catch(Exception){if(IsCurrent(current))status("Локальная модель не прошла проверку. Микрофон не запущен.");}
        });
    }
    private bool IsCurrent(CancellationTokenSource source){lock(gate)return enabled&&ReferenceEquals(session,source)&&!source.IsCancellationRequested;}
    private bool IsCurrent(Utterance u){lock(gate)return enabled&&!muted&&ReferenceEquals(active,u)&&!u.Cancel.IsCancellationRequested;}
    internal void SetMuted(bool value)
    {
        Utterance? u=null;
        lock(gate){if(!enabled||speechOnly)return;muted=value;if(value){u=active;active=null;}}
        if(value){CancelPending(u);level(0);transcript("");status("Микрофон выключен. Запись и ожидающие команды отменены.");}
        else status(IsModelReady?"Микрофон разрешён. Нажми запись.":"Модель ещё не готова. Запись недоступна.");
    }
    internal void BeginPushToTalk()
    {
        string? failure=null;
        lock(gate)
        {
            if(!enabled||speechOnly||muted)failure="Сначала разреши микрофон в локальном режиме.";
            else if(!ready||model is null)failure="Нет проверенной локальной модели речи.";
            else if(active is not null)failure="Предыдущая фраза ещё обрабатывается.";
            else
            {
                var c=CancellationTokenSource.CreateLinkedTokenSource(session!.Token);
                speaker.Cancel();
                try
                {
                    var cancelToken=c.Token;
                    var src=capture(l=>{if(!cancelToken.IsCancellationRequested)level(l);},cancelToken);
                    active=new(c,src);
                    _=src.Completion.ContinueWith(t=>
                    {
                        if(t.IsFaulted&&!cancelToken.IsCancellationRequested)status("Запись не удалась. Проверь микрофон и закончи попытку.");
                        else if(!cancelToken.IsCancellationRequested)status("Запись завершена. Нажми «Готово» для распознавания.");
                    },TaskScheduler.Default);
                }
                catch(Exception){c.Dispose();failure="Не удалось начать запись микрофона.";}
            }
        }
        if(failure is not null)status(failure);
        else{transcript("");status("Запись микрофона (до 15 секунд)…");}
    }
    internal async Task EndPushToTalkAsync()
    {
        Utterance u;string path;
        lock(gate)
        {
            if(active is not {Ending:false} x)return;
            x.Ending=true;u=x;path=model??"";
        }
        float[]? samples=null;
        try
        {
            u.Source.Release();
            samples=await u.Source.Completion.ConfigureAwait(false);
            if(!IsCurrent(u))return;
            status("Распознаю локально…");
            await WhisperGate.WaitAsync(u.Cancel.Token).ConfigureAwait(false);
            string text;
            try{text=await Task.Run(()=>recognizer.RecognizeAsync(path,samples,u.Cancel.Token),u.Cancel.Token).ConfigureAwait(false);}
            finally{WhisperGate.Release();}
            if(!IsCurrent(u))return;
            transcript(text);
            var intent=LocalVoiceParser.Parse(text);
            if(intent.Kind==LocalVoiceCommand.Unknown)
            {
                const string question="Не понял команду. Скажи «список», «выбери два», «нажми два», «прокрути вниз» или «стоп».";
                status(question);Speak(question);return;
            }
            if(intent.Kind==LocalVoiceCommand.Repeat)
            {
                string? last;lock(gate)last=lastReport;
                if(last is null){status("Пока нет отчёта, который можно повторить.");Speak("Пока нет отчёта.");}
                else Speak(last,report:true);
                return;
            }
            u.Cancel.Token.ThrowIfCancellationRequested();
            if(!IsCurrent(u))return;
            // Callback owns target scope, consent and action authorization. Never substitute global input.
            var result=await command(intent,u.Cancel.Token).ConfigureAwait(false);
            if(!IsCurrent(u))return;
            result=string.IsNullOrWhiteSpace(result)?"Ответ не получен.":result;
            lock(gate){if(!IsCurrent(u))return;lastReport=result;if(reportSpeech)speaker.Speak(result);}
            if(IsCurrent(u))status(result);
        }
        catch(OperationCanceledException){}
        catch(Exception){if(IsCurrent(u))status("Не удалось обработать голосовую команду локально. Действие не повторяю.");}
        finally
        {
            if(samples is not null)Array.Clear(samples);
            lock(gate){if(ReferenceEquals(active,u))active=null;}
            u.Source.Dispose();u.Cancel.Dispose();if(!IsRecording)level(0);
        }
    }
    internal void SetReportSpeech(bool value)
    {lock(gate)reportSpeech=value;if(!value)speaker.Cancel();}
    internal void SetVoice(string? name,int rate)=>speaker.Configure(name,rate);
    internal void Speak(string text,bool report=false)
    {
        lock(gate){if(!enabled||disposed||(report&&!reportSpeech))return;speaker.Speak(text);}
    }
    internal void CancelSpeech()=>speaker.Cancel();
    internal void Stop()
    {
        Utterance? u;CancellationTokenSource? s;
        lock(gate){enabled=false;ready=false;muted=true;speechOnly=false;model=null;lastReport=null;u=active;active=null;s=session;session=null;}
        s?.Cancel();
        CancelPending(u);
        speaker.Cancel();level(0);transcript("");
    }
    private static void CancelPending(Utterance? u)
    {
        if(u is null)return;
        try{u.Cancel.Cancel();}catch(ObjectDisposedException){}
        u.Source.Discard();
        if(!u.Ending)_=u.Source.Completion.ContinueWith(t=>
        {
            if(t.IsCompletedSuccessfully)Array.Clear(t.Result);
            _=t.Exception;u.Source.Dispose();u.Cancel.Dispose();
        },TaskScheduler.Default);
    }
    internal void StopRecording()=>SetMuted(true);
    public void Dispose(){Stop();lock(gate)disposed=true;speaker.Dispose();}
}
