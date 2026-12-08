using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using OpsDock.ScreenView;

namespace OpsDock.App;

// The check always creates a synthetic source. No picker, no real capture, no Remote sign-in.
internal static class CompanionRelayCheck
{
    internal static async Task<int> RunAsync(string node, string script)
    {
        if (!Path.IsPathFullyQualified(node) || !Path.IsPathFullyQualified(script) ||
            !File.Exists(node) || !File.Exists(script)) return 2;
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var cancel = lifetime.Token;
        using var session = new ViewSession(TimeSpan.FromSeconds(30));
        await using var reader = await session.ConnectLocalReaderAsync(cancel);
        await using var relay = new LoopbackFrameHost(new FrameTool(reader), cancel);

        var start = new ProcessStartInfo(node)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false)
        };
        start.Environment.Remove("NODE_OPTIONS");
        start.Environment.Remove("NODE_PATH");
        start.ArgumentList.Add(script);
        start.ArgumentList.Add("--verify-inherited-grant");
        using var process = Process.Start(start) ?? throw new IOException("Unable to start companion");
        try
        {
            // The one-session secret is never an argument, environment variable, file or log entry.
            await process.StandardInput.WriteLineAsync(relay.BaseUri.AbsoluteUri.AsMemory(), cancel);
            await process.StandardInput.FlushAsync(cancel);
            if (!await Expects(process, "ready", cancel)) return 3;
            byte[] baseline = CreatePixels();
            session.Publish(64, 64, baseline);
            if (!await Read(process, "frame", cancel, 0, 0, 64, 64, "1")) return 4;
            if (!await Read(process, "unchanged", cancel)) return 5;
            byte[] changed = CreatePixels();
            for (int y = 12; y <= 20; y++)
                for (int x = 30; x <= 41; x++) changed[(y * 64 + x) * 4] = 83;
            session.Publish(64, 64, changed);
            if (!await Read(process, "frame", cancel, 30, 12, 12, 9, "2")) return 6;
            session.Stop("companion_check_stop");
            if (!await Read(process, "closed", cancel)) return 7;
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancel);
            return process.ExitCode == 0 ? 0 : 8;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static byte[] CreatePixels()
    {
        var pixels = new byte[64 * 64 * 4];
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return pixels;
    }

    private static async Task<bool> Read(Process process, string expected, CancellationToken token,
        int x = 0, int y = 0, int width = 0, int height = 0, string? version = null)
    {
        await process.StandardInput.WriteLineAsync("READ".AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
        return await Expects(process, expected, token, x, y, width, height, version);
    }

    private static async Task<bool> Expects(Process process, string expected, CancellationToken token,
        int x = 0, int y = 0, int width = 0, int height = 0, string? version = null)
    {
        string? line = await process.StandardOutput.ReadLineAsync(token);
        if (line is null || line.Length > 240) return false;
        using var data = JsonDocument.Parse(line);
        var record = data.RootElement;
        if (record.GetProperty("state").GetString() != expected) return false;
        if (expected != "frame") return record.EnumerateObject().Count() == 1;
        var baseVersion = record.GetProperty("baseVersion");
        return record.EnumerateObject().Count() == 9 &&
            (version == "1" ? baseVersion.ValueKind == JsonValueKind.Null : baseVersion.GetString() == "1") &&
            record.GetProperty("version").GetString() == version &&
            record.GetProperty("x").GetInt32() == x && record.GetProperty("y").GetInt32() == y &&
            record.GetProperty("width").GetInt32() == width && record.GetProperty("height").GetInt32() == height &&
            record.GetProperty("sourceWidth").GetInt32() == 64 && record.GetProperty("sourceHeight").GetInt32() == 64;
    }
}
