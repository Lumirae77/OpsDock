using OpsDock.App;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Security.Cryptography;
int count=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name); Console.WriteLine("PASS "+name);count++;}
using var rsa=RSA.Create(2048);
string key=Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
string lease=new('a',64),job=new('b',64);
string frame=JsonSerializer.Serialize(new{op="frame",frame_key=key,readback=NumericFrameAgreement.Protocol},new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
string old=JsonSerializer.Serialize(new{op="frame",frame_key=key});
Check(SemanticRequest.ParseWeb(frame,lease,job) is {WebNumericReadback:true} result&&result.WebFrameKey==key&&result.WebLease==lease&&result.WebJob==job,"exact explicit numeric web request");
Check(SemanticRequest.ParseWeb(old,lease,job) is {WebNumericReadback:false},"legacy web frame unchanged");
Check(SemanticRequest.Parse(frame)==null,"local numeric frame denied");
Check(SemanticRequest.Parse("{\"op\":\"frame\"}") is {WebNumericReadback:false},"legacy local frame unchanged");
foreach(string malformed in new[]{frame.Replace("visible_numeric_v1","unsupported"),frame.Replace("\"readback\":","\"extra\":true,\"readback\":"),frame.Replace("\"readback\":","\"readback\":\"visible_numeric_v1\",\"readback\":"),frame.Replace(key,"invalid"),frame.Replace(key,key+" "),frame.Replace("\"frame\"","\"status\""),frame.Replace("\"frame_key\":","\"readback\":\"visible_numeric_v1\",\"frame_key\":"),"{\"op\":\"frame\",\"readback\":\"visible_numeric_v1\"}"})
 Check(SemanticRequest.ParseWeb(malformed,lease,job)==null,"malformed frame rejected");
Check(SemanticRequest.ParseWeb(frame,"invalid",job)==null&&SemanticRequest.ParseWeb(frame,lease,"invalid")==null,"invalid authority refused");
Check(SemanticRequest.ParseWeb("{\"op\":\"status\"}",lease,job) is {WebNumericReadback:false},"normal semantic status unchanged");
using var wrongRsa=RSA.Create(1024);
Check(SemanticRequest.ParseWeb(frame.Replace(key,Convert.ToBase64String(wrongRsa.ExportSubjectPublicKeyInfo())),lease,job)==null,"wrong RSA size refused");
var origin=new Uri("https://fixture.invalid/");
var binding=new PersistentDeviceBinding(origin,new string('d',64),new string('e',64),DateTimeOffset.UtcNow.AddDays(1));
long epoch=1;
var fake=new MockHttp();using var client=new HttpClient(fake);
var granted=await PersistentDeviceClient.ArmVisualNumericAsync(client,binding,origin,true,1,()=>epoch,CancellationToken.None);
Check(granted.Lease==lease&&granted.AgentToken==job&&fake.Paths.SequenceEqual(new[]{"/device/arm-visual-numeric"}),"new lease endpoint only");
using(var doc=JsonDocument.Parse(fake.Bodies.Single())){var e=doc.RootElement;Check(e.EnumerateObject().Count()==3&&e.GetProperty("device_id").GetString()==binding.DeviceId&&e.GetProperty("coordinate_enabled").GetBoolean()&&PersistentDeviceClient.Opaque(e.GetProperty("arm_nonce").GetString()),"exact arm payload");}
Check(fake.Auth.Single()==binding.DeviceToken,"device authorization unchanged");
fake.Clear();await PersistentDeviceClient.ArmVisualAsync(client,binding,origin,false,1,()=>epoch,CancellationToken.None);Check(fake.Paths.SequenceEqual(new[]{"/device/arm-visual"}),"legacy lease endpoint unchanged");
fake.Clear();fake.Fail=true;try {await PersistentDeviceClient.ArmVisualNumericAsync(client,binding,origin,false,1,()=>epoch,CancellationToken.None);throw new Exception("unexpected grant");}catch(InvalidOperationException){}Check(fake.Paths.SequenceEqual(new[]{"/device/arm-visual-numeric"}),"failed new endpoint no fallback");
fake.Clear();fake.Fail=false;fake.BeforeReply=()=>epoch=2;try{await PersistentDeviceClient.ArmVisualNumericAsync(client,binding,origin,false,1,()=>epoch,CancellationToken.None);throw new Exception("stale grant");}catch(InvalidOperationException){}Check(fake.Paths.SequenceEqual(new[]{"/device/arm-visual-numeric","/agent"}),"stale epoch revokes granted lease");
fake.Clear();fake.BeforeReply=null;using var stop=new CancellationTokenSource();stop.Cancel();try{await PersistentDeviceClient.ArmVisualNumericAsync(client,binding,origin,false,2,()=>epoch,stop.Token);throw new Exception("stop failed");}catch(InvalidOperationException){}Check(fake.Paths.Count==0,"Stop prevents network attempt");
Console.WriteLine($"{count} checks passed.");
sealed class MockHttp:HttpMessageHandler{internal List<string> Paths=new(),Bodies=new(),Auth=new();internal bool Fail;internal Action? BeforeReply;internal void Clear(){Paths.Clear();Bodies.Clear();Auth.Clear();} protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){Paths.Add(req.RequestUri!.AbsolutePath);Bodies.Add(await req.Content!.ReadAsStringAsync(ct));Auth.Add(req.Headers.Authorization!.Parameter!);BeforeReply?.Invoke();return new(Fail?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK){RequestMessage=req,Content=new StringContent(JsonSerializer.Serialize(new{lease=new string('a',64),agent_token=new string('b',64),expires_in=120}))};}}
