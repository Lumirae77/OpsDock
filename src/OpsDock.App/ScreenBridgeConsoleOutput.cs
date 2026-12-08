using System.IO;
using System.Text.RegularExpressions;

namespace OpsDock.App;

internal enum ScreenBridgeConsolePhase { Idle, Starting, AwaitingBrowser, Ready, Exited }
internal sealed record ScreenBridgeConsoleStatus(
    ScreenBridgeConsolePhase Phase, IReadOnlyList<string> Lines, long Revision, string? VerificationCode = null);
internal enum ScreenBridgeConsoleEvent { Unrecognized, AwaitingBrowser, BrowserOpenFailed, Verified, Ready }

internal static partial class ScreenBridgeConsoleOutput
{
    internal static ScreenBridgeConsoleEvent Classify(string value)
    {
        if (value.Length > 512) return ScreenBridgeConsoleEvent.Unrecognized;
        var line = StripTerminal(value);
        var message = StatusPrefix().Replace(line, "", 1);
        if (line == "1. Verify this device in your browser:" || message == "Please complete authentication:")
            return ScreenBridgeConsoleEvent.AwaitingBrowser;
        if (line == "- Could not open browser automatically.")
            return ScreenBridgeConsoleEvent.BrowserOpenFailed;
        if (message == "Device verified")
            return ScreenBridgeConsoleEvent.Verified;
        return Ready().IsMatch(message) ? ScreenBridgeConsoleEvent.Ready : ScreenBridgeConsoleEvent.Unrecognized;
    }

    // Drain both redirected streams independently. Never store or display raw output (it may contain
    // sensitive URLs or account identifiers), and discard all overlong lines.
    internal static async Task DrainAsync(StreamReader stream, Action<ScreenBridgeConsoleEvent> publish,
        Action<string>? verificationCode = null)
    {
        var input = new char[512];
        var line = new char[512];
        int length = 0;
        bool overflow = false, expectVerificationCode = false;
        try
        {
            int read;
            while ((read = await stream.ReadAsync(input.AsMemory()).ConfigureAwait(false)) != 0)
            {
                for (int i = 0; i < read; ++i)
                {
                    char value = input[i];
                    if (value is '\r' or '\n') Flush();
                    else if (length < line.Length) line[length++] = value;
                    else overflow = true;
                }
                input.AsSpan(0, read).Clear();
            }
            Flush();
        }
        catch (IOException) { }
        catch (InvalidOperationException) { }
        finally
        {
            Array.Clear(input);
            Array.Clear(line);
        }

        void Flush()
        {
            if (length != 0 && !overflow)
            {
                string message = new(line, 0, length);
                var value = StripTerminal(message);
                if (value == "2. Make sure the code matches:") expectVerificationCode = true;
                else if (expectVerificationCode && value.Length != 0)
                {
                    expectVerificationCode = false;
                    if (PairingCode().IsMatch(value)) verificationCode?.Invoke(value);
                }
                var recognized = Classify(message);
                if (recognized != ScreenBridgeConsoleEvent.Unrecognized) publish(recognized);
            }
            else if (overflow) expectVerificationCode = false;
            line.AsSpan(0, length).Clear();
            length = 0;
            overflow = false;
        }
    }

    private static string StripTerminal(string value) =>
        Timestamp().Replace(EscapeSequence().Replace(value, "").Trim(), "", 1).Trim();

    [GeneratedRegex(@"^[A-Z0-9]{3,5}-[A-Z0-9]{3,5}$")]
    private static partial Regex PairingCode();

    [GeneratedRegex(@"^(?:\[\d{2}:\d{2}:\d{2}\]\s*)+")]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"\u001B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex EscapeSequence();

    [GeneratedRegex(@"^(?:[\p{So}\uFE0F?]:?\s*)+")]
    private static partial Regex StatusPrefix();

    [GeneratedRegex(@"^(?:Desktop Commander Remote is connected|Device ready:|Device ready \(device [0-9a-fA-F-]{8,40}\))$")]
    private static partial Regex Ready();
}