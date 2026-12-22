using System.Text.Json;
namespace OpsDock.LaunchOnly;

// Adapter fixture for an already authenticated local/remote caller. No external listener, session minting, or ordinary window access.
public sealed class LaunchToolBroker(LaunchGrant grant)
{
    public static object ToolDefinition => new
    {
        name = LaunchContract.ToolName,
        title = "Open locally approved website",
        description = "Open one exact HTTPS destination only after a separate local launch-only grant. Does not grant access to the browser or guarantee that the page loaded. No retry on uncertain delivery.",
        inputSchema = JsonSerializer.Deserialize<JsonElement>(LaunchContract.ToolSchema),
        annotations = new { readOnlyHint = false, destructiveHint = false, openWorldHint = true }
    };
    private static bool Empty(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length is < 2 or > 32) return false;
        try { using var d = JsonDocument.Parse(bytes); return d.RootElement.ValueKind == JsonValueKind.Object && !d.RootElement.EnumerateObject().Any(); }
        catch (JsonException) { return false; }
    }
    public async Task<object> CallAsync(Caller authenticatedCaller, string tool, ReadOnlyMemory<byte> args, CancellationToken stop = default)
    {
        if (tool == LaunchContract.ToolName) return await grant.OpenAsync(authenticatedCaller, args, stop).ConfigureAwait(false);
        if (!Empty(args)) return new LaunchReply(false, "invalid_arguments");
        return tool switch
        {
            "semantic_status" => grant.Status(authenticatedCaller),
            "semantic_start" => grant.Start(authenticatedCaller),
            "semantic_stop" => grant.Stop(authenticatedCaller),
            _ => new LaunchReply(false, "unsupported")
        };
    }
}
