using OpsDock.App;
using System.Text;
using System.IO.Pipes;
using System.Text.Json;

int count = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name); count++;
}
foreach (string op in new[] { "observe", "status", "stop", "frame", "start" })
    Check(SemanticRequest.Parse($"{{\"op\":\"{op}\"}}")?.Op == op, "parse " + op);
Check(SemanticRequest.Parse("""{"op":"open_url","url":"https://www.youtube.com/"}""") is {Op:"open_url",Url:"https://www.youtube.com/"},"open exact YouTube");
Check(SemanticRequest.Parse("""{"op":"open_url","url":"https://music.yandex.ru/"}""") is {Op:"open_url",Url:"https://music.yandex.ru/"},"open exact Yandex Music");
foreach(var badUrl in new[]{"""{"op":"open_url","url":"https://www.youtube.com/?x=1"}""","""{"op":"open_url","url":"http://www.youtube.com/"}""","""{"op":"open_url","url":"https://www.youtube.com/","ref":"a"}""","""{"op":"action","ref":"a","kind":"invoke","url":"https://www.youtube.com/"}""","""{"op":"status","url":"https://www.youtube.com/"}"""})
    Check(SemanticRequest.Parse(badUrl) is null,"reject launch shape or URL");
foreach (string k in SemanticRequest.Kinds.Where(k => k != "set_text" && k != MultilineTextPolicy.Kind))
    Check(SemanticRequest.Parse($"{{\"op\":\"action\",\"ref\":\"c-1\",\"kind\":\"{k}\"}}")?.Kind == k,k);
Check(SemanticRequest.Parse("{\"op\":\"action\",\"ref\":\"c-1\",\"kind\":\"set_text\",\"text\":\"Привет 🌙\"}")?.Text == "Привет 🌙","valid Unicode text");
Check(SemanticRequest.Parse("{\"op\":\"point\",\"ref\":\"c-1\"}")?.Op=="point","point");
foreach (var category in new[]{"message","question","clarification","action"})
    Check(SemanticRequest.Parse(JsonSerializer.Serialize(new {op="report",kind=category,text="Готово 🌙"})) is {Ref:null, Text:"Готово 🌙"}, "report "+category);
Check(SemanticRequest.Parse(JsonSerializer.Serialize(new {op="report",kind="message",text=new string('x',512)})) != null, "report limit");
Check(SemanticRequest.Parse(JsonSerializer.Serialize(new {op="report",kind="message",text=new string('x',513)})) == null, "reject oversized report");
foreach (var bad in new[]
{
    """{"op":"start","scope":"desktop"}""",
    """{"op":"start","ref":"a"}""",
    """{"op":"report","kind":"action","text":"hello","ref":"a"}""",
    """{"op":"report","kind":"unknown","text":"hello"}""",
    """{"op":"report","kind":"message","text":" "}""",
    """{"op":"report","kind":"message","text":"a\nb"}""",
    """{"op":"report","kind":"message","text":"a\u202e"}""",
    """{"op":"report","kind":"message"}""",
    "[]", "null", "{", "{}", "{\"op\":\"status\",\"op\":\"stop\"}",
    "{\"op\":\"status\",\"ref\":\"a\"}",
    "{\"op\":\"frame\",\"ref\":\"a\"}", "{\"op\":\"point\"}",
    "{\"op\":\"point\",\"ref\":\"a\",\"kind\":\"invoke\"}",
    "{\"op\":\"action\",\"ref\":\"a\",\"kind\":\"click\"}",
    "{\"op\":\"action\",\"ref\":\"a\",\"kind\":\"invoke\",\"text\":\"bad\"}",
    "{\"op\":\"action\",\"ref\":\"a\",\"kind\":\"set_text\"}",
    "{\"op\":\"action\",\"ref\":\"a\",\"kind\":\"set_text\",\"text\":\"\\u0000\"}",
    "{\"op\":\"action\",\"ref\":\"a\",\"kind\":\"set_text\",\"text\":\"\\ud800\"}",
    "{\"op\":\"action\",\"ref\":\"a\",\"kind\":\"set_text\",\"text\":\"\\u202e\"}",
    "{\"op\":\"action\",\"ref\":\"a b\",\"kind\":\"invoke\"}",
    "{\"op\":\"action\",\"ref\":42,\"kind\":\"invoke\"}",
    "{\"op\":\"action\",\"ref\":\"a\",\"kind\":\"invoke\",\"extra\":\"yes\"}"
})
    Check(SemanticRequest.Parse(bad) is null, "reject " + bad);
