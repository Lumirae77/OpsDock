using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;

// Standalone QA only. No listener, remote network, arbitrary commands or control of other tabs.
const string expectedOrigin="chrome-extension://nijpnilbceaahjaiclcnkeipledhelbl/";
if(args.Length<1||args[0]!=expectedOrigin)return 1;
using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
var ct=deadline.Token;using var input=Console.OpenStandardInput();using var output=Console.OpenStandardOutput();
try
{
    using var hello=await Read(input,ct);
    var h=hello.RootElement;
    if(!Keys(h,"op","session","protocol")||!Str(h,"op","hello")||!Int(h,"protocol",1))return 1;
    string? session=h.GetProperty("session").ValueKind==JsonValueKind.String?h.GetProperty("session").GetString():null;
    if(session is null||session.Length!=32||!Regex.IsMatch(session,"^[a-f0-9]{32}$",RegexOptions.CultureInvariant))return 1;
    string[] commands=["observe","click","observe","stop"];
    for(int i=1;i<=commands.Length;i++)
    {
        ct.ThrowIfCancellationRequested();
        await Write(output,new{op=commands[i-1],seq=i,session},ct);
        using var reply=await Read(input,ct);var e=reply.RootElement;
        if(i==4)
        {
            if(!Keys(e,"op","seq","session")||!Str(e,"op","stopped")||!Int(e,"seq",i)||!Str(e,"session",session))return 1;
        }
        else if(!Keys(e,"op","seq","session","count")||!Str(e,"op","result")||!Int(e,"seq",i)||!Str(e,"session",session)||!Int(e,"count",i==1?0:1))return 1;
    }
    await Write(output,new{op="done",seq=4,session},ct);
    try{var log=Path.Combine(AppContext.BaseDirectory,"browser-qa-result.log");if(!File.Exists(log)||new FileInfo(log).Length<8192)File.AppendAllText(log,$"{DateTimeOffset.UtcNow:O} PASS one click, counter 0->1, stopped{Environment.NewLine}");}catch(IOException){}catch(UnauthorizedAccessException){}
    return 0;
}
catch(Exception ex) when(ex is IOException or EndOfStreamException or JsonException or InvalidOperationException or OperationCanceledException or ArgumentException){return 1;}

static bool Keys(JsonElement e,params string[] keys)=>e.ValueKind==JsonValueKind.Object&&e.EnumerateObject().Select(p=>p.Name).Order(StringComparer.Ordinal).SequenceEqual(keys.Order(StringComparer.Ordinal));
static bool Str(JsonElement e,string key,string v)=>e.TryGetProperty(key,out var p)&&p.ValueKind==JsonValueKind.String&&p.GetString()==v;
static bool Int(JsonElement e,string key,int v)=>e.TryGetProperty(key,out var p)&&p.ValueKind==JsonValueKind.Number&&p.TryGetInt32(out int n)&&n==v;
static async Task<JsonDocument> Read(Stream s,CancellationToken ct)
{
    byte[] header=new byte[4];await s.ReadExactlyAsync(header,ct);uint n=BinaryPrimitives.ReadUInt32LittleEndian(header);
    if(n is <2 or >4096)throw new IOException("invalid frame size");byte[] body=new byte[n];await s.ReadExactlyAsync(body,ct);return JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=3});
}
static async Task Write(Stream s,object value,CancellationToken ct)
{
    byte[] body=JsonSerializer.SerializeToUtf8Bytes(value);if(body.Length>4096)throw new IOException("invalid frame size");byte[] header=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(header,(uint)body.Length);await s.WriteAsync(header,ct);await s.WriteAsync(body,ct);await s.FlushAsync(ct);
}
