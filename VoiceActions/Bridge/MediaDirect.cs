using System.Diagnostics;
using System.Globalization;
using System.Text;
using OpsDock.VoiceActions;

internal static class MediaDirect
{
    internal static (string Status,Result Data) Run(Request r)
    {
        if(r.App is not ("thorium" or "yandex-music"))return ("rejected",new("media_unsupported_app"));
        var op=r.Operation switch{Operation.MediaStatus=>"status",Operation.MediaPlay=>"play",
            Operation.MediaPause=>"pause",Operation.MediaSeek=>"seek",_=>null};
        if(op is null)return ("rejected",new("media_unsupported_command"));
        int offset=r.OffsetSeconds??0;
        if(op=="seek"&&offset is < -1800 or > 1800 or 0)return ("rejected",new("media_seek_out_of_range"));
        // Script is built in; only the checked app, checked verb, and an invariant integer enter it.
        string prefix="$app='"+r.App+"';$op='"+op+"';$offset="+offset.ToString(CultureInfo.InvariantCulture)+"\n";
        string full=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        var p=new ProcessStartInfo(full){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(prefix+Body))})
            p.ArgumentList.Add(arg);
        try
        {
            using var proc=Process.Start(p);
            if(proc is null)return ("unavailable",new("media_transport_unavailable"));
            var output=proc.StandardOutput.ReadToEndAsync();var errors=proc.StandardError.ReadToEndAsync();
            if(!proc.WaitForExit(6500))
            {
                try{proc.Kill(true);}catch(InvalidOperationException){}
                return ("requested_unverified",new("media_timeout_no_retry"));
            }
            string state=output.GetAwaiter().GetResult().Trim();_=errors.GetAwaiter().GetResult();
            if(state is "media_playing" or "media_paused" or "media_stopped")
                return (op=="status"?"ok":"confirmed",new(state,verified_window:true,action_sent:op!="status",display_verified:op!="status"));
            if(state.StartsWith("media_seek_verified_",StringComparison.Ordinal)&&int.TryParse(state["media_seek_verified_".Length..],out int time)&&time>=0)
                return ("confirmed",new(state,verified_window:true,action_sent:true,display_verified:true));
            return state switch
            {
                "media_not_unique" or "youtube_not_verified" or "media_seek_unavailable"=>("rejected",new(state)),
                "media_command_not_confirmed"=>("requested_unverified",new(state)),
                _=>("unavailable",new("media_transport_unavailable"))
            };
        }
        catch(Exception e) when(e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {return ("unavailable",new("media_transport_unavailable"));}
    }

    private const string Body="""
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$t=[Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager,Windows.Media.Control,ContentType=WindowsRuntime]
$async=([System.WindowsRuntimeSystemExtensions].GetMethods()|Where-Object {$_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation'+[char]96+'1'}|Select-Object -First 1)
$m=$async.MakeGenericMethod($t).Invoke($null,@($t::RequestAsync()))
if(-not $m.Wait(1600)){return}
$all=@($m.Result.GetSessions())
if($app -eq 'yandex-music'){
 $b=@($all|Where-Object SourceAppUserModelId -eq 'ru.yandex.desktop.music')
}else{
 $b=@($all|Where-Object {$_.SourceAppUserModelId -like 'Thorium.*'})
}
if($b.Count -ne 1){'media_not_unique';return}
$one=$b[0]
if($app -eq 'thorium'){
 $w=@(Get-Process thorium -ErrorAction SilentlyContinue|Where-Object {
  $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle -match 'YouTube' -and $_.Path -eq (Join-Path $env:LOCALAPPDATA 'Thorium\Application\thorium.exe')
 })
 if($w.Count -ne 1){'youtube_not_verified';return}
 $pt=[Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties,Windows.Media.Control,ContentType=WindowsRuntime]
 $meta=$async.MakeGenericMethod($pt).Invoke($null,@($one.TryGetMediaPropertiesAsync()))
 if(-not $meta.Wait(1300) -or [string]::IsNullOrWhiteSpace($meta.Result.Title) -or
    -not $w[0].MainWindowTitle.StartsWith($meta.Result.Title,[StringComparison]::OrdinalIgnoreCase)){'youtube_not_verified';return}
}
if($op -eq 'status'){
 switch($one.GetPlaybackInfo().PlaybackStatus.ToString()){
  'Playing'{'media_playing'} 'Paused'{'media_paused'} 'Stopped'{'media_stopped'}
 }
 return
}
if($op -in 'play','pause'){
 $want=if($op -eq 'play'){'Playing'}else{'Paused'}
 if($one.GetPlaybackInfo().PlaybackStatus.ToString() -ne $want){
  $raw=if($op -eq 'play'){$one.TryPlayAsync()}else{$one.TryPauseAsync()}
  $call=$async.MakeGenericMethod([bool]).Invoke($null,@($raw))
  if(-not $call.Wait(1800) -or -not $call.Result){'media_command_not_confirmed';return}
 }
 for($i=0;$i -lt 7;$i++){if($one.GetPlaybackInfo().PlaybackStatus.ToString() -eq $want){break};Start-Sleep -Milliseconds 100}
 if($one.GetPlaybackInfo().PlaybackStatus.ToString() -ne $want){'media_command_not_confirmed';return}
 if($op -eq 'play'){'media_playing'}else{'media_paused'}
 return
}
$l=$one.GetTimelineProperties();$info=$one.GetPlaybackInfo()
if($l.EndTime.TotalSeconds -le 0 -or -not $info.Controls.IsPlaybackPositionEnabled){'media_seek_unavailable';return}
$position=$l.Position.TotalSeconds
if($info.PlaybackStatus.ToString() -eq 'Playing'){
 $elapsed=([DateTimeOffset]::UtcNow-$l.LastUpdatedTime).TotalSeconds
 if($elapsed -ge 0 -and $elapsed -lt 600){
  $rate=1.0;if($null -ne $info.PlaybackRate -and $info.PlaybackRate -gt 0){$rate=[double]$info.PlaybackRate}
  $position=[Math]::Min($l.EndTime.TotalSeconds,$position+$elapsed*$rate)
 }
}
$target=[Math]::Max($l.MinSeekTime.TotalSeconds,[Math]::Min($l.EndTime.TotalSeconds,$position+$offset))
$call=$async.MakeGenericMethod([bool]).Invoke($null,@($one.TryChangePlaybackPositionAsync([TimeSpan]::FromSeconds($target).Ticks)))
if(-not $call.Wait(1800) -or -not $call.Result){'media_command_not_confirmed';return}
for($i=0;$i -lt 9;$i++){
 Start-Sleep -Milliseconds 125
 if([Math]::Abs($one.GetTimelineProperties().Position.TotalSeconds-$target) -le 2){
  'media_seek_verified_'+([int][Math]::Round($target));return
 }
}
'media_command_not_confirmed'
""";
}