string code = "int main() {\n\treturn 0;\n}\n";
string EditorWire(string value) => JsonSerializer.Serialize(new{op="action", @ref="doc-1", kind=MultilineTextPolicy.Kind, text=value});
Check(SemanticRequest.Parse(EditorWire(code))?.Text == code, "multiline pipe exact text");
foreach (string bad in new[] {"", "a\0b", "a\rb", "a\u202eb", "a\U000e0001b", "a\u2028b", new string('x',4097), new string('界',2731)})
    Check(SemanticRequest.Parse(EditorWire(bad)) is null, "reject malformed multiline");
Check(SemanticRequest.Parse("""{"op":"action","ref":"a","kind":"write_empty_editor"}""") is null,"multiline requires text");
Check(SemanticRequest.Parse("""{"op":"action","ref":"a","kind":"write_empty_editor","text":"x","text":"y"}""") is null,"multiline duplicate rejected");
Check(SemanticRequest.Parse("""{"op":"action","ref":"a","kind":"write_empty_editor","text":"x","overwrite":"yes"}""") is null,"no overwrite parameter");
Check(SemanticRequest.Parse(EditorWire(new string('а',4096))) is null,"encoded wire cap despite valid UTF8 length");
Check(MultilineTextPolicy.CheckEmpty(()=>true,n=>n==1?"":null)=="empty","bounded emptiness");
Check(MultilineTextPolicy.CheckEmpty(()=>true,n=>"x")=="editor_not_empty","existing text denied");
Check(MultilineTextPolicy.CheckEmpty(()=>true,n=>null)=="editor_unverified","unknown content denied");
Check(MultilineTextPolicy.CheckEmpty(()=>false,n=>throw new Exception("stale read"))=="target_changed","stale denied before read");
bool current=true;
Check(MultilineTextPolicy.CheckEmpty(()=>current,n=>{current=false;return "";})=="target_changed","Stop/change during read denies");
Check(MultilineTextPolicy.VerifyReceipt(code,()=>true,n=>code.Replace("\n","\r\n")),"CRLF equivalent exact receipt");
Check(!MultilineTextPolicy.VerifyReceipt(code,()=>true,n=>code.TrimEnd()),"final newline not ignored");
Check(!MultilineTextPolicy.VerifyReceipt(code,()=>true,n=>code+"x"),"extra contents not ignored");
Check(!MultilineTextPolicy.VerifyReceipt(code,()=>false,n=>throw new Exception("stale readback")),"no readback after revoked");
var appOpaque=new string('b',64);
Check(SemanticRequest.Parse(JsonSerializer.Serialize(new{op="open_app",app_id=appOpaque}))?.AppId==appOpaque,"typed app id");
Check(SemanticRequest.Parse(JsonSerializer.Serialize(new{op="open_app",app_id=appOpaque,path="cmd.exe"})) is null,"app arbitrary path rejected");
Check(SemanticRequest.Parse(JsonSerializer.Serialize(new{op="status",app_id=appOpaque})) is null,"app id forbidden on status");
Check(SemanticRequest.Parse(JsonSerializer.Serialize(new{op="open_app",app_id="bad"})) is null,"app malformed id rejected");
async Task<string?> Read(string a, int max=32) =>
    await SemanticPipeEndpoint.ReadLineAsync(new MemoryStream(Encoding.UTF8.GetBytes(a)),max,CancellationToken.None);
Check(await Read("abc\n") == "abc","wire line");
Check(await Read("abc") is null,"wire truncated");
Check(await Read("abc\nxyz\n") is null,"wire multiple");
Check(await Read("abcd\n",3) is null,"wire size limit");
Check(await Read(new string('x', 1024)+"\n",1024) == new string('x',1024),"wire fragmented");

