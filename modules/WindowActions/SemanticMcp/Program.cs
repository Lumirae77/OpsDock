using System.Text;
using System.Text.Json;

namespace OpsDock.SemanticMcp;

internal static class Program
{
    internal static async Task<int> Main(string[] args)
    {
        if (args is ["--setup", var configPath])
        {
            try
            {
                // Explicit local setup only. Output is captured by the setup
                // script, not emitted on an MCP JSON-RPC connection.
                Console.WriteLine(OpsDock.App.SemanticConnectionConfig.GetOrCreate(configPath));
                return 0;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or NotSupportedException)
            {
                Console.Error.WriteLine("Unable to create/read semantic connection config. Existing data was not replaced.");
                return 2;
            }
        }
        string pipeName;
        if (args is ["--config", var connectionPath])
        {
            try { pipeName = OpsDock.App.SemanticConnectionConfig.ReadExisting(connectionPath); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or NotSupportedException)
            {
                Console.Error.WriteLine("Connection config missing or invalid. Run Connect-MCP first.");
                return 2;
            }
        }
        else if (args is ["--pipe",var explicitPipe] && SemanticPipeClient.IsValidName(explicitPipe))
            pipeName = explicitPipe;
        else
        {
            Console.Error.WriteLine("Usage: OpsDock.SemanticMcp --config <semantic-connection.json> | --pipe OpsDock.Semantic.<48 lowercase hex digits>");
            return 2;
        }

        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdown.Cancel();
        };

        var client = new SemanticPipeClient(pipeName);
        var initialized=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var relay = new McpRelay(client.CallAsync,()=>initialized.TrySetResult());
        var health=HeartbeatAsync();
        async Task HeartbeatAsync()
        {
            try
            {
                await initialized.Task.WaitAsync(shutdown.Token);
                while(!shutdown.IsCancellationRequested)
                {
                    await client.SendHealthAsync(shutdown.Token);
                    await Task.Delay(TimeSpan.FromSeconds(4),shutdown.Token);
                }
            }
            catch(OperationCanceledException){}
        }
        try
        {
            await RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), relay, shutdown.Token);
            return 0;
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            return 0;
        }
        catch (IOException)
        {
            Console.Error.WriteLine("MCP stdio transport closed.");
            return 1;
        }
        finally{shutdown.Cancel();await health;}
    }

    private static async Task RunAsync(Stream input, Stream output, McpRelay relay, CancellationToken stop)
    {
        var reader = new BoundedLineReader(input);
        while (!stop.IsCancellationRequested)
        {
            byte[]? line;
            try
            {
                line = await reader.ReadAsync(McpRelay.LineLimit, stop);
            }
            catch (InvalidDataException)
            {
                // Refuse to resynchronize after an overlong or unterminated request.
                await WriteLineAsync(output, McpRelay.Error(null, -32600, "Invalid or oversized request line."), stop);
                return;
            }

            if (line is null) return;
            var reply = await relay.HandleAsync(line, stop);
            if (reply is not null) await WriteLineAsync(output, reply, stop);
        }
    }

    internal static async Task WriteLineAsync(Stream stream, byte[] payload, CancellationToken stop)
    {
        await stream.WriteAsync(payload, stop);
        await stream.WriteAsync(new byte[]{ 10 }, stop);
        await stream.FlushAsync(stop);
    }
}

// One bounded byte-oriented reader. It retains bytes read ahead after LF;
// unlike TextReader.ReadLine, allocation never grows with an attacker line.
internal sealed class BoundedLineReader(Stream input)
{
    private readonly byte[] buffer = new byte[4096];
    private int start;
    private int end;

    internal async Task<byte[]?> ReadAsync(int maxBytes, CancellationToken stop)
    {
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        using var result = new MemoryStream(Math.Min(maxBytes, 4096));
        while (true)
        {
            if (start == end)
            {
                end = await input.ReadAsync(buffer, stop);
                start = 0;
                if (end == 0)
                {
                    if (result.Length == 0) return null;
                    throw new InvalidDataException("Unterminated line.");
                }
            }

            int newline = Array.IndexOf(buffer, (byte)10, start, end - start);
            int length = (newline < 0 ? end : newline) - start;
            if (result.Length + length > maxBytes)
                throw new InvalidDataException("Line exceeds size limit.");

            result.Write(buffer, start, length);
            start += length;
            if (newline < 0) continue;

            start++; // LF
            var bytes = result.ToArray();
            if (bytes.Length > 0 && bytes[^1] == 13)
                return bytes[..^1];
            return bytes;
        }
    }
}

internal static class StrictJson
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static JsonDocument Parse(ReadOnlyMemory<byte> bytes)
    {
        // Explicit strict UTF-8 validation avoids replacement characters.
        _ = Utf8.GetCharCount(bytes.Span);
        return JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 20 });
    }

    internal static bool HasUniqueKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
                if (!names.Add(property.Name) || !HasUniqueKeys(property.Value)) return false;
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray())
                if (!HasUniqueKeys(item)) return false;
        return true;
    }

    internal static bool TryString(JsonElement element, string property, out string value)
    {
        value = string.Empty;
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var item) ||
            item.ValueKind != JsonValueKind.String) return false;
        value = item.GetString()!;
        return true;
    }

    internal static bool IsValidText(string text)
    {
        if (text.Length is < 1 or > 1024 || text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) return false;
        try { _ = Utf8.GetByteCount(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }
}
