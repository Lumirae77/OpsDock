using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpsDock.VoiceActions;

public enum Operation { Capabilities, Status, Open, DigitSeven, SettingsStatus, ExplorerStatus, SettingsOpen, ExplorerOpen, StartPrimary, StartSecondary, SettingsFocus, ExplorerFocus, LabEditorClick, LabEditorType, LabScrollDown, LabScrollUp, LabPhysicalClick, BridgeResult, NotepadProof, ScreenPrimary, ScreenSecondary, VisualCalculatorClick, VisualGestureProposal, VisualLayoutProposal, AudioStatus, AudioSet, AppSessionOpen, AppSessionFrame, AppSessionVerify, AppSessionClose, WallpaperStatus, WallpaperSet, SteamLibraryStatus, SteamGameStatus, SteamGameOpen, MediaStatus, MediaPlay, MediaPause, MediaSeek, LabWindowSequence }
public readonly record struct Request(string Id,Operation Operation,long ExpiryMs,string? FrameId=null,int? X=null,int? Y=null,GestureProposal? Gesture=null,LayoutProposal? Layout=null,VolumeProposal? Volume=null,string? SessionId=null,string? App=null,string? Monitor=null,string? Verification=null,string? ImagePath=null,string? GameName=null,string? Hint=null,string? Intent=null,string? Milestone=null,bool ReuseFrame=false,int? OffsetSeconds=null);
public record Result(string state,bool launched=false,bool verified_window=false,bool action_sent=false,bool display_verified=false,string[]? operations=null,string[]? hints=null,string? next_frame=null,string[]? hint_plan=null,string? protected_screen=null,string? work_screen=null,string? cursor_state=null);
public record Reply(string schema,string? request_id,string? operation,string status,Result? result)
{
    public const string Schema="opsdock.voiceactions.response.v1";
}
public enum Claim { Accepted, Duplicate, Unavailable }
public interface IReplay { Claim Reserve(string id,long expiryMs,long nowMs); }
public interface ICalculator
{
    (string Status,Result Data) Inspect();
    (string Status,Result Data) Open();
}
public interface IWindowsBridge { (string Status,Result Data) Inspect(bool settings); }
public sealed class Router(ICalculator calc,IReplay replay,TimeProvider clock,IWindowsBridge? windows=null,IHandoff? handoff=null,Func<int?>? audioLevel=null,Func<VolumeProposal,(string Status,Result Data)>? audioSet=null,Func<bool?>? wallpaperStatus=null,Func<string,(string Status,Result Data)>? wallpaperSet=null,Func<int?>? steamLibrary=null,Func<string,(string Status,Result Data)>? steamStatus=null,Func<string,(string Status,Result Data)>? steamOpen=null,Func<Request,(string Status,Result Data)>? media=null)
{
    public static readonly string[] Names=["bridge.capabilities","calculator.status","calculator.open","calculator.keypad.seven","windows.settings.status","windows.explorer.status","windows.settings.open","windows.explorer.open","windows.start.primary","windows.start.secondary","windows.settings.focus","windows.explorer.focus","lab.editor.click","lab.editor.type","lab.scroll.down","lab.scroll.up","lab.physical.click","bridge.result","notepad.blank.proof","desktop.screen.primary","desktop.screen.secondary","desktop.screen.calculator.click","desktop.screen.gesture","desktop.window.layout","desktop.audio.status","desktop.audio.set","pult.session.open","pult.session.frame","pult.session.verify","pult.session.close","desktop.wallpaper.status","desktop.wallpaper.set","steam.library.status","steam.game.status","steam.game.open","desktop.media.status","desktop.media.play","desktop.media.pause","desktop.media.seek","lab.window.sequence"];
    private static readonly Regex IdRule=new("\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,47}\\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    public static bool ValidId(string? id)=>id is not null&&IdRule.IsMatch(id);
    public static Reply Error(string status)=>new(Reply.Schema,null,null,status,null);
    public Reply Run(string json)
    {
        if(!TryParse(json,out var r))return Error("bad_request");
        Reply Echo(string status,Result? result=null)=>new(Reply.Schema,r.Id,Names[(int)r.Operation],status,result);
        long now=clock.GetUtcNow().ToUnixTimeMilliseconds();
        if(r.ExpiryMs<=now)return Echo("expired");
        if(r.ExpiryMs-now>120000)return Echo("bad_deadline");
        try
        {
            if(r.Operation==Operation.BridgeResult)
            {
                return handoff?.Read(r.Id) is {} receipt?Echo(receipt.Status,receipt.Data):Echo("no_result");
            }
            var c=replay.Reserve(r.Id,r.ExpiryMs,now);
            if(c!=Claim.Accepted)return Echo(c==Claim.Duplicate?"duplicate":"unavailable");
            if(handoff is not null&&HandoffPolicy.Deferred(r.Operation))
            {
                return handoff.Enqueue(r) switch
                {
                    OfferStatus.Available=>r.Operation is Operation.AppSessionOpen or Operation.AppSessionFrame or Operation.AppSessionVerify or Operation.AppSessionClose || r.SessionId is not null
                        ?Echo("queued_for_pult",new("queued_for_scoped_pult_host")):Echo("needs_local_confirmation",new("queued_in_opsdock_one_request")),
                    OfferStatus.Busy=>Echo("busy",new("another_local_request_is_pending")),
                    _=>Echo("unavailable")
                };
            }
            return r.Operation switch
            {
                Operation.AudioSet=>r.Volume is {} audio&&audioSet is not null?Map(audioSet(audio)):Echo("unavailable"),
                Operation.AudioStatus=>audioLevel?.Invoke() is >=0 and <=100 and var level?Echo("ok",new($"default_output_volume_{level}")):Echo("unavailable"),
                Operation.WallpaperStatus=>wallpaperStatus?.Invoke() is {} set?Echo("ok",new(set?"wallpaper_configured":"wallpaper_not_configured")):Echo("unavailable"),
                Operation.WallpaperSet=>r.ImagePath is {} path&&wallpaperSet is not null?Map(wallpaperSet(path)):Echo("unavailable"),
                Operation.SteamLibraryStatus=>steamLibrary?.Invoke() is {} total?Echo("ok",new($"steam_installed_games_{total}")):Echo("unavailable"),
                Operation.SteamGameStatus=>r.GameName is {} title&&steamStatus is not null?Map(steamStatus(title)):Echo("unavailable"),
                Operation.SteamGameOpen=>r.GameName is {} game&&steamOpen is not null?Map(steamOpen(game)):Echo("unavailable"),
                Operation.MediaStatus or Operation.MediaPlay or Operation.MediaPause or Operation.MediaSeek=>media is null?Echo("unavailable"):Map(media(r)),
                Operation.Capabilities=>Echo("ok",new("fixed_named_actions_local_only",operations:[..Names])),
                Operation.Status=>Map(calc.Inspect()),
                Operation.Open=>Map(calc.Open()),
                Operation.DigitSeven=>Echo("needs_local_confirmation",new("keypad_requires_opsdock_local_confirmation")),
                Operation.SettingsStatus=>windows is null?Echo("unavailable"):Map(windows.Inspect(true)),
                Operation.ExplorerStatus=>windows is null?Echo("unavailable"):Map(windows.Inspect(false)),
                Operation.SettingsOpen or Operation.ExplorerOpen or Operation.StartPrimary or Operation.StartSecondary or Operation.SettingsFocus or Operation.ExplorerFocus=>Echo("needs_local_confirmation",new("windows_action_requires_opsdock_local_confirmation")),
                _=>Echo("bad_request")
            };
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {return Echo("unavailable");}
        Reply Map((string Status,Result Data) value)=>Echo(value.Status,value.Data);
    }
    public static bool TryParse(string json,out Request request)
    {
        request=default;
        if(json.Length is <2 or >512)return false;
        try
        {
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=2});
            if(doc.RootElement.ValueKind!=JsonValueKind.Object)return false;
            var seen=new HashSet<string>(StringComparer.Ordinal);
            string? id=null,operation=null,frameId=null,sessionId=null,app=null,monitor=null,verification=null,imagePath=null,gameName=null,hint=null,intent=null,milestone=null;int? x=null,y=null,offsetSeconds=null;GestureProposal? gesture=null;LayoutProposal? layout=null;VolumeProposal? volume=null;long expiry=0;bool version=false,reuseFrame=false;
            foreach(var prop in doc.RootElement.EnumerateObject())
            {
                if(!seen.Add(prop.Name))return false;
                var val=prop.Value;
                switch(prop.Name)
                {
                    case "offset_seconds": if(val.ValueKind!=JsonValueKind.Number||!val.TryGetInt32(out int off)||off is < -1800 or > 1800 or 0)return false;offsetSeconds=off;break;
                    case "version": version=val.ValueKind==JsonValueKind.Number&&val.TryGetInt32(out int v)&&v==1;break;
                    case "id": if(val.ValueKind!=JsonValueKind.String)return false;id=val.GetString();break;
                    case "operation": if(val.ValueKind!=JsonValueKind.String)return false;operation=val.GetString();break;
                    case "expires_unix_ms": if(val.ValueKind!=JsonValueKind.Number||!val.TryGetInt64(out expiry)||expiry<=0)return false;break;
                    case "frame_id": if(val.ValueKind!=JsonValueKind.String)return false;frameId=val.GetString();break;
                    case "x": if(val.ValueKind!=JsonValueKind.Number||!val.TryGetInt32(out int px)||px is <0 or >10000)return false;x=px;break;
                    case "y": if(val.ValueKind!=JsonValueKind.Number||!val.TryGetInt32(out int py)||py is <0 or >10000)return false;y=py;break;
                    case "gesture": if(!GestureProposal.TryParse(val,out var proposal))return false;gesture=proposal;break;
                    case "layout": if(!LayoutProposal.TryParse(val,out var position))return false;layout=position;break;
                    case "volume": if(!VolumeProposal.TryParse(val,out var setting))return false;volume=setting;break;
                    case "session": if(val.ValueKind!=JsonValueKind.String)return false;sessionId=val.GetString();if(!ValidId(sessionId))return false;break;
                    case "app": if(val.ValueKind!=JsonValueKind.String)return false;app=val.GetString();if(app is not ("thorium" or "yandex-music" or "steam" or "windows-settings"))return false;break;
                    case "monitor": if(val.ValueKind!=JsonValueKind.String)return false;monitor=val.GetString();if(monitor is not ("primary" or "secondary" or "auto"))return false;break;
                    case "verification": if(val.ValueKind!=JsonValueKind.String)return false;verification=val.GetString();if(verification is not ("confirmed" or "not-confirmed"))return false;break;
                    case "intent": if(val.ValueKind!=JsonValueKind.String)return false;intent=val.GetString();if(!AppHints.Context(intent))return false;break;
                    case "reuse_frame": if(val.ValueKind!=JsonValueKind.True)return false;reuseFrame=true;break;
                    case "milestone": if(val.ValueKind!=JsonValueKind.String)return false;milestone=val.GetString();if(!AppHints.Milestone(milestone))return false;break;
                    case "hint": if(val.ValueKind!=JsonValueKind.String)return false;hint=val.GetString();if(!AppHints.Known(hint))return false;break;
                    case "image_path":
                        if(val.ValueKind!=JsonValueKind.String)return false;imagePath=val.GetString();
                        if(imagePath is not {Length:>4 and <=240}||imagePath.Any(char.IsControl)||
                           !Regex.IsMatch(imagePath,@"\A[A-Za-z]:[\\/]",RegexOptions.CultureInvariant))return false;
                        break;
                    case "game":
                        if(val.ValueKind!=JsonValueKind.String)return false;gameName=val.GetString();
                        if(gameName is not {Length:>0 and <=96}||gameName.Any(char.IsControl)||string.IsNullOrWhiteSpace(gameName))return false;
                        break;
                    default:return false;
                }
            }
            int op=Array.IndexOf(Names,operation);
            if(!version||!ValidId(id)||op<0||((hint is not null||milestone is not null||reuseFrame)&&(Operation)op!=Operation.AppSessionVerify)||(intent is not null&&(Operation)op!=Operation.AppSessionOpen))return false;
            if((Operation)op==Operation.VisualCalculatorClick)
            {
                if(seen.Count!=7||!ValidId(frameId)||x is null||y is null)return false;
            }
            else if((Operation)op==Operation.VisualGestureProposal){if(seen.Count!=(sessionId is null?5:6)||gesture is null)return false;}
            else if((Operation)op is Operation.ScreenPrimary or Operation.ScreenSecondary){if(seen.Count!=(sessionId is null?4:5))return false;}
            else if((Operation)op==Operation.VisualLayoutProposal){if(seen.Count!=(sessionId is null?5:6)||layout is null)return false;}
            else if((Operation)op==Operation.AudioSet){if(seen.Count!=5||volume is null)return false;}
            else if((Operation)op==Operation.AppSessionOpen){if(seen.Count!=(intent is null?6:7)||app is null||monitor is null)return false;}
            else if((Operation)op is Operation.AppSessionFrame or Operation.AppSessionClose){if(seen.Count!=5||sessionId is null)return false;}
            else if((Operation)op==Operation.AppSessionVerify){if(seen.Count!=7+(hint is null?0:1)+(milestone is null?0:1)+(reuseFrame?1:0)||sessionId is null||!ValidId(frameId)||verification is null)return false;}
            else if((Operation)op is Operation.MediaStatus or Operation.MediaPlay or Operation.MediaPause or Operation.MediaSeek)
            {
                bool relative=(Operation)op==Operation.MediaSeek;
                if(app is not ("thorium" or "yandex-music")||seen.Count!=(relative?6:5)||
                    relative!=(offsetSeconds is not null))return false;
            }
            else if((Operation)op==Operation.WallpaperSet){if(seen.Count!=5||imagePath is null)return false;}
            else if((Operation)op is Operation.SteamGameStatus or Operation.SteamGameOpen){if(seen.Count!=5||gameName is null)return false;}
            else if(seen.Count!=4)return false;
            request=new(id!,(Operation)op,expiry,frameId,x,y,gesture,layout,volume,sessionId,app,monitor,verification,imagePath,gameName,hint,intent,milestone,reuseFrame,offsetSeconds);return true;
        }
        catch(JsonException){return false;}
    }
}

