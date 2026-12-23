using System.Buffers.Binary;
using System.Text.Json;
using System.IO;
namespace OpsDock.App;
internal static class BrowserQaWire
{
    internal const string PipeName="OpsDock.BrowserTabBridgeQA.v1";
    internal const string Origin="chrome-extension://nijpnilbceaahjaiclcnkeipledhelbl/";
    internal static bool Keys(JsonElement e,params string[] keys)=>e.ValueKind==JsonValueKind.Object&&e.EnumerateObject().Select(p=>p.Name).Order(StringComparer.Ordinal).SequenceEqual(keys.Order(StringComparer.Ordinal));
    internal static bool Str(JsonElement e,string key,string v)=>e.TryGetProperty(key,out var p)&&p.ValueKind==JsonValueKind.String&&p.GetString()==v;
    internal static bool Int(JsonElement e,string key,int v)=>e.TryGetProperty(key,out var p)&&p.ValueKind==JsonValueKind.Number&&p.TryGetInt32(out int n)&&n==v;
    internal static string? Hello(JsonElement e){if(!Keys(e,"op","session","protocol")||!Str(e,"op","hello")||!Int(e,"protocol",1))return null;var p=e.GetProperty("session");var s=p.ValueKind==JsonValueKind.String?p.GetString():null;return s is {Length:32}&&s.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9')?s:null;}
    internal static bool Command(JsonElement e,string op,int seq,string s)=>Keys(e,"op","seq","session")&&Str(e,"op",op)&&Int(e,"seq",seq)&&Str(e,"session",s);
    internal static bool Result(JsonElement e,int seq,string s,int count)=>Keys(e,"op","seq","session","count")&&Str(e,"op","result")&&Int(e,"seq",seq)&&Str(e,"session",s)&&Int(e,"count",count);
    internal static async Task<JsonDocument> Read(Stream s,CancellationToken ct){byte[] h=new byte[4];await s.ReadExactlyAsync(h,ct);uint n=BinaryPrimitives.ReadUInt32LittleEndian(h);if(n is <2 or >4096)throw new IOException("invalid frame size");byte[] b=new byte[n];await s.ReadExactlyAsync(b,ct);return JsonDocument.Parse(b,new JsonDocumentOptions{MaxDepth=3});}
    internal static async Task Write(Stream s,object value,CancellationToken ct){byte[] b=JsonSerializer.SerializeToUtf8Bytes(value);if(b.Length>4096)throw new IOException("invalid frame size");byte[] h=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(h,(uint)b.Length);await s.WriteAsync(h,ct);await s.WriteAsync(b,ct);await s.FlushAsync(ct);}
}