var configRoot = Path.Combine(Path.GetTempPath(),"OpsDock-config-check-"+Guid.NewGuid().ToString("N"));
try
{
    var configPath=Path.Combine(configRoot, "data", SemanticConnectionConfig.FileName);
    var first=SemanticConnectionConfig.GetOrCreate(configPath);
    Check(SemanticConnectionConfig.ValidName(first),"config generated stable 48hex");
    Check(SemanticConnectionConfig.GetOrCreate(configPath)==first,"config idempotent");
    using (var json=JsonDocument.Parse(File.ReadAllBytes(configPath)))
        Check(json.RootElement.EnumerateObject().Count()==2 && json.RootElement.GetProperty("version").GetInt32()==1 &&
            json.RootElement.GetProperty("pipe").GetString()==first,"config identity only no consent");
    var other=Path.Combine(configRoot,"other","data",SemanticConnectionConfig.FileName);
    var race=await Task.WhenAll(Enumerable.Range(0,12).Select(_=>Task.Run(()=>SemanticConnectionConfig.GetOrCreate(other))));
    Check(race.Distinct().Count()==1 && race[0]!=first,"concurrent setup atomic and profiles isolated");
    Check(Directory.GetFiles(Path.GetDirectoryName(other)!).Length==1,"no incomplete setup file");
    foreach(var bad in new[]{"{}", "{bad", """{"version":1,"pipe":"OpsDock.Semantic.invalid"}""", """{"version":1,"version":1,"pipe":"x"}""",
            JsonSerializer.Serialize(new{version=1,pipe=first,consent=true}), new string('x',4097)})
    {
        File.WriteAllText(other,bad);
        try { SemanticConnectionConfig.GetOrCreate(other); throw new Exception("invalid config accepted"); }
        catch(Exception ex) when(ex is InvalidDataException or JsonException){}
        Check(File.ReadAllText(other)==bad,"invalid config not overwritten");
    }
    try { SemanticConnectionConfig.GetOrCreate(Path.Combine(configRoot,"wrong.json")); throw new Exception("invalid path accepted"); }
    catch(ArgumentException) { Check(!File.Exists(Path.Combine(configRoot,"wrong.json")),"invalid filename rejected"); }
    var blocked=Path.Combine(configRoot,"blocked");
    File.WriteAllText(blocked,"keep");
    try { SemanticConnectionConfig.GetOrCreate(Path.Combine(blocked,SemanticConnectionConfig.FileName)); throw new Exception("invalid folder accepted"); }
    catch(IOException) { Check(File.ReadAllText(blocked)=="keep","invalid parent left unchanged"); }
    Check(SemanticRequest.Parse("""{"op":"start","SessionEpoch":123}""")==null,"reject client epoch");
}
finally { if(Directory.Exists(configRoot)) Directory.Delete(configRoot,true); }

