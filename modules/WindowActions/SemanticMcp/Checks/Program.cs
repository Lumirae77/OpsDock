using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using OpsDock.SemanticMcp;

static class Checks
{
    private static int passed;

    private static void Expect(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        passed++;
    }

    private static async Task<JsonDocument?> Request(McpRelay relay, string request)
    {
        var reply = await relay.HandleAsync(Encoding.UTF8.GetBytes(request), CancellationToken.None);
        return reply is null ? null : JsonDocument.Parse(reply);
    }

    private static async Task Handshake(McpRelay relay)
    {
        using var response = await Request(relay, """
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"check","version":"1"}}}
            """);
        Expect(response!.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString() == "2025-11-25", "initialize");
        Expect(await Request(relay, """{"jsonrpc":"2.0","method":"notifications/initialized"}""") is null, "initialized silent");
    }

    private static async Task ExpectError(McpRelay relay, string request, int code)
    {
        using var response = await Request(relay, request);
        Expect(response!.RootElement.GetProperty("error").GetProperty("code").GetInt32() == code, $"error {code}: {request}");
    }

    private static async Task HealthHandshake(bool pipes)
    {
        int initialized=0,calls=0;
        var relay=new McpRelay((_,_)=>{calls++;return Task.FromResult(new PipeReply("{}",false));},()=>initialized++);
        await Request(relay,"""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Expect(initialized==0,"health not started before valid initialize");
        await Handshake(relay);
        Expect(initialized==1&&calls==0,"health only after stdio initialized and no control dispatch");
        await Request(relay,"""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Expect(initialized==1,"duplicate initialized not another health loop");
        using var rejected=await Request(relay,"""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"helper_health","arguments":{}}}""");
        Expect(rejected!.RootElement.TryGetProperty("error",out _)&&calls==0,"health not exposed to model");
        if(!pipes)return;
        string name=NewPipe();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        var serverWork=Task.Run(async()=>{
            await server.WaitForConnectionAsync(timeout.Token);
            var raw=await new BoundedLineReader(server).ReadAsync(1024,timeout.Token);
            Expect(raw is not null&&Encoding.UTF8.GetString(raw)=="""{"op":"helper_health"}""","health uses exact bounded local pipe wire");
            await Program.WriteLineAsync(server,Encoding.UTF8.GetBytes("""{"ok":true,"status":"helper_alive"}"""),timeout.Token);
        });
        await new SemanticPipeClient(name).SendHealthAsync(timeout.Token);
        await serverWork;
    }

    private static async Task Protocol()
    {
        var calls = new List<PipeRequest>();
        var fake = new McpRelay((request, _) =>
        {
            calls.Add(request);
            return Task.FromResult(new PipeReply("""{"ok":true,"description":"состояние"}""", false));
        });
        await ExpectError(fake, """{"jsonrpc":"2.0","id":0,"method":"tools/list"}""", -32002);
        await Handshake(fake);
        using var list = await Request(fake, """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
        var names = list!.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()
            .Select(tool => tool.GetProperty("name").GetString()).ToArray();
        Expect(names.SequenceEqual(new[]{"semantic_status","semantic_start","semantic_observe","semantic_frame","semantic_point","semantic_action","semantic_write_empty_editor","semantic_report","semantic_open_app","semantic_open_url","semantic_stop"}), "eleven tools");
        using var status = await Request(fake, """{"jsonrpc":"2.0","id":"status","method":"tools/call","params":{"name":"semantic_status","arguments":{}}}""");
        Expect(calls.Count == 1 && calls[0].Op == "status", "status dispatch");
        Expect(status!.RootElement.GetProperty("id").GetString() == "status", "string id");
        Expect(status.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString() == """{"ok":true,"description":"состояние"}""", "verbatim pipe text");
        using var action = await Request(fake, """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"semantic_action","arguments":{"ref":"abc:123","kind":"set_text","text":"Привет 🌙"}}}""");
        Expect(calls.Count == 2 && calls[1] == new PipeRequest("action","abc:123","set_text","Привет 🌙"), "action dispatch");
        foreach (var kind in new[]{"invoke","toggle","select","expand","collapse","scroll_up","scroll_down"})
        {
            using var reply = await Request(fake, JsonSerializer.Serialize(new { jsonrpc="2.0", id=4, method="tools/call", @params=new { name="semantic_action", arguments=new { @ref="abc", kind } } }));
            Expect(calls[^1] == new PipeRequest("action","abc",kind,null), "supported action " + kind);
        }
        using var observe = await Request(fake, """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"semantic_observe"}}""");
        Expect(calls[^1].Op == "observe", "observe dispatch");
        using var point = await Request(fake, """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"semantic_point","arguments":{"ref":"abc:123"}}}""");
        Expect(calls[^1] == new PipeRequest("point","abc:123"), "point dispatch");
        using var stop = await Request(fake, """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"semantic_stop","arguments":{}}}""");
        Expect(calls[^1].Op == "stop", "stop dispatch");
        using var start = await Request(fake, """{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"semantic_start","arguments":{}}}""");
        Expect(calls[^1] == new PipeRequest("start"), "start cannot choose scope");
        foreach (var category in new[]{"message","question","clarification","action"})
        {
            using var report = await Request(fake, JsonSerializer.Serialize(new{jsonrpc="2.0",id=14,method="tools/call",@params=new{name="semantic_report",arguments=new{kind=category,text="Готово 🌙"}}}));
            Expect(calls[^1] == new PipeRequest("report",null,category,"Готово 🌙"), "report category "+category);
        }
        using var launch=await Request(fake,"""{"jsonrpc":"2.0","id":42,"method":"tools/call","params":{"name":"semantic_open_url","arguments":{"url":"https://www.youtube.com/"}}}""");
        Expect(calls[^1]==new PipeRequest("open_url",Url:"https://www.youtube.com/"),"exact launch-only URL dispatch");
        Expect(Encoding.UTF8.GetString(SemanticPipeClient.EncodeRequest(calls[^1]))=="""{"op":"open_url","url":"https://www.youtube.com/"}""","only URL on launch request");
        using var multiline=await Request(fake,JsonSerializer.Serialize(new{jsonrpc="2.0",id=43,method="tools/call",@params=new{name="semantic_write_empty_editor",arguments=new{@ref="abc",text="int main() {\n\treturn 0;\n}\n"}}}));
        Expect(calls[^1]==new PipeRequest("action","abc","write_empty_editor","int main() {\n\treturn 0;\n}\n"),"dedicated multiline tool exact wire");
        var count = calls.Count;
        await ExpectError(fake,"""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_action","arguments":{"ref":"abc","kind":"write_empty_editor","text":"x"}}}""",-32602);
        await ExpectError(fake,"""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_write_empty_editor","arguments":{"ref":"abc","text":"x","overwrite":true}}}""",-32602);
        var appId=new string('a',64);
        using var appLaunch=await Request(fake,JsonSerializer.Serialize(new{jsonrpc="2.0",id=43,method="tools/call",@params=new{name="semantic_open_app",arguments=new{app_id=appId}}}));
        Expect(calls[^1]==new PipeRequest("open_app",AppId:appId),"typed app dispatch");
        count++;
        await ExpectError(fake,JsonSerializer.Serialize(new{jsonrpc="2.0",id=44,method="tools/call",@params=new{name="semantic_open_app",arguments=new{app_id=appId,path="cmd.exe"}}}),-32602);
        Expect(!McpRelay.IsValidPipeRequest(new PipeRequest("status",AppId:appId)),"app_id cannot attach to other op");
        await ExpectError(fake,"""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_open_url","arguments":{"url":"https://www.youtube.com/?x=1"}}}""",-32602);
        await ExpectError(fake,"""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_open_url","arguments":{"url":"https://music.yandex.ru/","ref":"a"}}}""",-32602);
        await ExpectError(fake,"""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_open_url","arguments":{"url":"file:///C:/test"}}}""",-32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_action","arguments":{"ref":"abc","kind":"click"}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_action","arguments":{"ref":"abc","kind":"set_text"}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_action","arguments":{"ref":"abc","kind":"invoke","text":"x"}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_action","arguments":{"ref":"bad/ref","kind":"invoke"}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_action","arguments":{"ref":"abc","kind":"set_text","text":"a\nb"}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_action","arguments":{"ref":"abc","kind":"set_text","text":"a\u200bb"}}}""", -32602);

        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_action","arguments":{"ref":"abc","kind":"invoke","kind":"toggle"}}}""", -32600);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_point","arguments":{"ref":"abc","kind":"invoke"}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_point","arguments":{"ref":"bad/ref"}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_point","arguments":{}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_stop","arguments":{"extra":1}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"wrong"}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"other"}""", -32601);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":null,"method":"ping"}""", -32600);
        await ExpectError(fake, """{"broken":""", -32700);
        await ExpectError(fake, """[{"jsonrpc":"2.0","id":7,"method":"ping"}]""", -32600);
        Expect(await Request(fake, """{"jsonrpc":"2.0","method":"tools/call","params":{"name":"semantic_stop"}}""") is null, "notification cannot trigger action");
        Expect(calls.Count == count, "invalid and notification actions not dispatched");

        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_start","arguments":{"scope":"desktop"}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_report","arguments":{"kind":"action","text":"ok","ref":"a"}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_report","arguments":{"kind":"unknown","text":"ok"}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_report","arguments":{"kind":"message","text":"  "}}}""", -32602);
        await ExpectError(fake, """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"semantic_report","arguments":{"kind":"message","text":"a\nb"}}}""", -32602);
        Expect(await Request(fake, """{"jsonrpc":"2.0","method":"tools/call","params":{"name":"semantic_start"}}""") is null, "notification start cannot execute");
        Expect(calls.Count == count, "invalid start/report never dispatched");
        Expect(McpRelay.IsValidPipeRequest(new PipeRequest("report",null,"message",new string('x',512))), "report length boundary");
        Expect(!McpRelay.IsValidPipeRequest(new PipeRequest("report",null,"message",new string('x',513))), "oversized report");
        Expect(!McpRelay.IsValidPipeRequest(new PipeRequest("report",null,"message","a\u202e")), "report format rejected");

        var denied = new McpRelay((_, _) => Task.FromResult(new PipeReply("""{"ok":false,"error":"denied"}""", true)));
        await Handshake(denied);
        using var failure = await Request(denied, """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"semantic_observe"}}""");
        Expect(failure!.RootElement.GetProperty("result").GetProperty("isError").GetBoolean(), "pipe denial IsError");
    }

    private static async Task Lines()
    {
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("abc\r\ndef\n"));
        var reader = new BoundedLineReader(stream);
        Expect(Encoding.UTF8.GetString((await reader.ReadAsync(4, CancellationToken.None))!) == "abc", "CRLF");
        Expect(Encoding.UTF8.GetString((await reader.ReadAsync(3, CancellationToken.None))!) == "def", "retained next line");
        Expect(await reader.ReadAsync(3, CancellationToken.None) is null, "clean EOF");
        await using var over = new MemoryStream(Encoding.UTF8.GetBytes("12345\n"));
        try
        {
            await new BoundedLineReader(over).ReadAsync(4, CancellationToken.None);
            throw new InvalidOperationException("oversize accepted");
        }
        catch (InvalidDataException) { passed++; }
        await using var incomplete = new MemoryStream(Encoding.UTF8.GetBytes("abc"));
        try
        {
            await new BoundedLineReader(incomplete).ReadAsync(4, CancellationToken.None);
            throw new InvalidOperationException("incomplete accepted");
        }
        catch (InvalidDataException) { passed++; }
    }

    private static async Task WireCodec()
    {
        static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value);
        foreach (var op in new[] {"status","start","observe","frame","stop"})
            Expect(Encoding.UTF8.GetString(SemanticPipeClient.EncodeRequest(new PipeRequest(op))) ==
                JsonSerializer.Serialize(new { op }), "exact wire " + op);
        Expect(Encoding.UTF8.GetString(SemanticPipeClient.EncodeRequest(new PipeRequest("point","r1"))) ==
            """{"op":"point","ref":"r1"}""", "wire guide point omits kind and text");
        Expect(Encoding.UTF8.GetString(SemanticPipeClient.EncodeRequest(new PipeRequest("action","r1","invoke"))) ==
            """{"op":"action","ref":"r1","kind":"invoke"}""", "wire action omits text");
        Expect(Encoding.UTF8.GetString(SemanticPipeClient.EncodeRequest(new PipeRequest("report",null,"action","done"))) ==
            """{"op":"report","kind":"action","text":"done"}""", "wire report cannot act");
        using var encoded = JsonDocument.Parse(SemanticPipeClient.EncodeRequest(new PipeRequest("action","r1","set_text","Привет 🌙")));
        Expect(encoded.RootElement.GetProperty("text").GetString() == "Привет 🌙", "wire Unicode text");
        try
        {
            SemanticPipeClient.EncodeRequest(new PipeRequest("action","r1","invoke","forbidden"));
            throw new InvalidOperationException("invalid request encoded");
        }
        catch (InvalidDataException) { passed++; }

        Expect(SemanticPipeClient.DecodeReply(Utf8("""{"ok":true,"text":"Привет"}""")) ==
            new PipeReply("""{"ok":true,"text":"Привет"}""", false), "wire valid response");
        Expect(SemanticPipeClient.DecodeReply(Utf8("""{"ok":false}""")).IsError, "wire rejected response");
        Expect(SemanticPipeClient.DecodeReply(Utf8("""{"ok":true,"ok":false}""")).IsError, "wire duplicate response");
        Expect(SemanticPipeClient.DecodeReply(Utf8("""["not-object"]""")).IsError, "wire response object only");
        Expect(SemanticPipeClient.DecodeReply(Utf8("{partial")).IsError, "wire malformed response");
        Expect(SemanticPipeClient.DecodeReply(new byte[] { 0xc3, 0x28 }).IsError, "wire malformed UTF-8");
        Expect(SemanticPipeClient.DecodeReply(new byte[SemanticPipeClient.ResponseLimit + 1]).IsError, "wire response bound");

        var missing = new SemanticPipeClient(NewPipe(), TimeSpan.FromMilliseconds(150));
        var absent = await missing.CallAsync(new PipeRequest("action","r1","toggle",null), CancellationToken.None);
        Expect(absent.IsError && absent.Text.Contains("not retried", StringComparison.Ordinal), "unavailable pipe no retry");
    }

    private static string NewPipe() => SemanticPipeClient.Prefix + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")[..16];

    private static async Task ActualPipe()
    {
        var name = NewPipe();
        Expect(SemanticPipeClient.IsValidName(name), "valid pipe name");
        Expect(!SemanticPipeClient.IsValidName("OpsDock.Semantic." + new string('A', 48)), "reject uppercase pipe");
        Expect(!SemanticPipeClient.IsValidName("other." + new string('a', 48)), "reject other prefix");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var serve = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync(timeout.Token);
            var reader = new BoundedLineReader(server);
            var raw = await reader.ReadAsync(SemanticPipeClient.RequestLimit, timeout.Token);
            using var request = JsonDocument.Parse(raw!);
            Expect(request.RootElement.GetProperty("op").GetString() == "action", "real pipe op");
            Expect(request.RootElement.GetProperty("ref").GetString() == "r1", "real pipe ref");
            Expect(request.RootElement.GetProperty("kind").GetString() == "invoke", "real pipe kind");
            Expect(!request.RootElement.TryGetProperty("text", out _), "real pipe omits text");
            await server.WriteAsync(Encoding.UTF8.GetBytes("""{"ok":true,"state":"done"}"""+"\n"), timeout.Token);
            await server.FlushAsync(timeout.Token);
        });
        var reply = await new SemanticPipeClient(name).CallAsync(new PipeRequest("action","r1","invoke",null), timeout.Token);
        Expect(!reply.IsError && reply.Text == """{"ok":true,"state":"done"}""", "real pipe reply");
        await serve;

    }

    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 0 && args is not ["--protocol-only"]) return 2;
        await HealthHandshake(!args.Contains("--protocol-only"));
        await Protocol();
        await Lines();
        await WireCodec();
        passed += await FrameChecks.RunAsync();
        if (args.Length == 0)
            await ActualPipe();
        else
            Console.WriteLine("NamedPipeServer round-trip skipped explicitly (--protocol-only).");
        Console.WriteLine($"{passed} semantic MCP checks passed.");
        return 0;
    }
}
