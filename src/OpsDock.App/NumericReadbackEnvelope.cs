using System.Globalization;
using System.Security.Cryptography;
using System.Text;
namespace OpsDock.App;

// Prototype only. Independent authenticated sidecar for one fresh admitted frame job.
// Existing production v1 DB validators MUST reject this new field until a versioned rollout.
internal static class NumericReadbackEnvelope
{
    internal sealed record Payload(string alg,string key,string iv,string tag,string data);
    internal sealed record Envelope(string frame_id,long observedAtUnixMs,Payload encrypted);
    internal const string Algorithm="RSA-OAEP-256+A256GCM";
    internal const int MaximumCiphertext=40; // numeric ASCII/Unicode minus UTF8; bounded below before encrypt
    static bool Opaque(string? v)=>v is {Length:64}&&v.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9');
    static bool ValidId(string s)=>Guid.TryParseExact(s,"D",out var id)&&id!=Guid.Empty&&id.ToString("D")==s;
    internal static byte[] Aad(string lease,string job,string frameId,long observedAtUnixMs)
    {
        if(!Opaque(lease)||!Opaque(job)||!ValidId(frameId)||observedAtUnixMs<=0)throw new ArgumentException("bad binding");
        return Encoding.UTF8.GetBytes(string.Join('\n',"OpsDock/numeric-readback/v1",lease,job,frameId,observedAtUnixMs.ToString(CultureInfo.InvariantCulture)));
    }
    internal static Envelope Seal(string frameKey,string lease,string job,string frameId,long observedAtUnixMs,VisibleNumericReadback.Result result)
    {
        if(result.status!="visible_static_numeric_label"||!VisibleNumericReadback.IsNumericLabel(result.text)||frameKey is null||frameKey.Length>684)throw new ArgumentException("bad result");
        byte[] raw=Encoding.UTF8.GetBytes(result.text!);
        if(raw.Length>MaximumCiphertext){CryptographicOperations.ZeroMemory(raw);throw new ArgumentException("bad result length");}
        byte[] key=RandomNumberGenerator.GetBytes(32),iv=RandomNumberGenerator.GetBytes(12),tag=new byte[16],cipher=new byte[raw.Length];
        try
        {
            byte[] aad=Aad(lease,job,frameId,observedAtUnixMs),spki=Convert.FromBase64String(frameKey);
            if(Convert.ToBase64String(spki)!=frameKey||spki.Length>512)throw new ArgumentException("bad key");
            using RSA rsa=RSA.Create();rsa.ImportSubjectPublicKeyInfo(spki,out int used);
            if(used!=spki.Length||rsa.KeySize!=2048||!rsa.ExportSubjectPublicKeyInfo().SequenceEqual(spki)||!rsa.ExportParameters(false).Exponent!.SequenceEqual(new byte[]{1,0,1}))throw new ArgumentException("bad key");
            using var aes=new AesGcm(key,16);aes.Encrypt(iv,raw,cipher,tag,aad);
            byte[] wrapped=rsa.Encrypt(key,RSAEncryptionPadding.OaepSHA256);
            return new(frameId,observedAtUnixMs,new(Algorithm,Convert.ToBase64String(wrapped),Convert.ToBase64String(iv),Convert.ToBase64String(tag),Convert.ToBase64String(cipher)));
        }
        finally{CryptographicOperations.ZeroMemory(raw);CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(cipher);}
    }
}
