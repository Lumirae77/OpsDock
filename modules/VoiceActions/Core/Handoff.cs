using System.Text;
using System.Text.Json;

namespace OpsDock.VoiceActions;

public enum OfferStatus { Available, Busy, Unavailable }
public record Receipt(string Id,Operation Operation,string Status,Result Data,long Expires);
public record Offer(Request Request,long QueuedAt=0);

public static class HandoffPolicy
{
    public static bool Deferred(Operation op)=>op is Operation.AppSessionOpen or Operation.AppSessionFrame or Operation.AppSessionVerify or Operation.AppSessionClose or Operation.VisualLayoutProposal or Operation.VisualGestureProposal or Operation.VisualCalculatorClick or Operation.ScreenPrimary or Operation.ScreenSecondary or Operation.NotepadProof or Operation.DigitSeven or Operation.SettingsOpen or Operation.ExplorerOpen
        or Operation.StartPrimary or Operation.StartSecondary or Operation.SettingsFocus or Operation.ExplorerFocus
        or Operation.LabEditorClick or Operation.LabEditorType or Operation.LabScrollDown or Operation.LabScrollUp or Operation.LabPhysicalClick or Operation.LabWindowSequence;
    public static string? Explain(Operation op)=>op switch
    {
        Operation.LabWindowSequence=>"Создать тестовое окно OpsDock, проверить фокус, свернуть, восстановить, развернуть и восстановить окно.",
        Operation.VisualLayoutProposal=>"Изменить положение или состояние одного подтверждённого окна, без мыши.",
        Operation.VisualGestureProposal=>"Жест по свежему кадру в одном окне Калькулятора, только в специально запущенной пробе.",
        Operation.VisualCalculatorClick=>"Один клик по цифре 7 в подтверждённом Калькуляторе. После разрешения переключитесь на Калькулятор за 3 секунды. В другом окне клик отменится.",
        Operation.ScreenPrimary=>"Снять весь основной монитор. На кадре будут видны все открытые окна этого монитора. Кадр передаётся из памяти без записи в файл.",
        Operation.ScreenSecondary=>"Снять весь второй монитор. На кадре будут видны все открытые окна этого монитора. Кадр передаётся из памяти без записи в файл.",
        Operation.NotepadProof=>"Открыть новый пустой классический Блокнот на мониторе панели. Проверить фокус, ввести 160 тестовых строк, прокрутить, поставить каретку одним адресным кликом и очистить свой текст без сохранения.",
        Operation.DigitSeven=>"Ввести только цифру 7 в свежем Microsoft Calculator, открытом этой панелью. Исходный экран должен показывать 0.",
        Operation.SettingsOpen=>"Открыть только главную страницу Настроек Windows, без изменений.",
        Operation.ExplorerOpen=>"Открыть Проводник, не заглядывать в файлы.",
        Operation.StartPrimary=>"Открыть штатный «Пуск» на основном мониторе.",
        Operation.StartSecondary=>"Запросить «Пуск» на подтверждённой панели второго монитора.",
        Operation.SettingsFocus=>"Запросить фокус одного подтверждённого окна Настроек.",
        Operation.ExplorerFocus=>"Запросить фокус одного подтверждённого окна Проводника.",
        Operation.LabEditorClick=>"В своём тестовом редакторе поставить каретку одним кликом по свежему снимку.",
        Operation.LabEditorType=>"В своём пустом редакторе напечатать фиксированную фразу «Привет, это Толян» после разрешения снимка.",
        Operation.LabScrollDown=>"Прокрутить свой тестовый список вниз на 3 строки после разрешения снимка.",
        Operation.LabScrollUp=>"Прокрутить свой тестовый список вверх на 2 строки после разрешения снимка.",
        Operation.LabPhysicalClick=>"Открыть свой тестовый стенд физического клика; в нём понадобится отдельная кнопка разрешения.",
        _=>null
    };
    public static bool ReceiptStatus(string s)=>s is "confirmed" or "executing" or "waiting_for_window_consent" or "rejected" or "needs_user_focus" or "requested_unverified" or "cancelled";
}
public interface IHandoff
{
    OfferStatus Enqueue(Request request);
    Receipt? Read(string requestId);
    Request? Peek();
    Request? Claim(Request expected);
    bool Complete(Request request,string status,Result data);
}

