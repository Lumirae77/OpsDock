using System.Text;
using System.Text.Json;
using OpsDock.SemanticMcp;

internal static class FrameChecks
{
    // Real tiny RGB PNG fixtures constructed with IHDR, deflated scanlines,
    // and CRCs. The second fixture is deliberately a different image size.
    private const string One = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC";
    private const string Other = "iVBORw0KGgoAAAANSUhEUgAAAAMAAAACCAIAAAASFvFNAAAAEElEQVR4nGP4z8AAQQxwFgBB0gX7h/C5SAAAAABJRU5ErkJggg==";

    internal static async Task<int> RunAsync()
    {
        int count = 0;
        void Check(bool value, string name)
        {
            if (!value) throw new InvalidOperationException("frame check: " + name);
            count++;
        }
        byte[] Json(object obj) => JsonSerializer.SerializeToUtf8Bytes(obj);
        object Frame(string data, int width = 1, int height = 1, string mimeType = "image/png",
            string scope = "window", int? x = null, int? y = null, int sourceWidth = 100, int sourceHeight = 100) =>
            new { scope, label = "Selected", width, height, sourceWidth, sourceHeight, x, y, mimeType, data };
        byte[] Reply(params object[] images) => Json(new { ok = true, status = "frame", frames = images });

        Check(SemanticFrameReply.ValidImage(One, 1, 1), "real one-pixel PNG");
        Check(SemanticFrameReply.ValidImage(Other, 3, 2), "second valid PNG");
        Check(!SemanticFrameReply.ValidImage(One, 2, 1), "declared dimensions mismatch");
        Check(!SemanticFrameReply.ValidImage(One[..^4], 1, 1), "truncated PNG");
        var corrupt = Convert.FromBase64String(One);
        corrupt[30] ^= 0x80;
        Check(!SemanticFrameReply.ValidImage(Convert.ToBase64String(corrupt), 1, 1), "CRC mismatch");
        Check(!SemanticFrameReply.ValidImage("not-png", 1, 1), "not base64 PNG");
        Check(!SemanticFrameReply.ValidImage(One + "\n", 1, 1), "base64 with newline");
        Check(!SemanticFrameReply.ValidImage(new string('A', 524_292), 1, 1), "per-image size limit");

        var response = Reply(Frame(One), Frame(Other, 3, 2));
        var parsed = SemanticPipeClient.DecodeReply(response, "frame");
        Check(!parsed.IsError && parsed.Images?.Count == 2, "multiple independent PNGs");
        Check(parsed.Images![0].Data == One && parsed.Images[1].Data == Other, "PNG data unchanged and ordered");
        Check(!parsed.Text.Contains(One, StringComparison.Ordinal) && !parsed.Text.Contains(Other, StringComparison.Ordinal),
            "no base64 in text metadata");
        using var meta = JsonDocument.Parse(parsed.Text);
        Check(meta.RootElement.GetProperty("frames").GetArrayLength() == 2, "matching metadata order");
        Check(SemanticPipeClient.DecodeReply(response, "status").IsError, "image only on frame op");
        Check(SemanticPipeClient.DecodeReply(Reply(Frame(One,mimeType:"image/jpeg")), "frame").IsError, "incorrect MIME");
        Check(SemanticPipeClient.DecodeReply(Reply(Frame(One,width:2)), "frame").IsError, "incorrect dimensions");
        Check(SemanticPipeClient.DecodeReply(Reply(Frame(One,sourceWidth:0)), "frame").IsError, "bad source size");
        Check(SemanticPipeClient.DecodeReply(Reply(Frame(One,scope:"monitor",x:-1920,y:0,
            sourceWidth:1920,sourceHeight:1080)), "frame").Images?.Count == 1, "negative monitor origin");
        Check(SemanticPipeClient.DecodeReply(Reply(Frame(One,scope:"desktop")), "frame").IsError, "desktop origin required");
        Check(SemanticPipeClient.DecodeReply(Reply(Frame(One,x:0,y:0)), "frame").IsError, "no global coordinates for window");
        Check(SemanticPipeClient.DecodeReply(Reply(Frame(One,scope:"monitor",x:int.MaxValue,y:0)), "frame").IsError, "origin overflow denied");
        Check(SemanticPipeClient.DecodeReply(Reply(), "frame").IsError, "empty success rejected");
        Check(SemanticPipeClient.DecodeReply(Reply(Enumerable.Range(0,9).Select(_ => Frame(One)).ToArray()), "frame").IsError,
            "frame count bounded");
        Check(SemanticPipeClient.DecodeReply(new byte[SemanticFrameReply.FrameResponseLimit + 1], "frame").IsError,
            "frame envelope bounded");
        Check(SemanticPipeClient.DecodeReply(Json(new { ok = false, status = "access_revoked" }), "frame").IsError,
            "access revoked response remains error");
        Check(SemanticPipeClient.DecodeReply(Json(new { ok = false, status = "access_revoked", frames = new[] { Frame(One) } }), "frame").Images is null,
            "no images on revoked response");

        int calls = 0;
        var relay = new McpRelay((request, _) =>
        {
            Check(request.Op == "frame" && request.Reference is null, "wire frame without arbitrary selector");
            calls++;
            return Task.FromResult(parsed);
        });
        await relay.HandleAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"check","version":"1"}}}"""), CancellationToken.None);
        await relay.HandleAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""), CancellationToken.None);
        var actual = await relay.HandleAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"semantic_frame","arguments":{}}}"""), CancellationToken.None);
        using var result = JsonDocument.Parse(actual!);
        var content = result.RootElement.GetProperty("result").GetProperty("content");
        Check(content.GetArrayLength() == 3 && content[0].GetProperty("type").GetString() == "text", "one text + two image blocks");
        Check(content[1].GetProperty("type").GetString() == "image" &&
            content[1].GetProperty("mimeType").GetString() == "image/png" &&
            content[1].GetProperty("data").GetString() == One, "standard MCP image content");
        Check(content[2].GetProperty("data").GetString() == Other, "separate second image content");
        Check(!result.RootElement.GetProperty("result").GetProperty("isError").GetBoolean(), "frame call success");
        var denied = await relay.HandleAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"semantic_frame","arguments":{"monitor":3}}}"""), CancellationToken.None);
        using var deniedJson = JsonDocument.Parse(denied!);
        Check(deniedJson.RootElement.GetProperty("error").GetProperty("code").GetInt32() == -32602 && calls == 1,
            "assistant cannot widen scope");
        Console.WriteLine($"{count} PNG/MCP frame checks passed.");
        return count;
    }
}
