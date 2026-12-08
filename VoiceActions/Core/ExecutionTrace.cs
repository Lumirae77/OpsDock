using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace OpsDock.VoiceActions;

public enum TracePhase { Accepted, Focus, Capture, FrameReady, Transfer, Input, Verification, Complete }
public enum TraceResult { Started, Ok, Refused, Unverified, Cancelled, Error }
public enum TraceCause { None, FocusDenied, TargetChanged, InvalidFrame, Expired, Transport, Rejected, Unknown }
public sealed class ExecutionTrace(string profile)
{
    private readonly string root=Path.Combine(Path.GetFullPath(profile),"logs");
    private readonly Channel<string> queue=Channel.CreateBounded<string>(new BoundedChannelOptions(256)
        {SingleReader=true,FullMode=BoundedChannelFullMode.DropOldest});
    private int started;
    private const int MaxBytes=512*1024;
    private const string Name="pult-execution.jsonl";

    public static string Render(string requestId,Operation operation,TracePhase phase,TraceResult result,TraceCause cause,long elapsedMs)
    {
        if(!Router.ValidId(requestId))throw new ArgumentException("Invalid correlation id",nameof(requestId));
        string correlation=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(requestId)))[..12];
        return JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,correlation,operation=operation.ToString(),
            stage=phase.ToString(),outcome=result.ToString(),cause=cause.ToString(),ms=Math.Clamp(elapsedMs,0,180_000)});
    }

    public void Add(Request request,TracePhase phase,TraceResult state,long since,TraceCause cause=TraceCause.None)
    {
        if(!Router.ValidId(request.Id))return;
        if(Interlocked.Exchange(ref started,1)==0)_=Task.Run(Consume);
        queue.Writer.TryWrite(Render(request.Id,request.Operation,phase,state,cause,(long)Stopwatch.GetElapsedTime(since).TotalMilliseconds));
    }

    private static bool Safe(string p)=>!Directory.Exists(p)&&!File.Exists(p)||(File.GetAttributes(p)&FileAttributes.ReparsePoint)==0;
    private async Task Consume()
    {
        await foreach(string line in queue.Reader.ReadAllAsync())
        {
            try
            {
                string? parent=Path.GetDirectoryName(root);
                if(parent is null||!Safe(parent)||!Safe(root))continue;
                Directory.CreateDirectory(root);
                if(!Safe(root))continue;
                var file=Path.Combine(root,Name);var a=file+".1";var b=file+".2";
                if(!Safe(file)||!Safe(a)||!Safe(b))continue;
                if(File.Exists(file)&&new FileInfo(file).Length>=MaxBytes)
                {
                    if(File.Exists(a))File.Move(a,b,true);
                    File.Move(file,a,true);
                }
                await File.AppendAllTextAsync(file,line+Environment.NewLine,new UTF8Encoding(false));
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
    }

    public static TraceCause Classify(string reason)=>reason switch
    {
        "windows_did_not_focus_calculator_no_input" or "windows_did_not_focus_calculator_no_capture" or
        "no_exact_gesture_lease_or_focus" or "editor_scope_or_focus"=>TraceCause.FocusDenied,
        "visual_frame_missing_or_stale" or "visual_frame_id_changed" or "editor_frame_missing_or_stale" or
        "frame_had_no_verified_calculator"=>TraceCause.InvalidFrame,
        "visual_frame_expired" or "consent_expired_no_retry" or "expired_before_consent"=>TraceCause.Expired,
        "editor_changed_during_capture" or "monitor_changed_no_image_exported" or "visual_target_changed"=>TraceCause.TargetChanged,
        "could_not_store_authorized_frame"=>TraceCause.Transport,
        _=>TraceCause.Unknown
    };
}