// An explicitly polled, same-user single slot. The file is not consent. The WPF click is the only consent.
public sealed class FileHandoff(string dedicatedRoot,TimeProvider clock):IHandoff
{
    private readonly string _profile=Path.GetFullPath(dedicatedRoot);
    public static FileHandoff Create()=>new(BridgeHome.Root,TimeProvider.System);
    private string Dir=>Path.Combine(_profile,"consent-handoff");
    private string Pending=>Path.Combine(Dir,"pending.json");
    private string ReceiptPath(string id)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(id));
        return Path.Combine(Dir, Convert.ToHexString(hash) + ".receipt");
    }
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private const long RetentionMs = 86400000;
    private static bool InProgress(string status) => status is "claimed" or "executing" or "waiting_for_window_consent";

    private Receipt? LoadReceipt(string id) => ReadFile<Receipt>(ReceiptPath(id)) is {} value && value.Id == id ? value : null;

    // Persist the claim before dispatch. A crash can lose evidence, never grant another attempt.
    private void Save(Request r, string status, Result data) =>
        Write(ReceiptPath(r.Id), new Receipt(r.Id, r.Operation, status, data, Now + RetentionMs), true);

    private Request? Current()
    {
        if (ReadOffer() is not {} r) return null;
        var receipt = LoadReceipt(r.Id);
        if (receipt is not null && !InProgress(receipt.Status))
        {
            File.Delete(Pending);
            return null;
        }
        if (r.ExpiryMs > Now) return r;
        if (receipt is null) Save(r,"expired",new("expired_before_consent"));
        else Save(r,"requested_unverified",receipt.Status=="executing" ? receipt.Data : new("claim_expired_no_retry"));
        File.Delete(Pending);
        return null;
    }

    public OfferStatus Enqueue(Request r) => Locked(OfferStatus.Unavailable, () => {
        if (!HandoffPolicy.Deferred(r.Operation) || !Router.ValidId(r.Id) || r.ExpiryMs <= Now || r.ExpiryMs-Now > 120000)
            return OfferStatus.Unavailable;
        if (Current() is not null) return OfferStatus.Busy;
        int retained = 0;
        foreach (var path in Directory.EnumerateFiles(Dir,"*.receipt"))
        {
            if (ReadFile<Receipt>(path) is not {} old || !Router.ValidId(old.Id) || ReceiptPath(old.Id) != path)
                return OfferStatus.Unavailable;
            if (old.Expires <= Now) File.Delete(path);
            else if (++retained >= 512) return OfferStatus.Unavailable;
        }
        if (File.Exists(Pending) || File.Exists(ReceiptPath(r.Id))) return OfferStatus.Unavailable;
        Write(Pending,new Offer(r,Now),false);
        return OfferStatus.Available;
    });
    // Watch only the one inbox file. The watcher is a wakeup, never permission to process.
    public FileSystemWatcher? WatchInbox(Action signal)
    {
        if(!Locked(false,()=>true))return null;
        FileSystemWatcher? watch=null;
        try
        {
            watch=new FileSystemWatcher(Dir,"pending.json"){NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite};
            watch.Created+=(_,_)=>signal();
            watch.Renamed+=(_,_)=>signal();
            watch.Changed+=(_,_)=>signal();
            watch.EnableRaisingEvents=true;
            return watch;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
        {watch?.Dispose();return null;}
    }
    public Request? Peek() => Locked<Request?>(null, () =>
        Current() is {} r && !File.Exists(ReceiptPath(r.Id)) ? r : null);
    public bool QueuedSince(Request expected,long bootTime) => Locked(false,()=>Current()==expected &&
        ReadFile<Offer>(Pending) is {} recorded && recorded.Request==expected &&
        recorded.QueuedAt>=bootTime&&recorded.QueuedAt<=Now);
    public Request? Claim(Request expected) => Locked<Request?>(null, () => {
        if (Current() != expected || File.Exists(ReceiptPath(expected.Id))) return null;
        Save(expected,"claimed",new("local_consent_used"));
        return expected;
    });
    public bool Complete(Request r,string status,Result data) => Locked(false, () => {
        if (!HandoffPolicy.ReceiptStatus(status) || ReadOffer() != r || LoadReceipt(r.Id) is not {} receipt ||
            !InProgress(receipt.Status)) return false;
        Save(r,status,data);
        if (!InProgress(status)) File.Delete(Pending);
        return true;
    });
    // Watch only this request's receipt; intermediate claims are not confirmations.
    public async Task<Receipt?> ReadUntilAsync(string id,TimeSpan maxWait,CancellationToken cancel=default)
    {
        if(!Router.ValidId(id)||maxWait<=TimeSpan.Zero||maxWait>TimeSpan.FromSeconds(15))return null;
        static bool Terminal(Receipt r)=>!InProgress(r.Status)&&r.Status!="needs_local_confirmation";
        if(Read(id) is {} first&&Terminal(first))return first;
        if(!Locked(false,()=>true))return null;
        var signal=new SemaphoreSlim(0,1);
        FileSystemWatcher? watch=null;
        void Wake()
        {
            try{signal.Release();}catch(SemaphoreFullException){}catch(ObjectDisposedException){}
        }
        try
        {
            try
            {
                watch=new FileSystemWatcher(Dir,Path.GetFileName(ReceiptPath(id)))
                    {NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite};
                watch.Created+=(_,_)=>Wake();
                watch.Renamed+=(_,_)=>Wake();
                watch.Changed+=(_,_)=>Wake();
                watch.EnableRaisingEvents=true;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
            {watch?.Dispose();watch=null;}
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(maxWait);
            while(!timeout.IsCancellationRequested)
            {
                if(Read(id) is {} r&&Terminal(r))return r;
                await signal.WaitAsync(TimeSpan.FromMilliseconds(225),timeout.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        finally{watch?.Dispose();signal.Dispose();}
        return Read(id) is {} last&&Terminal(last)?last:null;
    }

    public Receipt? Read(string id) => Locked<Receipt?>(null, () => {
        if (!Router.ValidId(id)) return null;
        var current = Current();
        if (LoadReceipt(id) is {} receipt && receipt.Expires > Now) return receipt;
        return current is {} r && r.Id == id
            ? new Receipt(id,r.Operation,"needs_local_confirmation",new("pending_local_confirmation"),r.ExpiryMs)
            : null;
    });
    private Request? ReadOffer()
    {
        if(ReadFile<Offer>(Pending) is not {} offer)return null;
        var r=offer.Request;
        return HandoffPolicy.Deferred(r.Operation)&&Router.ValidId(r.Id)&&r.ExpiryMs>0?r:null;
    }
    private T Locked<T>(T denied,Func<T> op)
    {
        using var m=new Mutex(false,@"Local\OpsDock.ComputerControl.ConsentHandoff");
        bool owned;
        try{owned=m.WaitOne(400);}catch(AbandonedMutexException){owned=true;}
        if(!owned)return denied;
        try
        {
            if(Reparse(_profile)||Reparse(Dir)||Reparse(Pending))return denied;
            Directory.CreateDirectory(Dir);
            if(Reparse(Dir))return denied;
            return op();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {return denied;}
        finally{m.ReleaseMutex();}
    }
    private static bool Reparse(string path)=>(Directory.Exists(path)||File.Exists(path))&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;
    private static T? ReadFile<T>(string path) where T:class
    {
        if(!File.Exists(path)||Reparse(path))return null;
        using var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(f.Length is <2 or >1024)return null;
        var buffer=new byte[(int)f.Length];f.ReadExactly(buffer);
        return JsonSerializer.Deserialize<T>(buffer,new JsonSerializerOptions{MaxDepth=5});
    }
    private void Write<T>(string target,T value,bool overwrite)
    {
        if (Reparse(target)) throw new IOException("Unexpected link");
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(value);
        if(bytes.Length>1024)throw new IOException("Handoff record too large");
        string scratch=Path.Combine(Dir,Guid.NewGuid().ToString("N")+".own-tmp");
        try
        {
            using(var f=File.Open(scratch,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes);f.Flush(true);}
            File.Move(scratch,target,overwrite);
        }
        finally{if(File.Exists(scratch)&&!Reparse(scratch))File.Delete(scratch);}
    }
}
