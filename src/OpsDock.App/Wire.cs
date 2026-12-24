using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers.Binary;
using System.Text.Json;
namespace OpsDock.Browser;
public static class Wire
{
    public const int MaxBytes=512*1024;
    public const string PipeName="OpsDock.BrowserConsumer.v2";
    public const string Origin="chrome-extension://ngpljicplakddlafbnoggijpneojpjin/";
    static bool Exact(JsonElement e,params string[] keys)=>e.ValueKind==JsonValueKind.Object&&e.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(keys.Order());
    static string? Str(JsonElement e,string k)=>e.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    static bool Hex(string? s)=>s is {Length:32}&&s.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    static bool Int(JsonElement e,string k,int min)=>e.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)&&n>=min;
    static bool Url(string? s)=>s is {Length:>0 and <=4096}&&Uri.TryCreate(s,UriKind.Absolute,out var u)&&(u.Scheme=="http"||u.Scheme=="https")&&u.UserInfo.Length==0;
    static bool Text(string? s)=>s is {Length:<=4000}&&s.All(c=>c is '\r' or '\n' or '\t'||!char.IsControl(c));
    public static bool Hello(JsonElement e)=>Exact(e,"op","protocol")&&Str(e,"op")=="hello"&&e.GetProperty("protocol").ValueKind==JsonValueKind.Number&&e.GetProperty("protocol").TryGetInt32(out int n)&&n==2;
    public static string? Id(JsonElement e)=>e.ValueKind==JsonValueKind.Object&&Hex(Str(e,"id"))?Str(e,"id"):null;
    public static bool Command(JsonElement e,string id)
    {
        if(!Exact(e,"id","command")||!Hex(id)||Str(e,"id")!=id)return false;
        var c=e.GetProperty("command");if(c.ValueKind!=JsonValueKind.Object)return false;
        string? op=Str(c,"op");return op switch{
          "list"=>Exact(c,"op"),
          "bind"=>Exact(c,"op","tabId","windowId","url")&&Int(c,"tabId",0)&&Int(c,"windowId",0)&&Url(Str(c,"url")),
          "start" or "stop"=>Exact(c,"op","session")&&Hex(Str(c,"session")),
          "observe"=>Exact(c,"op","session","seq")&&Hex(Str(c,"session"))&&Int(c,"seq",1),
          "action"=>Hex(Str(c,"session"))&&Hex(Str(c,"ref"))&&Int(c,"seq",1)&&(Str(c,"kind") switch{
             "invoke" or "scroll_up" or "scroll_down"=>Exact(c,"op","session","seq","ref","kind"),
             "set_text"=>Exact(c,"op","session","seq","ref","kind","text")&&Text(Str(c,"text")),
             _=>false}),
          _=>false};
    }
    public static bool Response(JsonElement e,string id)=>Exact(e,"id","result")&&Hex(id)&&Str(e,"id")==id&&e.GetProperty("result").ValueKind==JsonValueKind.Object&&e.GetProperty("result").TryGetProperty("ok",out var ok)&&ok.ValueKind is JsonValueKind.True or JsonValueKind.False;
    public static async Task<JsonDocument> Read(Stream s,CancellationToken ct)
    {
        byte[] header=new byte[4];await s.ReadExactlyAsync(header,ct);int count=BinaryPrimitives.ReadInt32LittleEndian(header);
        if(count<1||count>MaxBytes)throw new IOException("message size");
        byte[] b=new byte[count];await s.ReadExactlyAsync(b,ct);return JsonDocument.Parse(b,new JsonDocumentOptions{MaxDepth=20});
    }
    public static async Task Write(Stream s,JsonElement value,CancellationToken ct)
    {
        byte[] b=JsonSerializer.SerializeToUtf8Bytes(value);if(b.Length>MaxBytes)throw new IOException("message size");
        byte[] header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,b.Length);await s.WriteAsync(header,ct);await s.WriteAsync(b,ct);await s.FlushAsync(ct);
    }
}
