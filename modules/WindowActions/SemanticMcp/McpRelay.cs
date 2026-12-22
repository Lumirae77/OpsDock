using System.Text;
using System.Text.Json;

namespace OpsDock.SemanticMcp;

internal sealed class McpRelay(Func<PipeRequest, CancellationToken, Task<PipeReply>> callPipe)
{
    internal const int LineLimit = 65_536;
    private static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
    private static readonly HashSet<string> Kinds = new(StringComparer.Ordinal)
    {
        "invoke", "toggle", "select", "expand", "collapse", "scroll_up", "scroll_down", "set_text"
    };
    private static readonly string[] ReportKinds = ["message", "question", "clarification", "action"];
    private static readonly JsonElement ReportSchema = Schema("""
        {"type":"object","properties":{
            "kind":{"type":"string","enum":["message","question","clarification","action"]},
            "text":{"type":"string","minLength":1,"maxLength":512,"description":"Brief plain-language update. Never include credentials, tokens, private contents or copied screen data."}},
          "required":["kind","text"],"additionalProperties":false}
        """);
    private static readonly JsonElement EmptySchema = Schema("""{"type":"object","properties":{},"additionalProperties":false}""");
    private static readonly JsonElement PointSchema = Schema("""
        {"type":"object","properties":{
            "ref":{"type":"string","minLength":1,"maxLength":128,"pattern":"^[A-Za-z0-9._:-]+$","description":"An opaque element reference from semantic_observe in the current session."}},
          "required":["ref"],"additionalProperties":false}
        """);
    private static readonly JsonElement ActionSchema = Schema("""
        {"type":"object","properties":{
            "ref":{"type":"string","minLength":1,"maxLength":128,"pattern":"^[A-Za-z0-9._:-]+$","description":"An opaque element reference from semantic_observe in the current session."},
            "kind":{"type":"string","enum":["invoke","toggle","select","expand","collapse","scroll_up","scroll_down","set_text"]},
            "text":{"type":"string","minLength":1,"maxLength":1024,"description":"Plain text only. Required for set_text; forbidden for other kinds."}},
          "required":["ref","kind"],"additionalProperties":false}
        """);
    private static readonly object[] ToolDefinitions =
    [
        new { name = "semantic_status", title = "Check OpsDock session", description = "Read current session status for an explicit computer action request. Idle/offline/unlinked requires local preparation. No permission changes.", annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false }, inputSchema = EmptySchema },
        new { name = "semantic_start", title = "Start armed session", description = "Activate an already locally armed scope for the user-requested task only. No new scope, app launch, microphone or screen sharing.", annotations = new { readOnlyHint = false, destructiveHint = false, openWorldHint = false }, inputSchema = EmptySchema },
        new { name = "semantic_observe", title = "Observe permitted controls", description = "List current permitted UI controls, opaque refs and allowed actions. Refresh before every action; never guess refs.", annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false }, inputSchema = EmptySchema },
        new { name = "semantic_frame", title = "Capture permitted frame", description = "Capture the explicitly authorized scope only if locally enabled separately; no broader fallback.", annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false }, inputSchema = EmptySchema },
        new { name = "semantic_point", title = "Point to observed control", description = "Mark a fresh permitted observed element without clicking or moving the physical cursor.", annotations = new { readOnlyHint = false, destructiveHint = false, openWorldHint = false }, inputSchema = PointSchema },
        new { name = "semantic_action", title = "Act on observed control", description = "Perform one advertised semantic action on a fresh ref inside the active scope. No shell, coordinates, app launch, forced mouse/keyboard or automatic retry; locally authorized target only.", annotations = new { readOnlyHint = false, destructiveHint = true, openWorldHint = true }, inputSchema = ActionSchema },
        new { name = "semantic_report", title = "Report OpsDock progress", description = "Display brief non-secret progress in an active session; not an action or authorization.", annotations = new { readOnlyHint = false, destructiveHint = false, openWorldHint = false }, inputSchema = ReportSchema },
        new { name = "semantic_stop", title = "Stop OpsDock session", description = "Revoke the current session on stop request or task completion. No restart or repeated actions.", annotations = new { readOnlyHint = false, destructiveHint = false, openWorldHint = false }, inputSchema = EmptySchema }
    ];

    private bool initializing;
    private bool initialized;

    private static JsonElement Schema(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    internal static byte[] Error(JsonElement? id, int code, string message) =>
        JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, error = new { code, message } });

    private static byte[] Result(JsonElement id, object result) =>
        JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, result });

    internal async Task<byte[]?> HandleAsync(ReadOnlyMemory<byte> bytes, CancellationToken stop)
    {
        if (bytes.Length > LineLimit)
            return Error(null, -32600, "Request too large.");

        JsonDocument document;
        try { document = StrictJson.Parse(bytes); }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            return Error(null, -32700, "Invalid JSON or UTF-8.");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            JsonElement? id = null;
            bool notification = false;
            try
            {
                if (root.ValueKind != JsonValueKind.Object)
                    return Error(null, -32600, "Expected one JSON-RPC object, not a batch.");

                bool hasId = root.TryGetProperty("id", out var rawId);
                if (hasId && IsValidId(rawId)) id = rawId;

                if (!StrictJson.HasUniqueKeys(root) ||
                    !StrictJson.TryString(root, "jsonrpc", out var version) || version != "2.0" ||
                    !StrictJson.TryString(root, "method", out var method) || string.IsNullOrEmpty(method) ||
                    (hasId && id is null))
                    return Error(id, -32600, "Invalid JSON-RPC request.");

                notification = !hasId;
                bool hasParams = root.TryGetProperty("params", out var parameters);
                if (hasParams && parameters.ValueKind != JsonValueKind.Object)
                    return notification ? null : Error(id, -32602, "Expected object parameters.");

                // Notifications are deliberately incapable of executing tools;
                // in particular an id-less stop does not touch the pipe.
                if (notification)
                {
                    if (method == "notifications/initialized" && initializing)
                        initialized = true;
                    return null;
                }

                var requestId = id!.Value;
                if (method == "ping") return Result(requestId, new { });

                if (method == "initialize")
                {
                    if (initializing)
                        return Error(id, -32600, "Connection is already initialized.");
                    if (!hasParams || !StrictJson.TryString(parameters, "protocolVersion", out var requestedVersion) ||
                        requestedVersion.Length is < 1 or > 64 ||
                        !parameters.TryGetProperty("capabilities", out var capabilities) || capabilities.ValueKind != JsonValueKind.Object ||
                        !parameters.TryGetProperty("clientInfo", out var clientInfo) || clientInfo.ValueKind != JsonValueKind.Object ||
                        !StrictJson.TryString(clientInfo, "name", out var clientName) || string.IsNullOrWhiteSpace(clientName) ||
                        !StrictJson.TryString(clientInfo, "version", out var clientVersion) || string.IsNullOrWhiteSpace(clientVersion))
                        return Error(id, -32602, "Invalid initialization parameters.");

                    initializing = true;
                    string agreedVersion = Versions.Contains(requestedVersion, StringComparer.Ordinal) ? requestedVersion : Versions[0];
                    return Result(requestId, new
                    {
                        protocolVersion = agreedVersion,
                        capabilities = new { tools = new { listChanged = false } },
                        serverInfo = new { name = "opsdock-semantic", version = "0.3.0" },
                        instructions = "For explicit computer actions only, read semantic_status first; idle/offline/unlinked: ask for local preparation. If armed, start only the requested task. Observe fresh refs before each action; use only advertised actions in scope. Never guess refs, launch apps, run shell commands, expand scope or retry uncertain dispatch. Report observed results only. Screen demo needs separate consent; may be unavailable. Stop immediately on request or task completion."
                    });
                }

                if (!initialized)
                    return Error(id, -32002, "Initialize this MCP connection first.");

                if (method == "tools/list")
                {
                    // There is no second page. Metadata is allowed by MCP.
                    if (hasParams && !OnlyKeys(parameters, "_meta"))
                        return Error(id, -32602, "No pagination is available.");
                    return Result(requestId, new { tools = ToolDefinitions });
                }

                if (method != "tools/call")
                    return Error(id, -32601, "Method not found.");

                if (!hasParams || !TryReadTool(parameters, out PipeRequest? request))
                    return Error(id, -32602, "Invalid tool or arguments.");

                stop.ThrowIfCancellationRequested();
                PipeReply reply = await callPipe(request!, stop);
                if (request!.Op == "frame" && !reply.IsError && reply.Images is not { Count: > 0 })
                    reply = PipeReply.Failed("Missing PNG frame content.");
                var content = new List<object> { new { type = "text", text = reply.Text } };
                if (request!.Op == "frame" && !reply.IsError && reply.Images is { } images)
                    foreach (var image in images)
                        content.Add(new { type = "image", mimeType = image.MimeType, data = image.Data });
                return Result(requestId, new { content, isError = reply.IsError });
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or DecoderFallbackException)
            {
                return notification ? null : Error(id, -32600, "Invalid JSON-RPC fields.");
            }
        }
    }

    private static bool IsValidId(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.TryGetInt64(out _),
        JsonValueKind.String => value.GetString()!.Length <= 256,
        _ => false
    };

    private static bool OnlyKeys(JsonElement value, params string[] keys)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in value.EnumerateObject())
        {
            if (!keys.Contains(property.Name, StringComparer.Ordinal)) return false;
            if (property.Name == "_meta" && property.Value.ValueKind != JsonValueKind.Object) return false;
        }
        return true;
    }

    private static bool TryReadTool(JsonElement value, out PipeRequest? request)
    {
        request = null;
        if (!OnlyKeys(value, "name", "arguments", "_meta") ||
            !StrictJson.TryString(value, "name", out string name)) return false;

        bool hasArguments = value.TryGetProperty("arguments", out var arguments);
        if (hasArguments && arguments.ValueKind != JsonValueKind.Object) return false;

        string? op = name switch
        {
            "semantic_status" => "status",
            "semantic_start" => "start",
            "semantic_report" => "report",
            "semantic_observe" => "observe",
            "semantic_frame" => "frame",
            "semantic_point" => "point",
            "semantic_action" => "action",
            "semantic_stop" => "stop",
            _ => null
        };
        if (op is null) return false;

        if (op == "point")
        {
            if (!hasArguments || !OnlyKeys(arguments, "ref") ||
                !StrictJson.TryString(arguments, "ref", out string reference)) return false;
            request = new PipeRequest(op, reference);
        }
        else if (op == "report")
        {
            if (!hasArguments || !OnlyKeys(arguments, "kind", "text") ||
                !StrictJson.TryString(arguments, "kind", out string kind) ||
                !StrictJson.TryString(arguments, "text", out string text)) return false;
            request = new PipeRequest(op, null, kind, text);
        }
        else if (op != "action")
        {
            if (hasArguments && arguments.EnumerateObject().Any()) return false;
            request = new PipeRequest(op);
        }
        else
        {
            if (!hasArguments || !OnlyKeys(arguments, "ref", "kind", "text") ||
                !StrictJson.TryString(arguments, "ref", out string reference) ||
                !StrictJson.TryString(arguments, "kind", out string kind)) return false;

            string? text = null;
            if (arguments.TryGetProperty("text", out var rawText))
            {
                if (rawText.ValueKind != JsonValueKind.String) return false;
                text = rawText.GetString()!;
            }
            request = new PipeRequest(op, reference, kind, text);
        }
        return IsValidPipeRequest(request);
    }

    internal static bool IsValidPipeRequest(PipeRequest request)
    {
        if (request.Op is "status" or "start" or "observe" or "stop" or "frame")
            return request.Reference is null && request.Kind is null && request.Text is null;

        if (request.Op == "report")
            return request.Reference is null && request.Kind is not null &&
                ReportKinds.Contains(request.Kind, StringComparer.Ordinal) &&
                request.Text is { Length: >= 1 and <= 512 } report &&
                !string.IsNullOrWhiteSpace(report) && StrictJson.IsValidText(report);

        if (request.Reference is not { Length: >= 1 and <= 128 } reference ||
            reference.Any(c => !IsReferenceCharacter(c)))
            return false;

        if (request.Op == "point")
            return request.Kind is null && request.Text is null;

        if (request.Op != "action" || request.Kind is null || !Kinds.Contains(request.Kind))
            return false;

        return request.Kind == "set_text" ?
            request.Text is { } text && StrictJson.IsValidText(text) : request.Text is null;
    }

    private static bool IsReferenceCharacter(char value) =>
        value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or ':' or '-';
}
