using System.Text;
using System.Text.Json;

namespace OpsDock.SemanticMcp;

internal sealed class McpRelay(Func<PipeRequest, CancellationToken, Task<PipeReply>> callPipe, Action? onInitialized = null)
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
    private static readonly JsonElement OpenUrlSchema=Schema("""{"type":"object","properties":{"url":{"type":"string","enum":["https://www.youtube.com/","https://music.yandex.ru/"]}},"required":["url"],"additionalProperties":false}""");
    private static readonly JsonElement OpenAppSchema=Schema("""{"type":"object","properties":{"app_id":{"type":"string","pattern":"^[a-f0-9]{64}$","minLength":64,"maxLength":64}},"required":["app_id"],"additionalProperties":false}""");
    private static bool ValidAppId(string? x)=>x is {Length:64}&&x.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9');
    private static bool ValidUrl(string? url)=>url is "https://www.youtube.com/" or "https://music.yandex.ru/";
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
    private static readonly JsonElement EmptyEditorSchema = Schema("""
        {"type":"object","properties":{
            "ref":{"type":"string","minLength":1,"maxLength":128,"pattern":"^[A-Za-z0-9._:-]+$","description":"An opaque current Document reference advertising write_empty_editor."},
            "text":{"type":"string","minLength":1,"maxLength":4096,"description":"Plain code or text; LF/CRLF and tabs allowed. No execution. Empty selected editor only; byte limits also apply."}},
          "required":["ref","text"],"additionalProperties":false}
        """);
    private static readonly object[] ToolDefinitions =
    [
        new { name = "semantic_status", description = "Read the local OpsDock session state, including armed or active. Does not grant access.", inputSchema = EmptySchema },
        new { name = "semantic_start", description = "Activate ONLY an already locally armed ChatGPT MCP session when the user requested control. Cannot choose or expand scope, start microphone or enable screen sharing. If not armed, ask the user to arm locally.", inputSchema = EmptySchema },
        new { name = "semantic_observe", description = "List permitted elements in the active, explicitly selected scope. Returns opaque, session-scoped element references. Refresh before every action.", inputSchema = EmptySchema },
        new { name = "semantic_frame", description = "Capture the currently explicitly authorized scope once, only when separate screen sharing is enabled locally: one or multiple selected windows independently, or selected physical monitor(s). Returns PNG MCP image content, never a broader desktop fallback.", inputSchema = EmptySchema },
        new { name = "semantic_point", description = "Request a visual guide marker for a permitted current element reference, without clicking, moving the physical cursor or granting control.", inputSchema = PointSchema },
        new { name = "semantic_action", description = "Request one semantic action on a current element reference. OpsDock locally checks permissions, target identity and whether confirmation is required. No forced physical mouse or keyboard fallback.", inputSchema = ActionSchema },
        new { name = "semantic_write_empty_editor", description = "When asked to write code or multiline text into the exact selected EMPTY editor, use a current write_empty_editor reference. No overwrite, shell execution, save, clipboard or keyboard injection. If nonempty or not verified, do not retry automatically.", inputSchema = EmptyEditorSchema },
        new { name = "semantic_report", description = "Display a brief non-executing message, question, clarification or planned action in the local OpsDock overlay. Only active sessions. Never include credentials, private copied data, secrets or invented results. This does not execute any operation.", inputSchema = ReportSchema },
        new { name = "semantic_open_app", description = "Open only the locally selected app once after semantic_start. Use app_id from semantic_status, no arguments or path. Does not grant control or prove UI opened. Never retry.", inputSchema = OpenAppSchema },
        new { name = "semantic_open_url", description = "Open the exact locally selected website ONCE, only in an explicitly armed launch-only session after semantic_start. No windows, screenshots or shell commands. OS launch accepted does not prove page loaded. Never retry automatically.", inputSchema = OpenUrlSchema },
        new { name = "semantic_stop", description = "Request session revocation in OpsDock. Does not resume or repeat actions.", inputSchema = EmptySchema }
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
                    if (method == "notifications/initialized" && initializing && !initialized)
                    { initialized = true; onInitialized?.Invoke(); }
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
                        instructions = "The connection identity is persistent but not a grant. Read semantic_status first. If app_offline, ask the user to start the matching profile. If the user requested control and a local ChatGPT MCP session is armed, call semantic_start; never broaden or authorize scope yourself. Report a brief non-secret planned action, observe again before each semantic_action; acknowledge real results only. For requested code and a current Document advertising write_empty_editor use semantic_write_empty_editor, only if empty and no execution/save. For a locally armed launch-only session use semantic_open_url once with the exact selected address; it cannot grant window access. An accepted launch is not a loaded page. For an app-launch-only grant, use semantic_open_app once with the exact app_id from status; never guess names or IDs, no new window control. Screen sharing is separately enabled locally. Stop revokes the session; never retry automatically."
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
            "semantic_action" => "action", "semantic_write_empty_editor" => "write_empty_editor",
            "semantic_stop" => "stop", "semantic_open_url" => "open_url", "semantic_open_app" => "open_app",
            _ => null
        };
        if (op is null) return false;

        if(op=="open_app")
        {
            if(!hasArguments||!OnlyKeys(arguments,"app_id")||!StrictJson.TryString(arguments,"app_id",out string id)||!ValidAppId(id))return false;
            request=new PipeRequest(op,AppId:id);
        }
        else if(op=="open_url")
        {
            if(!hasArguments||!OnlyKeys(arguments,"url")||!StrictJson.TryString(arguments,"url",out string url)||!ValidUrl(url))return false;
            request=new PipeRequest(op,Url:url);
        }
        else if (op == "point")
        {
            if (!hasArguments || !OnlyKeys(arguments, "ref") ||
                !StrictJson.TryString(arguments, "ref", out string reference)) return false;
            request = new PipeRequest(op, reference);
        }
        else if (op == OpsDock.App.MultilineTextPolicy.Kind)
        {
            if (!hasArguments || !OnlyKeys(arguments, "ref", "text") ||
                !StrictJson.TryString(arguments, "ref", out string reference) ||
                !StrictJson.TryString(arguments, "text", out string text)) return false;
            request = new PipeRequest("action", reference, OpsDock.App.MultilineTextPolicy.Kind, text);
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
            if (kind == OpsDock.App.MultilineTextPolicy.Kind) return false;
            request = new PipeRequest(op, reference, kind, text);
        }
        return IsValidPipeRequest(request);
    }

    internal static bool IsValidPipeRequest(PipeRequest request)
    {
        if(request.Op=="open_app")return request.Reference is null&&request.Kind is null&&request.Text is null&&request.Url is null&&ValidAppId(request.AppId);
        if(request.AppId is not null)return false;
        if(request.Op=="open_url")return request.Reference is null&&request.Kind is null&&request.Text is null&&ValidUrl(request.Url);
        if(request.Url is not null)return false;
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

        if (request.Op == "action" && request.Kind == OpsDock.App.MultilineTextPolicy.Kind)
            return OpsDock.App.MultilineTextPolicy.IsValid(request.Text) &&
                JsonSerializer.SerializeToUtf8Bytes(request).Length <= OpsDock.App.MultilineTextPolicy.MaxWire;
        if (request.Op != "action" || request.Kind is null || !Kinds.Contains(request.Kind))
            return false;

        return request.Kind == "set_text" ?
            request.Text is { } text && StrictJson.IsValidText(text) : request.Text is null;
    }

    private static bool IsReferenceCharacter(char value) =>
        value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or ':' or '-';
}
