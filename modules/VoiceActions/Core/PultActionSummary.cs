using System.Text.Json;

namespace OpsDock.VoiceActions;

public sealed record PultActionSummary(string State,string? Cursor);

public sealed class PultActionSummaryStore(string root)
{
    private readonly string path=Path.Combine(root,"pult-last-action.v1.json");
    private static bool Valid(PultActionSummary? value)=>value is {State:"confirmed" or "awaiting-check" or "refused" or "unverified",
        Cursor:null or "restored" or "not_moved" or "left_under_user_control"};
    public PultActionSummary? Read()
    {
        try
        {
            using var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(f.Length>500)return null;
            var v=JsonSerializer.Deserialize<PultActionSummary>(f);
            return Valid(v)?v:null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    public void Observe(Operation op,string reply,Result outcome)
    {
        bool direct=op is Operation.MediaPlay or Operation.MediaPause or Operation.MediaSeek or Operation.AudioSet or
            Operation.WallpaperSet or Operation.SteamGameOpen;
        bool visual=op is Operation.VisualGestureProposal or Operation.VisualLayoutProposal or Operation.AppSessionVerify;
        bool cursor=op==Operation.AppSessionClose&&outcome.cursor_state is "restored" or "not_moved" or "left_under_user_control";
        if(!direct&&!visual&&!cursor)return;
        using var guard=new Mutex(false,@"Local\OpsDock.Pult.LastActionSummary");
        bool entered;
        try{entered=guard.WaitOne(120);}catch(AbandonedMutexException){entered=true;}
        if(!entered)return;
        string? temp=null;
        try
        {
            PultActionSummary? value;
            if(cursor)
            {
                value=Read();
                if(value is null||outcome.cursor_state=="not_moved")return;
                value=value with{Cursor=outcome.cursor_state};
            }
            else
            {
                string state=reply switch
                {
                    "confirmed" when outcome.display_verified||op==Operation.VisualLayoutProposal&&outcome.verified_window=>"confirmed",
                    "requested_unverified" when op==Operation.VisualGestureProposal&&outcome.action_sent=>"awaiting-check",
                    "rejected" or "needs_user_focus" or "unavailable"=>"refused",
                    _=>"unverified"
                };
                value=new(state,outcome.cursor_state is "restored" or "left_under_user_control"?outcome.cursor_state:null);
            }
            Directory.CreateDirectory(root);
            temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(f,value);
            File.Move(temp,path,true);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        finally
        {
            if(temp is not null)try{File.Delete(temp);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            guard.ReleaseMutex();
        }
    }
}