if (args.Contains("--pipes"))
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var ep = new SemanticPipeEndpoint(async (r,t) => {
        if (r.Op == "action") { entered.TrySetResult(); await gate.Task.WaitAsync(t); }
        if (r.Op == "stop") gate.TrySetResult();
        return new {ok=true,status=r.Op};
    });
    async Task<string?> Call(string json, string? endpointName = null)
    {
        await using var p = new NamedPipeClientStream(".",endpointName ?? ep.Name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(5000);
        await p.ConnectAsync(timeout.Token);
        await p.WriteAsync(Encoding.UTF8.GetBytes(json+"\n"),timeout.Token);
        return await SemanticPipeEndpoint.ReadLineAsync(p,262144,timeout.Token);
    }
    int healthCalls=0,handlerCalls=0;bool helperTrusted=false;
    await using var healthEndpoint=new SemanticPipeEndpoint((_,_)=>{
        handlerCalls++;return Task.FromResult<object>(new{ok=true,status="unexpected"});
    },helperHealth:_=>{healthCalls++;return helperTrusted;});
    Check(SemanticRequest.Parse("""{"op":"helper_health"}""")==null,"helper health cannot enter web/model semantic parser");
    Check((await Call("""{"op":"helper_health"}""",healthEndpoint.Name))!.Contains("helper_unverified"),"unverified local peer denied");
    helperTrusted=true;
    Check((await Call("""{"op":"helper_health"}""",healthEndpoint.Name))!.Contains("helper_alive"),"verified local peer heartbeat accepted");
    Check((await Call("""{"op":"helper_health","ref":"fake"}""",healthEndpoint.Name))!.Contains("malformed_request"),"health extra fields denied");
    Check(healthCalls==2&&handlerCalls==0,"health never dispatches scope or control handler");
    var action = Call("{\"op\":\"action\",\"ref\":\"a\",\"kind\":\"invoke\"}");
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
    Check((await Call("{\"op\":\"status\"}"))!.Contains("\"status\":\"status\""),"status while action pending");
    Check((await Call("{\"op\":\"stop\"}"))!.Contains("\"status\":\"stop\""),"stop while action pending");
    Check((await action)!.Contains("\"status\":\"action\""),"pending released");
    using var revoked = new CancellationTokenSource();
    await using var revokedEndpoint = new SemanticPipeEndpoint((r,t) =>
    {
        if (r.Op == "frame")
        {
            revoked.Cancel();
            return Task.FromResult<object>(new {ok=true,status="frame",frames=new[]{"must_not_leave"}});
        }
        return Task.FromResult<object>(new {ok=true,status="stopped"});
    }, revoked.Token);
    var stale = await Call("{\"op\":\"frame\"}", revokedEndpoint.Name);
    Check(stale is null || (!stale.Contains("must_not_leave",StringComparison.Ordinal) &&
        stale.Contains("\"ok\":false",StringComparison.Ordinal)), "frame payload withheld after revoked token");
    Check((await Call("{\"op\":\"stop\"}", revokedEndpoint.Name))!.Contains("\"status\":\"stopped\""),
        "stop still responds after authorization revoked");


    int frameCalls = 0;
    int frameAllowed = 0;
    long frameEpoch = 0;
    await using var gated = new SemanticPipeEndpoint((r,t) =>
    {
        if (r.Op == "frame")
        {
            Interlocked.Increment(ref frameCalls);
            // Simulate local demonstration toggled off then back on during capture/serialization.
            Volatile.Write(ref frameAllowed,0); Interlocked.Increment(ref frameEpoch);
            Volatile.Write(ref frameAllowed,1); Interlocked.Increment(ref frameEpoch);
            return Task.FromResult<object>(new {ok=true,status="frame",frames=new[]{"old_frame_never_leave"}});
        }
        return Task.FromResult<object>(new {ok=true,status=r.Op});
    }, frameAuthorized:()=>Volatile.Read(ref frameAllowed)==1, frameGeneration:()=>Interlocked.Read(ref frameEpoch));
    Check((await Call("""{"op":"frame"}""",gated.Name))!.Contains("frame_disabled"), "frame disabled pre-handler");
    Check(frameCalls == 0,"disabled frame never dispatches");
    Check((await Call("""{"op":"start"}""",gated.Name))!.Contains("start"),"start independent of display");
    Check((await Call("""{"op":"report","kind":"action","text":"done"}""",gated.Name))!.Contains("report"),"report independent of display");
    Volatile.Write(ref frameAllowed,1); Interlocked.Increment(ref frameEpoch);
    var old = await Call("""{"op":"frame"}""",gated.Name);
    Check(frameCalls == 1 && (old is null || (!old.Contains("old_frame_never_leave") && old.Contains("access_revoked"))),
        "disabled/re-enabled frame epoch invalidates old capture");


    // Persistent connection survives session generations. A generation change
    // while response is pending must discard the previous session payload.
    long sessionEpoch=1;
    var stable=SemanticConnectionConfig.Prefix+Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
    var oldEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var oldRelease=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var persistent=new SemanticPipeEndpoint(async (r,t)=>
    {
        if(r.Op=="observe")
        {
            oldEntered.TrySetResult(); await oldRelease.Task.WaitAsync(t);
            return new {ok=true,status="observe",secret="previous_scope"};
        }
        if(r.Op=="stop") Interlocked.Increment(ref sessionEpoch);
        return new {ok=true,status=r.Op,epoch=r.SessionEpoch};
    },pipeName:stable,sessionGeneration:()=>Interlocked.Read(ref sessionEpoch));
    Check(persistent.Name==stable,"stable endpoint uses saved ID");
    if(OperatingSystem.IsWindows())
    {
        try { await using var duplicate = new SemanticPipeEndpoint((_,_)=>Task.FromResult<object>(new{ok=true}),pipeName:stable); throw new Exception("duplicate endpoint accepted"); }
        catch(InvalidOperationException) { Check(true,"duplicate profile endpoint rejected"); }
    }
    var previous=Call("""{"op":"observe"}""",stable);
    await oldEntered.Task.WaitAsync(TimeSpan.FromSeconds(4));
    Check((await Call("""{"op":"stop"}""",stable))!.Contains("stop"),"persistent stop reply survives epoch change");
    Interlocked.Increment(ref sessionEpoch); // rearm different scope
    oldRelease.TrySetResult();
    var previousReply=await previous;
    Check(previousReply is null || (!previousReply.Contains("previous_scope")&&previousReply.Contains("access_revoked")),"previous epoch reply withheld");
    var next=await Call("""{"op":"start"}""",stable);
    Check(next!.Contains("\"epoch\":3")&&next.Contains("start"),"same stable endpoint new epoch");

}
else Console.WriteLine("SKIP named-pipe test: use --pipes on Windows.");
Console.WriteLine($"{count} checks passed.");
