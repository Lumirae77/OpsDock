using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpsDock.ScreenView;

namespace OpsDock.App;

// The experimental adapter is opt-in and comes from a separately prepared local preview.
// This path is not a fallback to an ordinary Desktop Commander installation.
internal sealed class ScreenBridgePreview
{
    private sealed record Manifest(string Node, string Root, string NodeSha256,
        string AgentSha256, string CompanionSha256, string DeviceSha256, string EntrySha256);
    private readonly Manifest manifest;
    private ScreenBridgePreview(Manifest manifest) => this.manifest = manifest;
    private const string AgentFile = "opsdock-screen-agent.mjs";
    private const string CompanionFile = "opsdock-frame-companion.mjs";
    private static string ManifestPath => Path.Combine(AppContext.BaseDirectory, "ScreenBridge", "preview.json");
    internal static bool Offered => ConsumerBuild.Enabled
        ? File.Exists(Path.Combine(AppContext.BaseDirectory, "ScreenBridge", "bundle-inventory.json"))
        : File.Exists(ManifestPath);

    internal static ScreenBridgePreview Load()
    {
        if (ConsumerBuild.Enabled) return LoadPortable();
        var path = ManifestPath;
        using var file = File.OpenRead(path);
        if (file.Length is < 2 or > 8192) throw new InvalidDataException("Invalid bridge manifest");
        var m = JsonSerializer.Deserialize<Manifest>(file) ?? throw new InvalidDataException("Invalid bridge manifest");
        if (!Path.IsPathFullyQualified(m.Node) || !Path.IsPathFullyQualified(m.Root) ||
            !string.Equals(Path.GetFileName(m.Node), "node.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid bridge location");
        Check(m.Node, m.NodeSha256);
        Check(Path.Combine(m.Root, AgentFile), m.AgentSha256);
        Check(Path.Combine(m.Root, CompanionFile), m.CompanionSha256);
        Check(Path.Combine(m.Root, "dist", "remote-device", "device.js"), m.DeviceSha256);
        Check(Path.Combine(m.Root, "dist", "index.js"), m.EntrySha256);
        return new ScreenBridgePreview(m);
    }

    private sealed record PortableFile(string Path, string Sha256, long Bytes);

    private static ScreenBridgePreview LoadPortable()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "ScreenBridge");
        var index = Path.Combine(root, "bundle-inventory.json");
        var pinned = typeof(ScreenBridgePreview).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "OpsDockBridgeInventorySha256")?.Value;
        if (pinned is not { Length: 64 }) throw new InvalidDataException("Missing bridge inventory checksum");
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(index) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Bridge files must not be links");
        byte[] manifestBytes;
        using (var stream = File.OpenRead(index))
        {
            if (stream.Length is < 2 or > 6_000_000) throw new InvalidDataException("Invalid bridge inventory");
            manifestBytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(manifestBytes);
        }
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(manifestBytes)), pinned, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Bridge inventory was modified");

        var manifest = JsonSerializer.Deserialize<PortableFile[]>(manifestBytes) ??
            throw new InvalidDataException("Invalid bridge inventory");
        var expected = new Dictionary<string, PortableFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest)
        {
            if (string.IsNullOrEmpty(item.Path) || item.Path.Contains('\\') || item.Path.Contains(':') ||
                item.Path.Split('/').Any(piece => piece is "" or "." or ".." || piece.EndsWith('.') || piece.EndsWith(' ')) ||
                !expected.TryAdd(item.Path, item))
                throw new InvalidDataException("Invalid bridge inventory path");
        }
        // The build inventories every file. At runtime, check the pinned inventory and
        // the code enforcing authorization before starting a show. Do not block each
        // window selection on walking and hashing the entire npm dependency tree.
        string[] guarded = [AgentFile, CompanionFile, "package.json", "package-lock.json",
            "dist/index.js", "dist/remote-device/device.js", "dist/remote-device/opsdock-frame-ipc.js",
            "dist/remote-device/opsdock-image-probe.js", "dist/utils/result-audit.js"];
        foreach (var name in guarded)
        {
            if (!expected.TryGetValue(name, out var item)) throw new InvalidDataException("Incomplete bridge installation");
            var entry = root;
            foreach (var part in name.Split('/'))
            {
                entry = Path.Combine(entry, part);
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Bridge files must not be links");
            }
            if (new FileInfo(entry).Length != item.Bytes) throw new InvalidDataException("Unexpected bridge file size");
            Check(entry, item.Sha256);
        }

        var node = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
        if (!File.Exists(node) || (File.GetAttributes(node) & FileAttributes.ReparsePoint) != 0)
            throw new FileNotFoundException("Node.js is not installed in Program Files");
        return new ScreenBridgePreview(new Manifest(node, root, pinned, pinned, pinned, pinned, pinned));
    }

    private static void Check(string path, string expected)
    {
        if (expected is not { Length: 64 } || !expected.All(Uri.IsHexDigit))
            throw new InvalidDataException("Missing bridge checksum");
        using var file = File.OpenRead(path);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(file)), expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Bridge checksum mismatch");
    }

    internal async Task<Process> LaunchAsync(LoopbackFrameHost host, bool verifyOnly, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var startup = new ProcessStartInfo(manifest.Node)
        {
            WorkingDirectory = manifest.Root,
            UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = verifyOnly,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        if (startup.RedirectStandardOutput) startup.StandardOutputEncoding = Encoding.UTF8;
        if (startup.RedirectStandardError) startup.StandardErrorEncoding = Encoding.UTF8;
        startup.Environment.Remove("NODE_OPTIONS");
        startup.Environment.Remove("NODE_PATH");
        startup.ArgumentList.Add(Path.Combine(manifest.Root, AgentFile));
        startup.ArgumentList.Add(verifyOnly ? "--verify-private-grant" : "--opsdock-preview-share");
        var process = Process.Start(startup) ?? throw new IOException("Unable to start bridge");
        try
        {
            await process.StandardInput.WriteAsync((host.BaseUri.AbsoluteUri + "\n").AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
            process.StandardInput.Close();
            return process;
        }
        catch
        {
            Terminate(process);
            process.Dispose();
            throw;
        }
    }

    internal static void Terminate(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    internal static async Task<int> VerifyAsync()
    {
        using var clock = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var session = new ViewSession(TimeSpan.FromSeconds(18));
        byte[] source = new byte[16 * 16 * 4];
        for (int i = 3; i < source.Length; i += 4) source[i] = 255;
        session.Publish(16, 16, source);
        await using var reader = await session.ConnectLocalReaderAsync(clock.Token);
        await using var relay = new LoopbackFrameHost(new FrameTool(reader), clock.Token);
        using var process = await Load().LaunchAsync(relay, verifyOnly: true, clock.Token);
        try { await process.WaitForExitAsync(clock.Token); return process.ExitCode; }
        finally { Terminate(process); }
    }

    private static readonly SemaphoreSlim ShareGate = new(1, 1);
    private static readonly object ProcessGate = new();
    private static Process? sharedProcess;
    private static Manifest? sharedManifest;
    private static bool exiting, verificationVisible;
    private static ScreenBridgeConsoleStatus console = new(ScreenBridgeConsolePhase.Idle, [], 0);

    internal static ScreenBridgeConsoleStatus GetConsoleStatus()
    {
        lock (ProcessGate) return console;
    }

    private static void PublishConsole(ScreenBridgeConsolePhase phase, string line)
    {
        if (console.Phase == phase && console.Lines.LastOrDefault() == line) return;
        console = new(phase, Array.AsReadOnly(console.Lines.TakeLast(15).Append(line).ToArray()), console.Revision + 1,
            phase == ScreenBridgeConsolePhase.AwaitingBrowser ? console.VerificationCode : null);
    }

    private static void ObserveConsole(Process process)
    {
        process.Exited += (_, _) =>
        {
            lock (ProcessGate)
                if (ReferenceEquals(sharedProcess, process))
                    PublishConsole(ScreenBridgeConsolePhase.Exited, "Screen connection closed.");
        };
        process.EnableRaisingEvents = true;
        var stdout = process.StandardOutput;
        var stderr = process.StandardError;
        _ = Task.Run(() => ScreenBridgeConsoleOutput.DrainAsync(stdout, Accept, AcceptCode));
        _ = Task.Run(() => ScreenBridgeConsoleOutput.DrainAsync(stderr, Accept));

        void AcceptCode(string code)
        {
            lock (ProcessGate)
                if (ReferenceEquals(process, sharedProcess) && verificationVisible &&
                    console.Phase == ScreenBridgeConsolePhase.AwaitingBrowser && console.VerificationCode != code)
                    console = console with { VerificationCode = code, Revision = console.Revision + 1 };
        }

        void Accept(ScreenBridgeConsoleEvent notice)
        {
            lock (ProcessGate)
            {
                if (!ReferenceEquals(process, sharedProcess) || console.Phase == ScreenBridgeConsolePhase.Exited)
                    return;
                switch (notice)
                {
                    case ScreenBridgeConsoleEvent.AwaitingBrowser when console.Phase == ScreenBridgeConsolePhase.Starting && verificationVisible:
                        PublishConsole(ScreenBridgeConsolePhase.AwaitingBrowser, "Confirm the screen connection in your browser.");
                        break;
                    case ScreenBridgeConsoleEvent.BrowserOpenFailed when console.Phase == ScreenBridgeConsolePhase.AwaitingBrowser:
                        PublishConsole(console.Phase, "The browser did not open automatically.");
                        break;
                    case ScreenBridgeConsoleEvent.Verified when console.Phase != ScreenBridgeConsolePhase.Ready:
                        PublishConsole(ScreenBridgeConsolePhase.Starting, "Verification complete; connecting.");
                        break;
                    case ScreenBridgeConsoleEvent.Ready when console.Phase != ScreenBridgeConsolePhase.Ready:
                        PublishConsole(ScreenBridgeConsolePhase.Ready, "Screen connection ready.");
                        break;
                }
            }
        }
    }

    private Process StartPersistent(string arg, bool diagnostic)
    {
        bool hidden = !diagnostic && ConsumerBuild.Enabled;
        var startup = new ProcessStartInfo(manifest.Node)
        {
            WorkingDirectory = manifest.Root,
            UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = diagnostic || hidden,
            RedirectStandardOutput = diagnostic || hidden, RedirectStandardError = hidden,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        if (startup.RedirectStandardOutput) startup.StandardOutputEncoding = Encoding.UTF8;
        if (startup.RedirectStandardError) startup.StandardErrorEncoding = Encoding.UTF8;
        startup.Environment.Remove("NODE_OPTIONS");
        startup.Environment.Remove("NODE_PATH");
        startup.ArgumentList.Add(Path.Combine(manifest.Root, AgentFile));
        startup.ArgumentList.Add(arg);
        return Process.Start(startup) ?? throw new IOException("Unable to start bridge");
    }

    private Process GetOrStartPersistent(out bool reused)
    {
        lock (ProcessGate)
        {
            if (exiting) throw new OperationCanceledException();
            if (sharedProcess is { HasExited: false } live)
            {
                if (sharedManifest != manifest) throw new InvalidDataException("Restart preview to change the bridge");
                verificationVisible = true;
                reused = true;
                return live;
            }
            sharedProcess?.Dispose();
            sharedProcess = StartPersistent("--opsdock-preview-persistent", diagnostic: false);
            sharedManifest = manifest;
            console = new(ScreenBridgeConsolePhase.Starting, Array.AsReadOnly(new[] { "Starting screen connection." }), console.Revision + 1);
            verificationVisible = true;
            if (ConsumerBuild.Enabled) ObserveConsole(sharedProcess);
            reused = false;
            return sharedProcess;
        }
    }

    internal static void ShutdownPersistent()
    {
        lock (ProcessGate)
        {
            exiting = true;
            verificationVisible = false;
            if (sharedProcess is not { } process) return;
            try { process.StandardInput.Close(); } catch (IOException) { }
            Terminate(process);
            sharedProcess = null;
            sharedManifest = null;
            PublishConsole(ScreenBridgeConsolePhase.Exited, "Screen connection closed.");
        }
    }

    private static async Task SendAsync(Process process, string command, CancellationToken token)
    {
        await process.StandardInput.WriteAsync((command + "\n").AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
    }

    internal static async Task<int> VerifyReuseAsync()
    {
        using var clock = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = clock.Token;
        var binding = Load();
        using var process = binding.StartPersistent("--verify-persistent-grant", diagnostic: true);
        try
        {
            for (int pass = 0; pass <= 1; pass++)
            {
                using var session = new ViewSession(TimeSpan.FromSeconds(16));
                int width = 16 + pass * 8;
                var pixels = new byte[width * 16 * 4];
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                session.Publish(width, 16, pixels);
                await using var reader = await session.ConnectLocalReaderAsync(token);
                await using var relay = new LoopbackFrameHost(new FrameTool(reader), token);
                await SendAsync(process, "ATTACH " + relay.BaseUri.AbsoluteUri, token);
                if (!await VerifyState(process, "attached", token)) return 4;
                await SendAsync(process, "READ", token);
                if (!await VerifyState(process, "frame", token, width)) return 5;
                session.Stop("verify_reuse_stop");
                await SendAsync(process, "DETACH", token);
                if (!await VerifyState(process, "detached", token)) return 6;
                await SendAsync(process, "READ", token);
                if (!await VerifyState(process, "idle", token)) return 7;
            }
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            return process.ExitCode;
        }
        finally { Terminate(process); }
    }

    private static async Task<bool> VerifyState(Process process, string expected, CancellationToken token, int? width = null)
    {
        string? text = await process.StandardOutput.ReadLineAsync(token);
        if (text is null || text.Length > 240) return false;
        using var json = JsonDocument.Parse(text);
        var record = json.RootElement;
        if (record.GetProperty("state").GetString() != expected) return false;
        return width is null ? record.EnumerateObject().Count() == 1
            : record.GetProperty("width").GetInt32() == width && record.GetProperty("version").GetString() == "1";
    }

    internal async Task RunShareAsync(ViewSession selected, CancellationToken allowed, Action<bool> started, Action<long>? fullFrameDelivered = null,
        Func<long, CancellationToken, FrameToolResult>? videoResponse = null, Func<CancellationToken, Task>? refreshOverview = null)
    {
        await ShareGate.WaitAsync(allowed);
        Process? process = null;
        try
        {
            await using var reader = await selected.ConnectLocalReaderAsync(allowed);
            await using var relay = new LoopbackFrameHost(new FrameTool(reader), allowed, () =>
            {
                lock (ProcessGate)
                {
                    if (!allowed.IsCancellationRequested && verificationVisible && process is { HasExited: false } &&
                        ReferenceEquals(sharedProcess, process) && console.Phase != ScreenBridgeConsolePhase.Ready)
                        PublishConsole(ScreenBridgeConsolePhase.Ready, "Screen connection ready.");
                }
            }, fullFrameDelivered, videoResponse, refreshOverview);
            process = GetOrStartPersistent(out bool reused);
            await SendAsync(process, "ATTACH " + relay.BaseUri.AbsoluteUri, allowed);
            started(reused);
            await process.WaitForExitAsync(allowed);
            if (!allowed.IsCancellationRequested && process.ExitCode != 0)
                throw new IOException("Bridge exited before the session ended");
        }
        finally
        {
            lock (ProcessGate)
            {
                if (process is not null && ReferenceEquals(process, sharedProcess))
                {
                    verificationVisible = false;
                    if (console.VerificationCode is not null)
                        console = console with { VerificationCode = null, Revision = console.Revision + 1 };
                    if (console.Phase == ScreenBridgeConsolePhase.AwaitingBrowser)
                        Terminate(process); // No pending screen sign-in left after the user stops.
                }
            }
            // HTTP/pipe authorization is already revoked before releasing the seat.
            // Best-effort notification makes the still-connected bridge answer idle immediately.
            if (process is { HasExited: false })
            {
                try
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await SendAsync(process, "DETACH", deadline.Token);
                }
                catch { Terminate(process); }
            }
            ShareGate.Release();
        }
    }
}
