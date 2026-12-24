using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpsDock.App;

// A narrow local protocol. The pipe conveys requests, never grants permission.
internal sealed record SemanticRequest(string Op, string? Ref = null, string? Kind = null, string? Text = null, string? Url = null, string? AppId = null)
{
    // Server-side stamp only; never accepted from JSON.
    internal long SessionEpoch { get; init; }
    internal BackgroundCoordinateRequest? Coordinate {get;init;}
    internal IReadOnlyList<string>? SequenceRefs {get;init;}
    internal const int MaximumSequenceSteps = 12;
    // Trusted context stamped by SemanticWebAgent only, never from a pipe or MCP caller.
    internal string? WebLease {get;init;}
    internal string? WebJob {get;init;}
    internal string? WebFrameKey {get;init;}
    internal bool WebNumericReadback {get;init;}
    internal static SemanticRequest? ParseWeb(string json,string lease,string job)
    {
        static bool Opaque(string x)=>x is {Length:64}&&x.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9');
        if(!Opaque(lease)||!Opaque(job))return null;
        try
        {
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=4});
            var e=doc.RootElement;
            if(e.ValueKind!=JsonValueKind.Object)return null;
            if(e.TryGetProperty("op",out var op)&&op.ValueKind==JsonValueKind.String&&op.GetString()=="frame")
            {
                bool numeric=e.TryGetProperty("readback",out var readback);
                if(e.EnumerateObject().Count()!=(numeric?3:2)||
                    numeric&&(readback.ValueKind!=JsonValueKind.String||readback.GetString()!=NumericFrameAgreement.Protocol)||
                    !e.TryGetProperty("frame_key",out var key)||key.ValueKind!=JsonValueKind.String)return null;
                string? encoded=key.GetString();
                if(encoded is null||encoded.Length>684)return null;
                byte[] spki=Convert.FromBase64String(encoded);
                if(spki.Length>512||Convert.ToBase64String(spki)!=encoded)return null;
                using RSA rsa=RSA.Create();rsa.ImportSubjectPublicKeyInfo(spki,out int used);
                if(used!=spki.Length||rsa.KeySize!=2048||!rsa.ExportSubjectPublicKeyInfo().SequenceEqual(spki)||
                    !rsa.ExportParameters(false).Exponent!.SequenceEqual(new byte[]{1,0,1}))return null;
                return new("frame"){WebLease=lease,WebJob=job,WebFrameKey=encoded,WebNumericReadback=numeric};
            }
            var req=Parse(json);
            return req is null||req.Op=="frame"?null:req with{WebLease=lease,WebJob=job};
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or FormatException or CryptographicException or ArgumentException){return null;}
    }

    internal static readonly string[] Kinds =
        ["invoke", "toggle", "select", "expand", "collapse", "scroll_up", "scroll_down", "set_text", MultilineTextPolicy.Kind];

    private static readonly string[] ReportKinds = ["message", "question", "clarification", "action"];

    internal static SemanticRequest? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if(doc.RootElement.TryGetProperty("op",out var coordinateOp)&&coordinateOp.ValueKind==JsonValueKind.String&&coordinateOp.GetString()=="coordinate")
                return BackgroundCoordinateRequest.Parse(doc.RootElement) is { } coordinate?new SemanticRequest("coordinate"){Coordinate=coordinate}:null;
            // Explicit action subtype, not arbitrary serialized commands. The
            // existing relay action queue transports this shape without DB migration.
            if(doc.RootElement.TryGetProperty("op",out var actionOp)&&actionOp.ValueKind==JsonValueKind.String&&
                actionOp.GetString()=="action"&&doc.RootElement.TryGetProperty("kind",out var actionKind)&&
                actionKind.ValueKind==JsonValueKind.String&&actionKind.GetString()=="invoke_sequence")
            {
                if(Encoding.UTF8.GetByteCount(json)>2048||doc.RootElement.EnumerateObject().Count()!=3||
                    !doc.RootElement.TryGetProperty("refs",out var array)||array.ValueKind!=JsonValueKind.Array||
                    array.GetArrayLength() is <1 or >MaximumSequenceSteps) return null;
                var refs=new List<string>();
                foreach(var item in array.EnumerateArray())
                {
                    if(item.ValueKind!=JsonValueKind.String||item.GetString() is not {Length:34} sequenceReference||
                        !sequenceReference.StartsWith("c-",StringComparison.Ordinal)||
                        !sequenceReference.Skip(2).All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9')) return null;
                    refs.Add(sequenceReference);
                }
                return new("invoke_sequence"){SequenceRefs=refs.ToArray()};
            }
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in doc.RootElement.EnumerateObject())
            {
                if (item.Name is not ("op" or "ref" or "kind" or "text" or "url" or "app_id") ||
                    item.Value.ValueKind != JsonValueKind.String ||
                    !fields.TryAdd(item.Name, item.Value.GetString()!)) return null;
            }
            if (!fields.TryGetValue("op", out var op)) return null;
            if (op == "open_app")
                return fields.Count == 2 && fields.TryGetValue("app_id",out var app) &&
                    app.Length==64 && app.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9') ? new(op,AppId:app) : null;
            if(fields.ContainsKey("app_id"))return null;
            if (op == "open_url")
                return fields.Count == 2 && fields.TryGetValue("url", out var url) &&
                    OpsDock.LaunchOnly.LaunchContract.TryUri(url,out _) ? new(op,Url:url) : null;
            if (fields.ContainsKey("url")) return null;
            if (op is "status" or "start" or "observe" or "stop" or "frame")
                return fields.Count == 1 ? new(op) : null;
            if (op == "point")
                return fields.Count == 2 && fields.TryGetValue("ref", out var point) && ValidReference(point) ? new(op, point) : null;
            if (op == "report")
                return fields.Count == 3 && fields.TryGetValue("kind", out var reportKind) && ReportKinds.Contains(reportKind) &&
                    fields.TryGetValue("text", out var report) && report.Length <= 512 &&
                    !string.IsNullOrWhiteSpace(report) && ValidText(report) ? new(op, null, reportKind, report) : null;
            if (op != "action" || !fields.TryGetValue("ref", out var reference) ||
                !fields.TryGetValue("kind", out var kind) || !Kinds.Contains(kind) ||
                !ValidReference(reference)) return null;
            fields.TryGetValue("text", out var text);
            if (kind == MultilineTextPolicy.Kind)
            {
                if (!MultilineTextPolicy.IsValid(text) ||
                    Encoding.UTF8.GetByteCount(json) > MultilineTextPolicy.MaxWire) return null;
            }
            else if (kind == "set_text" ? text is null || !ValidText(text) : text is not null) return null;
            return new(op, reference, kind, text);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    private static bool ValidReference(string s) => s.Length is >= 1 and <= 128 &&
        s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');

    private static bool ValidText(string s)
    {
        if (s.Length is < 1 or > 1024) return false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
                return false;
            if (char.IsHighSurrogate(c))
            {
                if (++i == s.Length || !char.IsLowSurrogate(s[i])) return false;
            }
            else if (char.IsLowSurrogate(c)) return false;
        }
        return true;
    }
}

