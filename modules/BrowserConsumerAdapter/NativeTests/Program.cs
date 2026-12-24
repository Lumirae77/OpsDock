using System.Text.Json;
using OpsDock.Browser;
static void Check(bool v,string n){if(!v)throw new Exception(n);Console.WriteLine("PASS "+n);}
const string id="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
using var doc=JsonDocument.Parse("""{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","command":{"op":"list"}}""");
Check(Wire.Command(doc.RootElement,id),"valid list");
using var extra=JsonDocument.Parse("""{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","command":{"op":"list","url":"https://example.test"}}""");
Check(!Wire.Command(extra.RootElement,id),"reject extra");
using var bind=JsonDocument.Parse("""{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","command":{"op":"bind","tabId":4,"windowId":1,"url":"https://example.test/"}}""");
Check(Wire.Command(bind.RootElement,id),"valid local bind");
using var invalid=JsonDocument.Parse("""{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","command":{"op":"bind","tabId":4,"windowId":1,"url":"file:///x"}}""");
Check(!Wire.Command(invalid.RootElement,id),"deny file scheme");
using var invoke=JsonDocument.Parse("""{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","command":{"op":"action","session":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","seq":2,"ref":"cccccccccccccccccccccccccccccccc","kind":"invoke"}}""");
Check(Wire.Command(invoke.RootElement,id),"valid action");
using var wrong=JsonDocument.Parse("""{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","command":{"op":"action","session":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","seq":2,"ref":"cccccccccccccccccccccccccccccccc","kind":"eval"}}""");
Check(!Wire.Command(wrong.RootElement,id),"deny code execution");
using var res=JsonDocument.Parse("""{"id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","result":{"ok":true,"status":"observed"}}""");
Check(Wire.Response(res.RootElement,id)&&!Wire.Response(res.RootElement,"dddddddddddddddddddddddddddddddd"),"matched response");
using var ms=new MemoryStream();await Wire.Write(ms,doc.RootElement,CancellationToken.None);ms.Position=0;using var read=await Wire.Read(ms,CancellationToken.None);Check(Wire.Command(read.RootElement,id),"framed roundtrip");
using var oversized=new MemoryStream(BitConverter.GetBytes(2*1024*1024));try{using var broken=await Wire.Read(oversized,CancellationToken.None);throw new Exception("size accepted");}catch(IOException){Console.WriteLine("PASS bounded message");}
foreach(string kind in new[]{"scroll_up","scroll_down"})
{
 var command=new{ id,command=new{op="action",session=new string('b',32),seq=2,@ref=new string('c',32),kind}};
 using var js=JsonDocument.Parse(JsonSerializer.Serialize(command));Check(Wire.Command(js.RootElement,id),"scroll exact command "+kind);
 using var text=JsonDocument.Parse(JsonSerializer.Serialize(new{id,command=new{op="action",session=new string('b',32),seq=2,@ref=new string('c',32),kind,text="no"}}));Check(!Wire.Command(text.RootElement,id),"scroll extra text refused");
 using var point=JsonDocument.Parse(JsonSerializer.Serialize(new{id,command=new{op="action",session=new string('b',32),seq=2,@ref=new string('c',32),kind,x=5,y=6}}));Check(!Wire.Command(point.RootElement,id),"scroll arbitrary coordinate refused");
}
