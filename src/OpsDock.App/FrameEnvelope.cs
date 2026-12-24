using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OpsDock.App;

// Standalone source-only crypto envelope. No OS, capture, network, storage or logs.
internal static class FrameEnvelope
{
    internal sealed record Metadata(string frame_id,int width,int height,int sourceWidth,int sourceHeight,int expiresInSeconds,long capturedAtUnixMs,string mimeType);
    internal sealed record Encrypted(string alg,string key,string iv,string tag,string data);
    internal sealed record Payload(string frame_id,int width,int height,int sourceWidth,int sourceHeight,int expiresInSeconds,long capturedAtUnixMs,string mimeType,Encrypted encrypted);
    internal sealed record Reply(bool ok,string status,Payload frame);
    internal sealed record NumericReply(bool ok,string status,Payload frame,NumericReadbackEnvelope.Envelope numericReadback);
    const int MaxPng=180*1024;
    static bool Opaque(string? value)=>value is {Length:64} && value.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9');
    static bool ValidId(string s)=>Guid.TryParseExact(s,"D",out var id)&&id!=Guid.Empty&&id.ToString("D")==s;
    internal static byte[] Aad(string lease,string job,Metadata f)
    {
        if(!Opaque(lease)||!Opaque(job)||!ValidId(f.frame_id)||f.width is <1 or >1280||f.height is <1 or >1280||f.sourceWidth<f.width||f.sourceHeight<f.height||(long)f.sourceWidth*f.sourceHeight>16777216||Math.Abs((long)f.width*f.sourceHeight-(long)f.height*f.sourceWidth)>Math.Max(f.sourceWidth,f.sourceHeight)||f.expiresInSeconds!=15||f.capturedAtUnixMs<=0||f.mimeType!="image/png") throw new ArgumentException("Invalid frame binding");
        string N(long n)=>n.ToString(CultureInfo.InvariantCulture);
        return Encoding.UTF8.GetBytes(string.Join('\n',"OpsDock/frame/v1",lease,job,f.frame_id,N(f.width),N(f.height),N(f.sourceWidth),N(f.sourceHeight),N(f.capturedAtUnixMs),"15","image/png"));
    }
    internal static Reply Seal(string frameKey,string lease,string job,Metadata f,byte[] png)
    {
        if(png is null||png.Length is <57 or >MaxPng||frameKey is null||frameKey.Length>684) throw new ArgumentException("Invalid frame input");
        byte[] aad=Aad(lease,job,f),spki=Convert.FromBase64String(frameKey);
        if(Convert.ToBase64String(spki)!=frameKey||spki.Length>512)throw new ArgumentException("Invalid frame key");
        using RSA rsa=RSA.Create();rsa.ImportSubjectPublicKeyInfo(spki,out int used);
        if(used!=spki.Length||rsa.KeySize!=2048||!rsa.ExportSubjectPublicKeyInfo().SequenceEqual(spki)||!rsa.ExportParameters(false).Exponent!.SequenceEqual(new byte[]{1,0,1}))throw new ArgumentException("Invalid frame key");
        byte[] key=RandomNumberGenerator.GetBytes(32),iv=RandomNumberGenerator.GetBytes(12),tag=new byte[16],cipher=new byte[png.Length];
        try
        {
            using var aes=new AesGcm(key,16);aes.Encrypt(iv,png,cipher,tag,aad);
            var wrapped=rsa.Encrypt(key,RSAEncryptionPadding.OaepSHA256);
            return new(true,"frame",new(f.frame_id,f.width,f.height,f.sourceWidth,f.sourceHeight,f.expiresInSeconds,f.capturedAtUnixMs,f.mimeType,new("RSA-OAEP-256+A256GCM",Convert.ToBase64String(wrapped),Convert.ToBase64String(iv),Convert.ToBase64String(tag),Convert.ToBase64String(cipher))));
        }
        finally {CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(png);CryptographicOperations.ZeroMemory(cipher);}
    }
}
