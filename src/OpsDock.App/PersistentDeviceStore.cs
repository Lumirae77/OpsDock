using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpsDock.App;

// Windows CurrentUser DPAPI, atomic profile storage; no credentials in logs.
internal static class PersistentDeviceStore
{
    private static readonly byte[] Entropy=Encoding.UTF8.GetBytes("OpsDock.WebDevice.v1");
    internal static void Save(string profileDataDirectory,PersistentDeviceBinding binding,Uri pinnedOrigin)
    {
        if(!PersistentDeviceClient.Valid(binding,pinnedOrigin))throw new InvalidDataException("Invalid device binding.");
        Directory.CreateDirectory(profileDataDirectory);
        string file=Path.Combine(profileDataDirectory,"semantic-web-device.bin");
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        byte[] raw=JsonSerializer.SerializeToUtf8Bytes(binding);
        try{
            byte[] encrypted=ProtectedData.Protect(raw,Entropy,DataProtectionScope.CurrentUser);
            try{
                using(var fs=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){fs.Write(encrypted);fs.Flush(true);}
                File.Move(temp,file,true);
            }finally{CryptographicOperations.ZeroMemory(encrypted);}
        }finally{
            CryptographicOperations.ZeroMemory(raw);
            try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    internal static PersistentDeviceBinding? Load(string profileDataDirectory,Uri pinnedOrigin)
    {
        string file=Path.Combine(profileDataDirectory,"semantic-web-device.bin");
        if(!File.Exists(file))return null;
        using var fs=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(fs.Length is <1 or >8192)throw new InvalidDataException("Invalid stored binding.");
        byte[] encrypted=new byte[checked((int)fs.Length)];fs.ReadExactly(encrypted);
        byte[]? raw=null;
        try{
            raw=ProtectedData.Unprotect(encrypted,Entropy,DataProtectionScope.CurrentUser);
            var b=JsonSerializer.Deserialize<PersistentDeviceBinding>(raw);
            if(b is null||!PersistentDeviceClient.Valid(b,pinnedOrigin))throw new InvalidDataException("Stored binding invalid or expired.");
            return b;
        }finally{
            if(raw is not null)CryptographicOperations.ZeroMemory(raw);
            CryptographicOperations.ZeroMemory(encrypted);
        }
    }
    // Caller must confirm server revoke or clearly expose "forget locally".
    internal static void ForgetLocal(string profileDataDirectory)=>File.Delete(Path.Combine(profileDataDirectory,"semantic-web-device.bin"));
}