internal sealed class SemanticPipeEndpoint : IAsyncDisposable
{
    internal const int MaximumRequest = 16_384;
    internal const int MaximumResponse = 262_144;
    internal const int MaximumFrameResponse = 6 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly CancellationTokenSource stop = new();
    private readonly Task[] workers;
    private readonly Func<SemanticRequest, CancellationToken, Task<object>> handler;
    private readonly CancellationToken authorization;
    private readonly Func<bool>? responseAuthorized;
    private readonly Func<bool>? frameAuthorized;
    private readonly Func<long>? frameGeneration;
    private readonly Func<long>? sessionGeneration;
    private readonly Func<NamedPipeServerStream,bool>? helperHealth;
    private readonly Mutex? profileInstance;
    private int disposed;
    internal string Name { get; }

    internal SemanticPipeEndpoint(Func<SemanticRequest, CancellationToken, Task<object>> handler,
        CancellationToken authorization = default, Func<bool>? responseAuthorized = null,
        Func<bool>? frameAuthorized = null, Func<long>? frameGeneration = null,
        string? pipeName = null, Func<long>? sessionGeneration = null, Func<NamedPipeServerStream,bool>? helperHealth = null)
    {
        Name = pipeName ?? SemanticConnectionConfig.Prefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        if (!SemanticConnectionConfig.ValidName(Name)) throw new ArgumentException("Invalid semantic pipe identity.");
        // One persistent server per profile across Windows logon sessions;
        // never let two app instances consume requests for the same stable ID.
        if (pipeName is not null && OperatingSystem.IsWindows())
        {
            var instance = new Mutex(false, @"Global\" + Name, out bool created);
            if (!created) { instance.Dispose(); throw new InvalidOperationException("Semantic connection already active."); }
            profileInstance = instance;
        }
        this.sessionGeneration = sessionGeneration;
        this.helperHealth=helperHealth;
        this.handler = handler;
        this.authorization = authorization;
        this.responseAuthorized = responseAuthorized;
        this.frameAuthorized = frameAuthorized;
        this.frameGeneration = frameGeneration;
        // A pending confirmation must never block status or Stop.
        workers = Enumerable.Range(0, 3).Select(_ => Task.Run(ServeAsync)).ToArray();
    }

    internal static object Error(string code) => new { ok = false, status = code };

    private bool Authorized()
    {
        if (authorization.IsCancellationRequested) return false;
        try { return responseAuthorized?.Invoke() ?? true; }
        catch (Exception) { return false; }
    }

    private bool FrameAllowed(out long generation)
    {
        generation = 0;
        try
        {
            generation = frameGeneration?.Invoke() ?? 0;
            return frameAuthorized?.Invoke() ?? true;
        }
        catch (Exception) { return false; }
    }

    private bool CurrentSession(long epoch)
    {
        try { return (sessionGeneration?.Invoke() ?? 0) == epoch; }
        catch (Exception) { return false; }
    }

    private bool AuthorizedForResponse(bool frame, long generation, long sessionEpoch)
        => CurrentSession(sessionEpoch) && Authorized() && (!frame || (FrameAllowed(out long current) && generation == current));

    private async Task ServeAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 3,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                long sessionEpoch;
                try { sessionEpoch = sessionGeneration?.Invoke() ?? 0; }
                catch (Exception) { continue; }
                object response;
                bool frame = false, protectedResponse = false;
                long frameEpoch = 0;
                using (var read = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                {
                    read.CancelAfter(TimeSpan.FromSeconds(4));
                    var line = await ReadLineAsync(pipe, MaximumRequest, read.Token).ConfigureAwait(false);
                    var request = line is null ? null : SemanticRequest.Parse(line);
                    // Exact local-only heartbeat is intentionally NOT in SemanticRequest.Parse
                    // or model tool definitions. It is not a scope authorization.
                    if(line=="{\"op\":\"helper_health\"}" && helperHealth is not null)
                        response=helperHealth(pipe)?new {ok=true,status="helper_alive"}:Error("helper_unverified");
                    else if (request is null) response = Error("malformed_request");
                    else
                    {
                        request = request with { SessionEpoch = sessionEpoch };
                        frame = request.Op == "frame";
                        protectedResponse = request.Op is not ("status" or "stop");
                        if (request.Op != "status" && !CurrentSession(sessionEpoch))
                        {
                            response = Error("session_changed");
                            protectedResponse = false;
                        }
                        else if (protectedResponse && !Authorized())
                        {
                            response = Error("access_revoked");
                            protectedResponse = false;
                        }
                        else if (frame && !FrameAllowed(out frameEpoch))
                        {
                            response = Error("frame_disabled");
                            protectedResponse = false;
                        }
                        else
                        {
                            using var work = protectedResponse ?
                                CancellationTokenSource.CreateLinkedTokenSource(stop.Token, authorization) :
                                CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                            work.CancelAfter(TimeSpan.FromSeconds(request.Op switch { "action" or "coordinate" or "invoke_sequence" => 27, "observe" or "frame" => 15, "open_url" => 12, "open_app" => 20, _ => 4 }));
                            try { response = await handler(request, work.Token).WaitAsync(work.Token).ConfigureAwait(false); }
                            catch (OperationCanceledException) { response = Error("timed_out_or_revoked"); }
                            catch (Exception) { response = Error("operation_failed"); }
                        }
                    }
                }

                // Recheck before and after serializing a potentially sensitive
                // frame/observation. Stop and status still receive safe replies.
                if (protectedResponse && !AuthorizedForResponse(frame, frameEpoch, sessionEpoch))
                {
                    response = Error("access_revoked");
                    protectedResponse = false;
                }
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(response);
                try
                {
                    if (protectedResponse && !AuthorizedForResponse(frame, frameEpoch, sessionEpoch))
                    {
                        CryptographicOperations.ZeroMemory(bytes);
                        bytes = JsonSerializer.SerializeToUtf8Bytes(Error("access_revoked"));
                        protectedResponse = false;
                    }
                    if (bytes.Length >= (frame ? MaximumFrameResponse : MaximumResponse))
                    {
                        CryptographicOperations.ZeroMemory(bytes);
                        bytes = JsonSerializer.SerializeToUtf8Bytes(Error("response_too_large"));
                        protectedResponse = false;
                    }
                    using var write = protectedResponse ?
                        CancellationTokenSource.CreateLinkedTokenSource(stop.Token, authorization) :
                        CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    write.CancelAfter(TimeSpan.FromSeconds(frame ? 4 : 2));
                    // Delimiter commits the response. A revoked/truncated
                    // payload has no LF, so the client must discard it.
                    if (protectedResponse && !AuthorizedForResponse(frame, frameEpoch, sessionEpoch)) continue;
                    await pipe.WriteAsync(bytes, write.Token).ConfigureAwait(false);
                    if (protectedResponse && !AuthorizedForResponse(frame, frameEpoch, sessionEpoch)) continue;
                    await pipe.WriteAsync(new byte[] { 10 }, write.Token).ConfigureAwait(false);
                    await pipe.FlushAsync(write.Token).ConfigureAwait(false);
                }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or ObjectDisposedException or DecoderFallbackException or System.Net.Sockets.SocketException)
            {
                if (stop.IsCancellationRequested) break;
                // Avoid a hot loop if a local restriction prevents creation.
                try { await Task.Delay(50, stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    internal static async Task<string?> ReadLineAsync(Stream stream, int maximum, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[512];
        while (true)
        {
            int read = await stream.ReadAsync(chunk, token).ConfigureAwait(false);
            if (read == 0) return null;
            int newline = Array.IndexOf(chunk, (byte)'\n', 0, read);
            int length = newline < 0 ? read : newline;
            if (buffer.Length + length > maximum) return null;
            buffer.Write(chunk, 0, length);
            if (newline >= 0)
            {
                if (newline != read - 1) return null; // exactly one message for each connection
                return Utf8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        try { await Task.WhenAll(workers).ConfigureAwait(false); }
        finally { stop.Dispose(); profileInstance?.Dispose(); }
    }
}
