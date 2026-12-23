using System.IO.Pipes;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpsDock.SemanticMcp;

internal sealed record PipeRequest(
    [property: JsonPropertyName("op")] string Op,
    [property: JsonPropertyName("ref"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reference = null,
    [property: JsonPropertyName("kind"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonPropertyName("text"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null,
    [property: JsonPropertyName("url"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url = null,
    [property: JsonPropertyName("app_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AppId = null);

internal sealed record PipeReply(string Text, bool IsError, IReadOnlyList<SemanticImage>? Images = null)
{
    internal static PipeReply Failed(string message) => new(message, true);
}

internal sealed class SemanticPipeClient
{
    internal const string Prefix = "OpsDock.Semantic.";
    internal const int RequestLimit = 16_384;
    internal const int ResponseLimit = 262_144;
    private readonly string name;
    private readonly TimeSpan? testTimeout;

    internal SemanticPipeClient(string name, TimeSpan? testTimeout = null)
    {
        if (!IsValidName(name)) throw new ArgumentException("Invalid semantic pipe name.", nameof(name));
        this.name = name;
        this.testTimeout = testTimeout;
    }

    internal static bool IsValidName(string? name)
    {
        return OpsDock.App.SemanticConnectionConfig.ValidName(name);
    }

    internal static byte[] EncodeRequest(PipeRequest request)
    {
        if (!McpRelay.IsValidPipeRequest(request)) throw new InvalidDataException("Invalid semantic request.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(request);
        if (bytes.Length > RequestLimit) throw new InvalidDataException("Semantic request exceeds size limit.");
        return bytes;
    }

    internal static PipeReply DecodeReply(byte[] response, string? operation = null)
    {
        if (response.Length <= (operation == "frame" ? SemanticFrameReply.FrameResponseLimit : ResponseLimit))
        {
            try
            {
                using var parsed = StrictJson.Parse(response);
                if (parsed.RootElement.ValueKind == JsonValueKind.Object && StrictJson.HasUniqueKeys(parsed.RootElement))
                {
                    if (operation == "frame") return SemanticFrameReply.Parse(parsed.RootElement);
                    if (parsed.RootElement.TryGetProperty("frames", out _))
                        return PipeReply.Failed("Unexpected frame response; no image was delivered.");
                    bool error = parsed.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False;
                    return new PipeReply(Encoding.UTF8.GetString(response), error);
                }
            }
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidOperationException) { }
        }
        return PipeReply.Failed("OpsDock returned an invalid response; outcome is unknown, not retried.");
    }

    // Internal heartbeat: never exposed as a tool and never grants control.
    internal async Task SendHealthAsync(CancellationToken stop)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(limit.Token);
            await Program.WriteLineAsync(pipe,Encoding.UTF8.GetBytes("{\"op\":\"helper_health\"}"),limit.Token);
            _=await new BoundedLineReader(pipe).ReadAsync(1024,limit.Token);
        }
        catch(Exception e) when(e is IOException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or PlatformNotSupportedException or Win32Exception){}
    }

    internal async Task<PipeReply> CallAsync(PipeRequest request, CancellationToken stop)
    {
        if (!McpRelay.IsValidPipeRequest(request)) return PipeReply.Failed("Invalid semantic request.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(testTimeout ?? TimeSpan.FromSeconds(request.Op switch { "action" => 30, "observe" => 17, "frame" => 22, "open_url" => 15, "open_app" => 25, _ => 5 }));

        // Always start a new current-user-only connection. No listening
        // socket, credential storage, remote host or automatic retry.
        bool connected = false;
        try
        {
            var bytes = EncodeRequest(request);
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            await pipe.ConnectAsync(deadline.Token);
            connected = true;
            await Program.WriteLineAsync(pipe, bytes, deadline.Token);

            var response = await new BoundedLineReader(pipe).ReadAsync(request.Op == "frame" ? SemanticFrameReply.FrameResponseLimit : ResponseLimit, deadline.Token);
            if (response is null)
                return PipeReply.Failed("OpsDock closed the request without a response; outcome is unknown, not retried.");
            return DecodeReply(response, request.Op);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return !connected && request.Op == "status"
                ? new PipeReply("""{"ok":false,"status":"app_offline","message":"OpsDock is not reachable. Start the matching profile; no control is granted."}""", true)
                : PipeReply.Failed("Semantic request timed out; outcome is unknown, not retried.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            JsonException or DecoderFallbackException or InvalidOperationException or PlatformNotSupportedException or Win32Exception)
        {
            return !connected && request.Op == "status"
                ? new PipeReply("""{"ok":false,"status":"app_offline","message":"OpsDock is not reachable. Start the matching profile; no control is granted."}""", true)
                : PipeReply.Failed("Semantic pipe unavailable or invalid response; outcome is unknown, not retried.");
        }
    }
}
