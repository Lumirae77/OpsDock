using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpsDock.App;

// Server contract: device token survives leases. Agent token never persists.
// Caller must use trusted pinned origin + HttpClient with redirects disabled.
internal sealed record PersistentDeviceBinding(Uri Origin,string DeviceId,string DeviceToken,DateTimeOffset Expires)
{
    public override string ToString()=>"OpsDock device binding (redacted)";
}
internal static class PersistentDeviceClient
{
    internal sealed record UserPrompt(Uri VerificationUri,string UserCode,int ExpiresIn);
    internal sealed record Grant(Uri AgentEndpoint,string Lease,string AgentToken)
    {public override string ToString()=>"OpsDock arm grant (redacted)";}
    internal static bool Opaque(string? s)=>s is {Length:64} && s.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9');
    internal static bool TrustedOrigin(Uri u)=>u.IsAbsoluteUri&&u.Scheme=="https"&&u.AbsolutePath=="/"&&u.Query.Length==0&&u.Fragment.Length==0&&u.UserInfo.Length==0;
    internal static bool Valid(PersistentDeviceBinding b,Uri origin)=>TrustedOrigin(origin)&&b.Origin==origin&&Opaque(b.DeviceId)&&Opaque(b.DeviceToken)&&b.DeviceId!=b.DeviceToken&&b.Expires>DateTimeOffset.UtcNow&&b.Expires<=DateTimeOffset.UtcNow.AddDays(31);
    private static bool Current(long epoch,Func<long> current,CancellationToken ct)=>!ct.IsCancellationRequested&&epoch==current();
    private static async Task<JsonDocument> Post(HttpClient client,Uri target,object body,CancellationToken ct,string? bearer=null)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,target);
        if(bearer is not null)request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",bearer);
        request.Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json");
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);wait.CancelAfter(TimeSpan.FromSeconds(6));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,wait.Token).ConfigureAwait(false);
        if(response.RequestMessage?.RequestUri!=target||!response.IsSuccessStatusCode)throw new InvalidOperationException("Connection unavailable.");
        await using var stream=await response.Content.ReadAsStreamAsync(wait.Token).ConfigureAwait(false);
        using var buffer=new MemoryStream();byte[] chunk=new byte[512];int n;
        while((n=await stream.ReadAsync(chunk,wait.Token).ConfigureAwait(false))!=0)
        {if(buffer.Length+n>4096)throw new InvalidDataException("Reply too large.");buffer.Write(chunk,0,n);}
        return JsonDocument.Parse(buffer.ToArray(),new JsonDocumentOptions{MaxDepth=3});
    }
    // Link once. Linking itself does not arm a scope or create an agent lease.
    internal static async Task<PersistentDeviceBinding> LinkAsync(HttpClient client,Uri origin,Func<UserPrompt,CancellationToken,Task> presentCode,CancellationToken stop)
    {
        if(!TrustedOrigin(origin))throw new InvalidOperationException("Invalid trusted relay.");
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop);lifetime.CancelAfter(TimeSpan.FromSeconds(180));
        var ct=lifetime.Token;string? id=null,secret=null;bool issued=false;
        try{
            using(var answer=await Post(client,new Uri(origin,"/device/start"),new{},ct))
            {
                var root=answer.RootElement;id=root.GetProperty("request_id").GetString();secret=root.GetProperty("poll_secret").GetString();
                var code=root.GetProperty("user_code").GetString();var url=root.GetProperty("verification_uri").GetString();
                var expires=root.GetProperty("expires_in").GetInt32();
                if(!Opaque(id)||!Opaque(secret)||id==secret||code is not {Length:11}||code[5]!='-'||
                    code.Where((c,i)=>i!=5).Any(c=>!"23456789ABCDEFGHJKLMNPQRSTUVWXYZ".Contains(c))||
                    !Uri.TryCreate(url,UriKind.Absolute,out var verify)||verify!=new Uri(origin,"/pair")||expires is <1 or >180)
                    throw new InvalidDataException("Invalid device response.");
                await presentCode(new(verify,code,expires),ct);
            }
            while(!ct.IsCancellationRequested)
            {
                using var answer=await Post(client,new Uri(origin,"/device/poll"),new{request_id=id,poll_secret=secret},ct);
                var r=answer.RootElement;string? status=r.GetProperty("status").GetString();
                if(status=="paired")
                {
                    var did=r.GetProperty("device_id").GetString();var token=r.GetProperty("device_token").GetString();
                    int expires=r.GetProperty("expires_in").GetInt32();
                    if(!Opaque(did)||!Opaque(token)||did==token||expires is <1 or >2592000)throw new InvalidDataException("Invalid device credential.");
                    var binding=new PersistentDeviceBinding(origin,did!,token!,DateTimeOffset.UtcNow.AddSeconds(expires));
                    issued=true;
                    if(ct.IsCancellationRequested)
                    {
                        try{await RevokeAsync(client,binding,origin,CancellationToken.None);}catch(Exception){}
                        throw new OperationCanceledException(ct);
                    }
                    return binding;
                }
                if(status is not ("authorization_pending" or "slow_down"))throw new InvalidDataException("Invalid device status.");
                int interval=r.GetProperty("interval").GetInt32();if(interval is <2 or >10)throw new InvalidDataException("Invalid poll interval.");
                await Task.Delay(TimeSpan.FromSeconds(interval),ct);
            }
            throw new OperationCanceledException(ct);
        }finally{
            if(!issued&&Opaque(id)&&Opaque(secret))
                try{using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(2));using var ignored=await Post(client,new Uri(origin,"/device/cancel"),new{request_id=id,poll_secret=secret},cancel.Token);}catch(Exception){}
        }
    }
    // Call only on user's explicit local Arm, no browser auth here.
    internal static async Task<Grant> ArmAsync(HttpClient client,PersistentDeviceBinding binding,Uri pinnedOrigin,long epoch,Func<long> current,CancellationToken localStop)
    {
        if(!Valid(binding,pinnedOrigin)||!Current(epoch,current,localStop))throw new InvalidOperationException("Device link or local arm unavailable.");
        using var answer=await Post(client,new Uri(pinnedOrigin,"/device/arm"),new{device_id=binding.DeviceId,arm_nonce=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))},localStop,binding.DeviceToken);
        var r=answer.RootElement;var lease=r.GetProperty("lease").GetString();var agent=r.GetProperty("agent_token").GetString();int expires=r.GetProperty("expires_in").GetInt32();
        if(!Opaque(lease)||!Opaque(agent)||lease==agent||expires is <1 or >600)throw new InvalidDataException("Invalid arm grant.");
        var endpoint=new Uri(pinnedOrigin,"/agent");
        if(!Current(epoch,current,localStop))
        {
            try{using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));using var ignored=await Post(client,endpoint,new{op="revoke",lease},finish.Token,agent);}catch(Exception){}
            throw new InvalidOperationException("Local arm changed.");
        }
        return new(endpoint,lease!,agent!);
    }
    internal static async Task<Grant> ArmVisualAsync(HttpClient client,PersistentDeviceBinding binding,Uri pinnedOrigin,bool coordinateEnabled,long epoch,Func<long> current,CancellationToken localStop)
    {
        if(!Valid(binding,pinnedOrigin)||!Current(epoch,current,localStop))throw new InvalidOperationException("Device link or local arm unavailable.");
        using var answer=await Post(client,new Uri(pinnedOrigin,"/device/arm-visual"),new{device_id=binding.DeviceId,coordinate_enabled=coordinateEnabled,arm_nonce=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))},localStop,binding.DeviceToken);
        var r=answer.RootElement;var lease=r.GetProperty("lease").GetString();var agent=r.GetProperty("agent_token").GetString();int expires=r.GetProperty("expires_in").GetInt32();
        if(!Opaque(lease)||!Opaque(agent)||lease==agent||expires is <1 or >600)throw new InvalidDataException("Invalid arm grant.");
        var endpoint=new Uri(pinnedOrigin,"/agent");
        if(!Current(epoch,current,localStop))
        {
            try{using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));using var ignored=await Post(client,endpoint,new{op="revoke",lease},finish.Token,agent);}catch(Exception){}
            throw new InvalidOperationException("Local arm changed.");
        }
        return new(endpoint,lease!,agent!);
    }
    internal static async Task<Grant> ArmVisualNumericAsync(HttpClient client,PersistentDeviceBinding binding,Uri pinnedOrigin,bool coordinateEnabled,long epoch,Func<long> current,CancellationToken localStop)
    {
        if(!Valid(binding,pinnedOrigin)||!Current(epoch,current,localStop))throw new InvalidOperationException("Device link or local arm unavailable.");
        using var answer=await Post(client,new Uri(pinnedOrigin,"/device/arm-visual-numeric"),new{device_id=binding.DeviceId,coordinate_enabled=coordinateEnabled,arm_nonce=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))},localStop,binding.DeviceToken);
        var r=answer.RootElement;var lease=r.GetProperty("lease").GetString();var agent=r.GetProperty("agent_token").GetString();int expires=r.GetProperty("expires_in").GetInt32();
        if(!Opaque(lease)||!Opaque(agent)||lease==agent||expires is <1 or >600)throw new InvalidDataException("Invalid arm grant.");
        var endpoint=new Uri(pinnedOrigin,"/agent");
        if(!Current(epoch,current,localStop))
        {
            try{using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));using var ignored=await Post(client,endpoint,new{op="revoke",lease},finish.Token,agent);}catch(Exception){}
            throw new InvalidOperationException("Local arm changed.");
        }
        return new(endpoint,lease!,agent!);
    }
    internal static async Task<Grant> ArmLaunchAsync(HttpClient client,PersistentDeviceBinding binding,Uri pinnedOrigin,string url,long epoch,Func<long> current,CancellationToken localStop)
    {
        if(!OpsDock.LaunchOnly.LaunchContract.TryUri(url,out _)||!Valid(binding,pinnedOrigin)||!Current(epoch,current,localStop))throw new InvalidOperationException("Device link or local arm unavailable.");
        using var answer=await Post(client,new Uri(pinnedOrigin,"/device/arm-launch"),new{device_id=binding.DeviceId,url,arm_nonce=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))},localStop,binding.DeviceToken);
        var r=answer.RootElement;var lease=r.GetProperty("lease").GetString();var agent=r.GetProperty("agent_token").GetString();int expires=r.GetProperty("expires_in").GetInt32();
        if(!Opaque(lease)||!Opaque(agent)||lease==agent||expires is <1 or >120)throw new InvalidDataException("Invalid arm grant.");
        var endpoint=new Uri(pinnedOrigin,"/agent");
        if(!Current(epoch,current,localStop))
        {
            try{using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));using var ignored=await Post(client,endpoint,new{op="revoke",lease},finish.Token,agent);}catch(Exception){}
            throw new InvalidOperationException("Local arm changed.");
        }
        return new(endpoint,lease!,agent!);
    }
    internal static async Task<Grant> ArmAppAsync(HttpClient client,PersistentDeviceBinding binding,Uri pinnedOrigin,string appId,long epoch,Func<long> current,CancellationToken localStop)
    {
        if(!Opaque(appId)||!Valid(binding,pinnedOrigin)||!Current(epoch,current,localStop))throw new InvalidOperationException("Device link or local arm unavailable.");
        using var answer=await Post(client,new Uri(pinnedOrigin,"/device/arm-app"),new{device_id=binding.DeviceId,app_id=appId,arm_nonce=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))},localStop,binding.DeviceToken);
        var r=answer.RootElement;var lease=r.GetProperty("lease").GetString();var agent=r.GetProperty("agent_token").GetString();int expires=r.GetProperty("expires_in").GetInt32();
        if(!Opaque(lease)||!Opaque(agent)||lease==agent||expires is <1 or >120)throw new InvalidDataException("Invalid arm grant.");
        var endpoint=new Uri(pinnedOrigin,"/agent");
        if(!Current(epoch,current,localStop))
        {
            try{using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));using var ignored=await Post(client,endpoint,new{op="revoke",lease},finish.Token,agent);}catch(Exception){}
            throw new InvalidOperationException("Local arm changed.");
        }
        return new(endpoint,lease!,agent!);
    }
    // Returns only after server confirms revocation. Do not silently remove
    // stored credential on transient failure; offer "forget locally" separately.
    internal static async Task RevokeAsync(HttpClient client,PersistentDeviceBinding binding,Uri origin,CancellationToken ct)
    {
        if(!TrustedOrigin(origin)||binding.Origin!=origin||!Opaque(binding.DeviceId)||!Opaque(binding.DeviceToken))throw new InvalidOperationException("Invalid device link.");
        using var answer=await Post(client,new Uri(origin,"/device/revoke"),new{device_id=binding.DeviceId},ct,binding.DeviceToken);
        if(answer.RootElement.GetProperty("ok").ValueKind!=JsonValueKind.True)throw new InvalidOperationException("Device revocation not confirmed.");
    }
}