public readonly record struct Region(int Left,int Top,int Right,int Bottom)
{
    public long Width=>(long)Right-Left;public long Height=>(long)Bottom-Top;
    public bool Covers(Region o)=>Width>0&&Height>0&&o.Width>0&&o.Height>0&&o.Left>=Left&&o.Top>=Top&&o.Right<=Right&&o.Bottom<=Bottom;
}
public readonly record struct CalcId(nint Frame,uint FramePid,long FrameBorn,nint AppWindow,uint AppPid,long AppBorn);
public readonly record struct KeyState(CalcId App,nint Monitor,uint Dpi,Region MonitorArea,Region Client,Region Key,
    string RuntimeId,bool Foreground,bool Pristine,bool Enabled,bool DirectInvoke);
public sealed class DigitLease(TimeProvider time)
{
    private (KeyState State,long When)? pending;
    public static bool Safe(KeyState s)=>s.App.Frame!=0&&s.App.AppWindow!=0&&s.App.AppPid>0&&s.App.FramePid>0&&s.App.AppBorn>0&&s.App.FrameBorn>0&&s.Monitor!=0&&s.Dpi>=96&&
        s.MonitorArea.Covers(s.Client)&&s.Client.Covers(s.Key)&&s.Key.Width is >=14 and <=350&&s.Key.Height is >=14 and <=350&&
        !string.IsNullOrEmpty(s.RuntimeId)&&s.Foreground&&s.Pristine&&s.Enabled&&s.DirectInvoke;
    public bool Arm(KeyState s,bool localConfirmed){pending=null;if(!localConfirmed||!Safe(s))return false;pending=(s,time.GetTimestamp());return true;}
    public bool Consume(KeyState s)
    {
        var old=pending;pending=null;
        return old is {} p&&time.GetElapsedTime(p.When)<TimeSpan.FromSeconds(4)&&Safe(s)&&s==p.State;
    }
    public void Cancel()=>pending=null;
}
