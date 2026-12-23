using System.Text.Json;
using OpsDock.App;
using System.Security.Cryptography;
// Reads ONLY generated test fixture via stdin; never runs capture.
using var doc=JsonDocument.Parse(Console.In.ReadToEnd());var root=doc.RootElement;
var meta=root.GetProperty("metadata").Deserialize<FrameEnvelope.Metadata>()!;
var raw=Convert.FromBase64String(root.GetProperty("data").GetString()!);
try {var reply=FrameEnvelope.Seal(root.GetProperty("frame_key").GetString()!,root.GetProperty("lease").GetString()!,root.GetProperty("job").GetString()!,meta,raw);if(raw.Any(b=>b!=0))throw new Exception("Test input not cleared");Console.Write(JsonSerializer.Serialize(reply));}
finally {CryptographicOperations.ZeroMemory(raw);}
