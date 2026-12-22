using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpsDock.App;

// Connection identity only. No session consent, scope, credentials, or
// permission can survive application restart in this file.
internal static class SemanticConnectionConfig
{
    internal const string Prefix = "OpsDock.Semantic.";
    internal const string FileName = "semantic-connection.json";
    private const int MaxFile = 4096;

    internal static bool ValidName(string? name) =>
        name is not null && name.Length == Prefix.Length + 48 &&
        name.StartsWith(Prefix, StringComparison.Ordinal) &&
        name.AsSpan(Prefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;

    internal static string GetOrCreate(string path)
    {
        path = Normalize(path);
        if (File.Exists(path)) return Read(path);

        var directory = Path.GetDirectoryName(path) ?? throw new ArgumentException("Connection config directory required.");
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        string pipe = Prefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new { version = 1, pipe });
                stream.Flush(flushToDisk: true);
            }
            // Same-directory atomic creation. A competing app/setup process
            // may win; read its completed file, never overwrite its identity.
            try { File.Move(temporary, path, overwrite: false); }
            catch (IOException) when (File.Exists(path)) { return Read(path); }
            return pipe;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static string ReadExisting(string path) => Read(Normalize(path));

    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Connection config path required.");
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetFileName(path), FileName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid connection config filename.");
        return path;
    }

    private static string Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 2 or > MaxFile) throw new InvalidDataException("Invalid connection config.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Connection config changed.");
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 2 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid connection config.");
        bool version = false;
        string? pipe = null;
        foreach (var field in doc.RootElement.EnumerateObject())
        {
            if (field.NameEquals("version") && !version && field.Value.ValueKind == JsonValueKind.Number &&
                field.Value.TryGetInt32(out int n) && n == 1) version = true;
            else if (field.NameEquals("pipe") && pipe is null && field.Value.ValueKind == JsonValueKind.String)
                pipe = field.Value.GetString();
            else throw new InvalidDataException("Invalid connection config fields.");
        }
        if (!version || !ValidName(pipe)) throw new InvalidDataException("Invalid connection config identity.");
        return pipe!;
    }
}
