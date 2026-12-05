using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpsDock.VoiceActions;
using OpsDock.VoiceActions.Windows;

if(args is ["--stream-frame", var streamId])
{
    if(!Router.ValidId(streamId) || FileHandoff.Create().Read(streamId) is not
        {Status:"confirmed", Operation:Operation.ScreenPrimary or Operation.ScreenSecondary or Operation.AppSessionFrame})
    { Environment.ExitCode=2; return; }
    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
    using var output=Console.OpenStandardOutput();
    int streamOffset=0, total=0;
    try
    {
        do
        {
            var next=await FrameBuffer.Read(streamId,streamOffset,FrameBuffer.MaxChunk,deadline.Token);
            if(next is not {} block){Environment.ExitCode=3;return;}
            try
            {
                if(block.Offset!=streamOffset || (streamOffset!=0 && block.Total!=total))
                {Environment.ExitCode=3;return;}
                total=block.Total;
                await output.WriteAsync(block.Data,deadline.Token);
                streamOffset+=block.Data.Length;
            }
            finally{CryptographicOperations.ZeroMemory(block.Data);}
        }while(streamOffset<total);
        await output.FlushAsync(deadline.Token);
    }
    catch(Exception e) when (e is IOException or OperationCanceledException){Environment.ExitCode=3;}
    return;
}

if(args is ["--read-frame",var frameId,var at,var sizeText]&&Router.ValidId(frameId)&&
   int.TryParse(at,NumberStyles.None,CultureInfo.InvariantCulture,out int offset)&&
   int.TryParse(sizeText,NumberStyles.None,CultureInfo.InvariantCulture,out int size))
{
    var consent=FileHandoff.Create().Read(frameId);
    if(consent is {Status:"confirmed",Operation:Operation.ScreenPrimary or Operation.ScreenSecondary or Operation.AppSessionFrame} &&
       await FrameBuffer.Read(frameId,offset,size) is {} block)
    {
        Console.WriteLine(JsonSerializer.Serialize(new{status="ok",mime="image/jpeg",block.Offset,block.Total,base64=Convert.ToBase64String(block.Data)}));
        CryptographicOperations.ZeroMemory(block.Data);
    }
    else Console.WriteLine(JsonSerializer.Serialize(new{status="frame_unavailable"}));
    return;
}

bool waitForReceipt=args is ["--submit-and-wait"];
Reply reply;
if((args.Length!=0&&!waitForReceipt)||!Console.IsInputRedirected)
    reply=Router.Error("stdin_json_required");
else
{
    var input=new char[513];int count=0;
    while(count<input.Length)
    {
        int n=Console.In.Read(input,count,input.Length-count);
        if(n==0)break;
        count+=n;
    }
    var handoff=FileHandoff.Create();
    string json=new(input,0,count);
    reply=count>512?Router.Error("bad_request"):new Router(new Calculator(),new ReplayFile(),TimeProvider.System,new WindowsBridge(),handoff,()=>OpsDock.WindowsShell.Desktop.SystemVolume.Read()?.Percent,AdjustSystemAudio,()=>OpsDock.WindowsShell.Desktop.SystemWallpaper.IsConfigured(),SetWallpaper,OpsDock.WindowsShell.Desktop.SteamLaunch.CountInstalled,ReadSteam,StartSteam,MediaDirect.Run).Run(json);
    if(reply.result is {} data&&Router.TryParse(json,out var action)&&action.Operation is (Operation.MediaPlay or Operation.MediaPause or Operation.MediaSeek or Operation.AudioSet or Operation.WallpaperSet or Operation.SteamGameOpen))
        new PultActionSummaryStore(BridgeHome.Root).Observe(action.Operation,reply.status,data);
    if(waitForReceipt&&reply.status=="queued_for_pult"&&reply.request_id is {} pending&&Router.TryParse(json,out var spec))
    {
        long left=spec.ExpiryMs-DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var terminal=await handoff.ReadUntilAsync(pending,TimeSpan.FromMilliseconds(Math.Clamp(left,0,8000)));
        reply=terminal is {} confirmed?reply with{status=confirmed.Status,result=confirmed.Data}:
            reply with{status="wait_timeout",result=new("no_confirmed_result_do_not_retry")};
    }
}
Console.WriteLine(JsonSerializer.Serialize(reply));

