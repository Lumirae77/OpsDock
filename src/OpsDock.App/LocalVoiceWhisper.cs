using System.IO;
using System.Security.Cryptography;
using OpsDock.Infrastructure;
using Whisper.net;

namespace OpsDock.App;

internal interface ILocalVoiceRecognizer
{
    string? FindModel(string? explicitPath);
    Task VerifyAsync(string path,CancellationToken token);
    Task<string> RecognizeAsync(string path,float[] samples,CancellationToken token);
}

/// <summary>Reuses the pinned multilingual OpsDock Whisper base model. Read-only; no downloader or remote service.</summary>
internal sealed class LocalVoiceWhisper : ILocalVoiceRecognizer
{
    private const int ModelBytes=147_951_465;
    private static readonly byte[] Digest=Convert.FromHexString("60ED5BC3DD14EEA856493D334349B405782DDCAF0028D4B5DF4088345FBA2EFE");
    internal static string DefaultModelPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpsDockV2-ScreenView","data","models","ggml-base.bin");
    public string? FindModel(string? explicitPath)
    {
        var chosen=explicitPath ?? Environment.GetEnvironmentVariable("OPSDOCK_LOCAL_VOICE_MODEL");
        var candidates=string.IsNullOrWhiteSpace(chosen) ? new[]{Path.Combine(AppContext.BaseDirectory,"voice","models","ggml-base.bin"),Path.Combine(AppPaths.DataDirectory,"models","ggml-base.bin"),DefaultModelPath} : new[]{chosen};
        foreach(var path in candidates)
        {
            try { if(IsLocalPath(path) && new FileInfo(path).Length==ModelBytes) return path; }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        return null;
    }
    private static bool IsLocalPath(string path)
    {
        if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\",StringComparison.Ordinal) || path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1]!=':' || path[2] is not ('\\' or '/')) return false;
        var root=Path.GetPathRoot(path)!;
        if(new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
        for(var item=new FileInfo(path).Directory;item is not null;item=item.Parent)
            if((item.Attributes&FileAttributes.ReparsePoint)!=0) return false;
        return (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;
    }
    private static async Task<FileStream> OpenVerifiedAsync(string path,CancellationToken token)
    {
        // Keep a read-only lock until factory/processor exit: no time-of-check/model replacement on Windows.
        if(!IsLocalPath(path)) throw new InvalidDataException("Local model path required.");
        var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
        try
        {
            if(file.Length!=ModelBytes || !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(file,token).ConfigureAwait(false),Digest))
                throw new InvalidDataException("Whisper model checksum mismatch.");
            file.Position=0; token.ThrowIfCancellationRequested(); return file;
        }catch { file.Dispose(); throw; }
    }
    public async Task VerifyAsync(string path,CancellationToken token) { await using var model=await OpenVerifiedAsync(path,token).ConfigureAwait(false); }
    public async Task<string> RecognizeAsync(string path,float[] samples,CancellationToken token)
    {
        if(samples.Length<4000 || samples.Length>16_000*15 || !samples.Any(x=>MathF.Abs(x)>=.015f)) return "";
        await using var model=await OpenVerifiedAsync(path,token).ConfigureAwait(false);
        using var factory=WhisperFactory.FromPath(path);
        using var processor=factory.CreateBuilder().WithThreads(2).WithNoContext().WithLanguage("ru")
            .WithGreedySamplingStrategy(_=>{}).WithTemperature(0).WithTemperatureInc(0).Build();
        List<string> words=[];
        await foreach(var segment in processor.ProcessAsync(samples,token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            string t=segment.Text.Trim();if(t.Length!=0) words.Add(t);
            if(words.Count>12) return ""; // an unexpectedly lengthy utterance is ambiguous, never execute a prefix
        }
        token.ThrowIfCancellationRequested();
        var text=string.Join(" ",words);
        return text.Length<=1024 ? text : "";
    }
}
