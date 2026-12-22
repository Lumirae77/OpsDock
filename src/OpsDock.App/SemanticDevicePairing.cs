using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpsDock.App;

// One-click local pairing: explicit armed scope is required by caller.
// Device code is an app pairing protocol, not a provider-issued OAuth grant.
internal static class SemanticDevicePairing
{
    internal sealed record UserPrompt(Uri VerificationUri,string UserCode,int ExpiresIn);
    internal sealed record Grant(Uri AgentEndpoint,string Lease,string AgentToken)
    { public override string ToString()=>"Device pairing (redacted)"; }
    private static bool Opaque(string? s)=>s is {Length:64} && s.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9');
    private static bool Current(long epoch,Func<long> current,CancellationToken ct)=>!ct.IsCancellationRequested&&epoch==current();
    private static async Task<JsonDocument> Post(HttpClient client,Uri target,object body,CancellationToken ct,string? agent=null)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,target);
        if(agent is not null)request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",agent);
        request.Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json");
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);wait.CancelAfter(TimeSpan.FromSeconds(5));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,wait.Token).ConfigureAwait(false);
        if(response.RequestMessage?.RequestUri!=target||!response.IsSuccessStatusCode)throw new InvalidOperationException("Pairing denied.");
        await using var stream=await response.Content.ReadAsStreamAsync(wait.Token).ConfigureAwait(false);
        using var buffer=new MemoryStream();byte[] chunk=new byte[512];int n;
        while((n=await stream.ReadAsync(chunk,wait.Token).ConfigureAwait(false))!=0)
        {if(buffer.Length+n>4096)throw new InvalidDataException("Pairing response too large.");buffer.Write(chunk,0,n);}
        return JsonDocument.Parse(buffer.ToArray(),new JsonDocumentOptions{MaxDepth=3});
    }
    internal static async Task<Grant> RunAsync(HttpClient client,Uri relayOrigin,long boundEpoch,Func<long> currentEpoch,
        Func<UserPrompt,CancellationToken,Task> presentCode,CancellationToken localStop)
    {
        if(!relayOrigin.IsAbsoluteUri||relayOrigin.Scheme!="https"||relayOrigin.AbsolutePath!="/"||
            relayOrigin.Query.Length!=0||relayOrigin.Fragment.Length!=0||relayOrigin.UserInfo.Length!=0||!Current(boundEpoch,currentEpoch,localStop))
            throw new InvalidOperationException("Arm a local scope first.");
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(localStop);lifetime.CancelAfter(TimeSpan.FromSeconds(180));
        var ct=lifetime.Token;string? id=null,secret=null;bool issued=false;
        try{
            using(var answer=await Post(client,new Uri(relayOrigin,"/device/start"),new{arm_nonce=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))},ct))
            {
                var root=answer.RootElement;
                id=root.GetProperty("request_id").GetString();secret=root.GetProperty("poll_secret").GetString();
                var code=root.GetProperty("user_code").GetString();var url=root.GetProperty("verification_uri").GetString();
                var expires=root.GetProperty("expires_in").GetInt32();
                if(!Opaque(id)||!Opaque(secret)||id==secret||code is not {Length:11}||code[5]!='-'||
                    code.Where((c,i)=>i!=5).Any(c=>!"23456789ABCDEFGHJKLMNPQRSTUVWXYZ".Contains(c))||
                    !Uri.TryCreate(url,UriKind.Absolute,out var verify)||verify!=new Uri(relayOrigin,"/pair")||expires is <1 or >180)
                    throw new InvalidDataException("Invalid device response.");
                if(!Current(boundEpoch,currentEpoch,ct))throw new InvalidOperationException("Arm changed.");
                await presentCode(new(verify,code,expires),ct);
            }
            while(Current(boundEpoch,currentEpoch,ct))
            {
                using var answer=await Post(client,new Uri(relayOrigin,"/device/poll"),new{request_id=id,poll_secret=secret},ct);
                string? status=answer.RootElement.GetProperty("status").GetString();
                if(status=="paired")
                {
                    var lease=answer.RootElement.GetProperty("lease").GetString();var agent=answer.RootElement.GetProperty("agent_token").GetString();
                    int expires=answer.RootElement.GetProperty("expires_in").GetInt32();
                    if(!Opaque(lease)||!Opaque(agent)||lease==agent||expires is <1 or >600)throw new InvalidDataException("Invalid lease.");
                    issued=true;
                    var endpoint=new Uri(relayOrigin,"/agent");
                    if(!Current(boundEpoch,currentEpoch,ct))
                    {
                        try{using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));using var ignored=await Post(client,endpoint,new{op="revoke",lease},finish.Token,agent);}catch(Exception){}
                        throw new InvalidOperationException("Arm changed.");
                    }
                    return new(endpoint,lease!,agent!);
                }
                if(status is not ("authorization_pending" or "slow_down"))throw new InvalidDataException("Invalid pairing status.");
                int interval=answer.RootElement.GetProperty("interval").GetInt32();
                if(interval is <2 or >10)throw new InvalidDataException("Invalid poll interval.");
                await Task.Delay(TimeSpan.FromSeconds(interval),ct);
            }
            throw new InvalidOperationException("Arm changed.");
        }finally{
            if(!issued&&Opaque(id)&&Opaque(secret))
            {
                try{using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));using var ignored=await Post(client,new Uri(relayOrigin,"/device/cancel"),new{request_id=id,poll_secret=secret},finish.Token);}catch(Exception){}
            }
        }
    }
}
