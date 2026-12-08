using System.Text;
using System.Text.RegularExpressions;

namespace OpsDock.AgentBridge.Processes;

public enum CommanderStartupPhase { Waiting, NeedsBrowser, Ready, Exited }

public readonly record struct CommanderStartupState(CommanderStartupPhase Phase, string? PairingCode);

public sealed partial class CommanderStartupLog
{
    private const int Limit = 160 * 1024;
    private readonly string _file;
    private readonly long _offset;

    public CommanderStartupLog(string file)
    {
        _file = file;
        try { _offset = new FileInfo(file).Length; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public CommanderStartupState Read()
    {
        try
        {
            using var stream = File.Open(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long count = stream.Length - _offset;
            if (count < 1 || count > Limit) return default;
            stream.Position = _offset;
            using var reader = new StreamReader(stream, Encoding.UTF8, false);
            var buffer = new char[(int)count];
            int read = reader.ReadBlock(buffer, 0, (int)count);
            return Parse(new string(buffer, 0, read));
        }
        catch (IOException) { return default; }
        catch (UnauthorizedAccessException) { return default; }
    }

    public static CommanderStartupState Parse(string freshText)
    {
        var current = default(CommanderStartupState);
        bool inOwnLaunch = false, expectCode = false;
        foreach (var raw in freshText.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("==== [", StringComparison.Ordinal) &&
                line.EndsWith("] Remote agent launcher started ====", StringComparison.Ordinal))
            {
                inOwnLaunch = true;
                expectCode = false;
                current = default;
                continue;
            }

            if (!inOwnLaunch) continue;
            if (line.StartsWith("==== Remote launcher exited with code ", StringComparison.Ordinal))
            {
                current = new(CommanderStartupPhase.Exited, null);
                inOwnLaunch = false;
                continue;
            }

            if (ReadyMessage().IsMatch(line))
                current = new(CommanderStartupPhase.Ready, null);
            else if (line == "1. Verify this device in your browser:")
                current = new(CommanderStartupPhase.NeedsBrowser, null);
            else if (line == "2. Make sure the code matches:" && current.Phase == CommanderStartupPhase.NeedsBrowser)
                expectCode = true;
            else if (expectCode && line.Length > 0)
            {
                var code = PairingCode().IsMatch(line) ? line : null;
                if (code is not null) current = new(CommanderStartupPhase.NeedsBrowser, code);
                expectCode = false;
            }
        }
        return current;
    }

    [GeneratedRegex(@"^(?:\[\d{2}:\d{2}:\d{2}\]\s+)?(?:[\p{So}\uFE0F?]:?\s*)?(?:Desktop Commander Remote is connected|Device ready:|Device ready \(device [0-9a-fA-F-]{8,40}\))$")]
    private static partial Regex ReadyMessage();

    [GeneratedRegex(@"^[A-Z0-9]{3,5}-[A-Z0-9]{3,5}$")]
    private static partial Regex PairingCode();
}