static (string Status,Result Data) ReadSteam(string game)
{
    string state=OpsDock.WindowsShell.Desktop.SteamLaunch.Status(game);
    return (state=="steam_library_unavailable"||state=="steam_unavailable"?"unavailable":"ok",
        new(state,verified_window:state=="game_window_verified"));
}
static (string Status,Result Data) StartSteam(string game)
{
    var status=OpsDock.WindowsShell.Desktop.SteamLaunch.StartSelected(game,()=>true);
    return status switch
    {
        OpsDock.WindowsShell.Desktop.LayoutResult.Confirmed=>("confirmed",new("game_window_already_verified",verified_window:true)),
        OpsDock.WindowsShell.Desktop.LayoutResult.Rejected=>("rejected",new("no_unique_installed_game")),
        _=>("requested_unverified",new("steam_start_requested_check_window",launched:true))
    };
}

static (string Status,Result Data) SetWallpaper(string selected)
{
    var status=OpsDock.WindowsShell.Desktop.SystemWallpaper.SetSelected(selected,()=>true);
    return status switch
    {
        OpsDock.WindowsShell.Desktop.LayoutResult.Confirmed=>("confirmed",new("selected_wallpaper_confirmed",action_sent:true,display_verified:true)),
        OpsDock.WindowsShell.Desktop.LayoutResult.Rejected=>("rejected",new("selected_wallpaper_not_applied")),
        _=>("requested_unverified",new("selected_wallpaper_unverified_no_repeat",action_sent:true))
    };
}

static (string Status,Result Data) AdjustSystemAudio(VolumeProposal request)
{
    if(OpsDock.WindowsShell.Desktop.SystemVolume.Read() is not {} endpoint)
        return ("unavailable",new("default_audio_endpoint_unavailable"));
    var result=OpsDock.WindowsShell.Desktop.SystemVolume.Change(endpoint.Endpoint,request.Level,request.Delta,()=>true);
    return (result.Status,new(result.After is {} p?$"default_output_volume_{p}":result.Status,
        action_sent:result.Status=="confirmed"&&result.Before!=result.After,display_verified:result.Status=="confirmed"));
}

internal sealed class ReplayFile:IReplay
{
    private static readonly string Root=Path.Combine(BridgeHome.Root,"voice-replay");
    public Claim Reserve(string id,long expiryMs,long nowMs)
    {
        using var mutex=new Mutex(false,@"Local\OpsDock.VoiceActions.Replay");
        bool owned;
        try{owned=mutex.WaitOne(TimeSpan.FromMilliseconds(500));}catch(AbandonedMutexException){owned=true;}
        if(!owned)return Claim.Unavailable;
        try
        {
            var parent=Path.GetDirectoryName(Root)!;
            if(Directory.Exists(parent)&&(File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)return Claim.Unavailable;
            Directory.CreateDirectory(Root);
            if((File.GetAttributes(Root)&FileAttributes.ReparsePoint)!=0)return Claim.Unavailable;
            int remaining=0;
            foreach(string item in Directory.EnumerateFiles(Root,"*.reserve",SearchOption.TopDirectoryOnly).Take(513))
            {
                string name=Path.GetFileNameWithoutExtension(item);
                if(name.Length!=64||!name.All(Uri.IsHexDigit)||(File.GetAttributes(item)&FileAttributes.ReparsePoint)!=0)
                    return Claim.Unavailable;
                var file=new FileInfo(item);
                // Keep consumed request IDs for five minutes after expiry, even if a duplicate changes its deadline.
                if(file.Length==0 && file.LastWriteTimeUtc.AddMinutes(2)<=DateTimeOffset.FromUnixTimeMilliseconds(nowMs).UtcDateTime)
                    File.Delete(item);
                else remaining++;
            }
            if(remaining>=512)return Claim.Unavailable;
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
            string path=Path.Combine(Root,hash+".reserve");
            if(File.Exists(path))return Claim.Duplicate;
            using(File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
            File.SetLastWriteTimeUtc(path,DateTimeOffset.FromUnixTimeMilliseconds(expiryMs).UtcDateTime.AddMinutes(3));
            return Claim.Accepted;
        }
        finally{mutex.ReleaseMutex();}
    }
}