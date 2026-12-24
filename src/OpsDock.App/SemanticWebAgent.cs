using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace OpsDock.App;

// Not enabled automatically. A UI-approved pairing supplies the lease, role
// token and a captured host epoch; local scope remains the authority.
internal sealed class SemanticWebAgent
{
    private readonly HttpClient http;
    private readonly Uri endpoint;
    private readonly string agent, lease;
    private readonly long epoch;
    private readonly Func<long> currentEpoch;
    private readonly Func<SemanticRequest,CancellationToken,Task<object>> dispatch;
    private readonly Func<long,Task<bool>> revokeLocal;
    private readonly HashSet<string> consumed=new(StringComparer.Ordinal);

    internal SemanticWebAgent(HttpClient http, Uri endpoint, string agent, string lease, long epoch,
        Func<long> currentEpoch, Func<SemanticRequest,CancellationToken,Task<object>> dispatch, Func<long,Task<bool>> revokeLocal)
    {
        if(endpoint.Scheme!="https" || !endpoint.IsAbsoluteUri || endpoint.UserInfo.Length!=0 ||
            endpoint.Query.Length!=0 || endpoint.Fragment.Length!=0 || endpoint.AbsolutePath!="/agent" ||
            !Token(agent)||!Token(lease)||agent==lease) throw new ArgumentException("Invalid web pairing.");
        this.http=http;this.endpoint=endpoint;this.agent=agent;this.lease=lease;this.epoch=epoch;
        this.currentEpoch=currentEpoch;this.dispatch=dispatch;this.revokeLocal=revokeLocal;
    }
    private static bool Token(string? s)=>s is {Length:64} && s.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9');
    private bool Current(CancellationToken ct)=>!ct.IsCancellationRequested&&epoch==currentEpoch();
    private async Task<JsonDocument> PostAsync(object body,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,endpoint);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",agent);
        request.Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        if(response.RequestMessage?.RequestUri!=endpoint||!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Web pairing unavailable.");
        await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var output=new MemoryStream();
        byte[] chunk=new byte[4096];int read;
        while((read=await stream.ReadAsync(chunk,timeout.Token).ConfigureAwait(false))!=0)
        {
            if(output.Length+read>262144)throw new InvalidDataException("Web response oversized.");
            output.Write(chunk,0,read);
        }
        return JsonDocument.Parse(output.ToArray(),new JsonDocumentOptions{MaxDepth=20});
    }
    private async Task<(string Id,SemanticRequest Request)?> Poll(CancellationToken ct)
    {
        using var response=await PostAsync(new{op="poll",lease},ct).ConfigureAwait(false);
        if(!response.RootElement.TryGetProperty("job",out var job))throw new InvalidDataException("Missing job.");
        if(job.ValueKind==JsonValueKind.Null)return null;
        var id=job.GetProperty("id").GetString();
        if(!Token(id)||job.GetProperty("lease").GetString()!=lease||job.GetProperty("state").GetString()!="taken"||
            consumed.Count>=1024||!consumed.Add(id!))throw new InvalidDataException("Invalid or repeated job.");
        var payload=job.GetProperty("request").GetRawText();
        if(Encoding.UTF8.GetByteCount(payload)>MultilineTextPolicy.MaxWire)throw new InvalidDataException("Request oversized.");
        var request=SemanticRequest.ParseWeb(payload,lease,id!);
        if(request is null)throw new InvalidDataException("Invalid or disabled request.");
        return (id!,request with {SessionEpoch=epoch});
    }
    private async Task Complete(string id,object result,CancellationToken ct,bool expectedNumeric=false)
    {
        var encoded=JsonSerializer.SerializeToElement(result);
        // Defense in depth: no legacy/local plaintext or plural frames leave the machine.
        if(encoded.TryGetProperty("frames",out _)||
            (encoded.TryGetProperty("frame",out _)&&result is not FrameEnvelope.Reply and not FrameEnvelope.NumericReply)||
            (encoded.TryGetProperty("numericReadback",out _)&&(!expectedNumeric||result is not FrameEnvelope.NumericReply))||
            (expectedNumeric&&result is FrameEnvelope.Reply))
            throw new InvalidDataException("Web frame was not sealed.");
        if(JsonSerializer.SerializeToUtf8Bytes(result).Length>262144)throw new InvalidDataException("Result oversized.");
        if(expectedNumeric)SemanticActionQaTrace.Numeric(result is FrameEnvelope.NumericReply?"transport_sealed_reply":"transport_error_reply");
        using var response=await PostAsync(new{op="complete",lease,id,response=result},ct).ConfigureAwait(false);
        if(!response.RootElement.TryGetProperty("ok",out var ok)||ok.ValueKind!=JsonValueKind.True)
            throw new InvalidDataException("Completion rejected.");
        if(expectedNumeric)SemanticActionQaTrace.Numeric("transport_accepted");
    }
    internal async Task RunAsync(CancellationToken localStop)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(localStop);
        lifetime.CancelAfter(TimeSpan.FromMinutes(10));
        var ct=lifetime.Token;
        CancellationTokenSource? work=null;Task<object>? running=null;string? runningId=null;
        bool runningNumeric=false;
#if OPSDOCK_CONSUMER_VALIDATION
        bool coordinateRunning=false;
        bool semanticRunning=false;
#endif
        try
        {
            while(Current(ct))
            {
                if(running is {IsCompleted:true})
                {
                    var value=await running.ConfigureAwait(false);
                    if(!Current(ct))break;
#if OPSDOCK_CONSUMER_VALIDATION
                    if(coordinateRunning)CoordinateQaTrace.Record("agent_coordinate_complete_begin");
                    if(semanticRunning)SemanticActionQaTrace.Record("agent_action_complete_begin");
#endif
                    await Complete(runningId!,value,ct,runningNumeric).ConfigureAwait(false);
#if OPSDOCK_CONSUMER_VALIDATION
                    if(coordinateRunning)CoordinateQaTrace.Record("agent_coordinate_complete_sent");
                    if(semanticRunning)SemanticActionQaTrace.Record("agent_action_complete_sent");
                    coordinateRunning=false;semanticRunning=false;
#endif
                    work!.Dispose();work=null;running=null;runningId=null;runningNumeric=false;
                }
                var polled=await Poll(ct).ConfigureAwait(false);
                if(!Current(ct))break;
                if(polled is { } job)
                {
                    if(job.Request.Op=="stop")
                    {
                        work?.Cancel();
                        bool revoked=await revokeLocal(epoch).ConfigureAwait(false);
                        // Safe output only; normal data never follows epoch change.
                        using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                        await Complete(job.Id,new{ok=revoked,status=revoked?"stopped":"stop_not_confirmed"},finish.Token).ConfigureAwait(false);
                        return;
                    }
                    if(running is not null)throw new InvalidDataException("Concurrent normal job.");
                    work=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    work.CancelAfter(TimeSpan.FromSeconds(27));runningId=job.Id;runningNumeric=job.Request.WebNumericReadback;
#if OPSDOCK_CONSUMER_VALIDATION
                    coordinateRunning=job.Request.Op=="coordinate";
                    semanticRunning=job.Request.Op is "action" or "invoke_sequence";
                    if(coordinateRunning)CoordinateQaTrace.Record("agent_coordinate_taken");
                    if(semanticRunning)SemanticActionQaTrace.Record("agent_action_taken");
#endif
                    running=dispatch(job.Request,work.Token).WaitAsync(work.Token);
                }
                // Keep polling while a native job is running so Stop can cancel it.
                // If the job finishes first, deliver its receipt immediately instead
                // of waiting for the remainder of the idle polling interval.
                var pause=Task.Delay(polled is null?1000:100,ct);
                if(running is null) await pause.ConfigureAwait(false);
                else await Task.WhenAny(running,pause).ConfigureAwait(false);
            }
        }
        finally
        {
#if OPSDOCK_CONSUMER_VALIDATION
            if(coordinateRunning)CoordinateQaTrace.Record("agent_coordinate_loop_ended");
            if(semanticRunning)SemanticActionQaTrace.Record("agent_action_loop_ended");
#endif
            work?.Cancel();
            if(running is not null) _=running.ContinueWith(t=>{_ = t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
            work?.Dispose();
            // The host checks captured epoch before revoking; never revoke newer scope.
            await revokeLocal(epoch).ConfigureAwait(false);
            try
            {
                using var finish=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                using var ignored=await PostAsync(new{op="revoke",lease},finish.Token).ConfigureAwait(false);
            }catch(Exception){}
        }
    }
    internal static HttpClient NewClient()=>new(new HttpClientHandler
    {
        AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false
    }){Timeout=Timeout.InfiniteTimeSpan};
}

