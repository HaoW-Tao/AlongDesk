using System.Text.Json;

namespace AlongDesk;

internal sealed record McpTool(string Name, string Method, string Description, JsonElement InputSchema, object Annotations)
{
    private static object Hints(bool readOnly, bool idempotent = false) =>
        new { readOnlyHint = readOnly, destructiveHint = !readOnly, idempotentHint = idempotent, openWorldHint = true };

    public static McpTool FromComputer(ComputerTool t) =>
        new(t.Method.Replace('.', '_'), t.Method, t.Description, t.InputSchema, Hints(t.ReadOnly));

    public static McpTool Define(string name, string method, string description, string properties, string required = "",
        bool readOnly = false) => new(name, method, description,
            JsonSerializer.Deserialize<JsonElement>("{\"type\":\"object\",\"properties\":{" + properties +
                "},\"required\":[" + required + "],\"additionalProperties\":false}"),
            Hints(readOnly, readOnly));

    public void Validate(JsonElement args)
    {
        foreach (JsonElement required in InputSchema.GetProperty("required").EnumerateArray())
            if (!args.TryGetProperty(required.GetString()!, out _))
                throw new ArgumentException($"Missing {required.GetString()}.");
        JsonElement properties = InputSchema.GetProperty("properties");
        foreach (JsonProperty field in args.EnumerateObject())
        {
            if (!properties.TryGetProperty(field.Name, out JsonElement schema))
            {
                if (Method.StartsWith("computer.", StringComparison.Ordinal))
                    throw new ArgumentException($"Unknown {Name} argument: {field.Name}.");
                continue; // Existing desktop tools forward additional Worker fields.
            }
            JsonElement v = field.Value;
            bool valid = schema.GetProperty("type").GetString() switch
            {
                "boolean" => v.ValueKind is JsonValueKind.False or JsonValueKind.True,
                "object" => v.ValueKind == JsonValueKind.Object,
                "array" => v.ValueKind == JsonValueKind.Array,
                "integer" => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) &&
                    (!schema.TryGetProperty("minimum", out var min) || n >= min.GetInt32()) &&
                    (!schema.TryGetProperty("maximum", out var max) || n <= max.GetInt32()),
                "string" => v.ValueKind == JsonValueKind.String &&
                    (!schema.TryGetProperty("minLength", out var min) || v.GetString()!.Length >= min.GetInt32()) &&
                    (!schema.TryGetProperty("maxLength", out var max) || v.GetString()!.Length <= max.GetInt32()) &&
                    (!schema.TryGetProperty("enum", out var values) || values.EnumerateArray().Any(x => x.ValueEquals(v.GetString()))),
                _ => true
            };
            if (!valid) throw new ArgumentException($"Invalid {Name}.{field.Name}. Expected {schema.GetRawText()}.");
        }
        string? action = args.Text("action");
        switch (Name)
        {
            case "desktop_key" or "desktop_key_hold" when args.TryGetProperty("key", out _) == args.TryGetProperty("scanCode", out _):
                throw new ArgumentException("Specify either key or scanCode.");
            case "desktop_element_act" when action == "setValue" && !args.TryGetProperty("value", out _):
                throw new ArgumentException("setValue requires value.");
            case "desktop_recorder" when action == "export" && !args.TryGetProperty("outputPath", out _):
                throw new ArgumentException("export requires outputPath.");
            case "desktop_clipboard" when action == "set" && !args.TryGetProperty("text", out _):
                throw new ArgumentException("set requires text.");
            case "desktop_wait_window" when !args.TryGetProperty("processId", out _) && string.IsNullOrWhiteSpace(args.Text("titleContains")):
                throw new ArgumentException("Provide processId or titleContains.");
        }
    }
}

internal static class McpTools
{
    private const string Desktop = "\"desktopId\":{\"type\":\"string\"}";
    private const string Capture = Desktop + ",\"captureId\":{\"type\":\"string\"},\"keepCapture\":{\"type\":\"boolean\"}";
    private const string Transport = ",\"transport\":{\"type\":\"string\",\"enum\":[\"sendInput\",\"rdp\"]}";
    private const string XY = ",\"x\":{\"type\":\"integer\",\"minimum\":0},\"y\":{\"type\":\"integer\",\"minimum\":0}";
    private const string Filter = ",\"processId\":{\"type\":\"integer\",\"minimum\":1},\"titleContains\":{\"type\":\"string\"},\"maxResults\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":128}";

    private static readonly McpTool[] Recording =
    [
        McpTool.Define("recording_sources", "recording.sources", "List the companion desktop and visible restored windows.", "", readOnly: true),
        McpTool.Define("recording_start", "recording.start", "Start synchronized child-session screen and input recording with user authorization. Use desktop or a windowId. Independent of automation.",
            """
            "target":{"type":"string","default":"desktop"},"fps":{"type":"integer","minimum":1,"maximum":240,"default":60},
            "maxHeight":{"type":"integer","minimum":0,"multipleOf":2,"default":0},"captureCursor":{"type":"boolean","default":true},
            "outputDirectory":{"type":"string"},"note":{"type":"string"}
            """),
        McpTool.Define("recording_status", "recording.status", "Read current recording counters and the last recording summary.", "", readOnly: true),
        McpTool.Define("recording_stop", "recording.stop", "Finalize the recording, verify video and index, and return paths and counters.", "")
    ];

    public static readonly McpTool[] Semantic =
    [
        McpTool.Define("desktop_host_start", "host.start", "Ensure AlongDesk Host is running on the interactive Default Windows desktop (escaping isolated desktops like exebox-*). Optionally connects and waits until ready.",
            "\"route\":{\"type\":\"string\",\"enum\":[\"rdp\",\"full\"]},\"connect\":{\"type\":\"boolean\"},\"hidden\":{\"type\":\"boolean\"},\"viewOnly\":{\"type\":\"boolean\"},\"suppressStartup\":{\"type\":\"boolean\"},\"waitReady\":{\"type\":\"boolean\"},\"timeoutSeconds\":{\"type\":\"integer\",\"minimum\":5,\"maximum\":180}"),
        McpTool.Define("desktop_status", "session.status", "Read existing host, desktop isolation, viewer, and worker status without changing the session.", "", "", true),
        McpTool.Define("desktop_viewer", "viewer.set", "Get or update Host viewer mode (normal, pip, ghost transparent overlay), opacity, clickThrough, crop region, bounds, visibility, or manual takeover pause/resume.",
            "\"action\":{\"type\":\"string\",\"enum\":[\"get\",\"set\",\"show\",\"hide\"]},\"mode\":{\"type\":\"string\",\"enum\":[\"normal\",\"pip\",\"ghost\"]},\"visible\":{\"type\":\"boolean\"},\"relativeMouse\":{\"type\":\"boolean\"},\"topMost\":{\"type\":\"boolean\"},\"opacity\":{\"type\":\"number\",\"minimum\":0.2,\"maximum\":1},\"clickThrough\":{\"type\":\"boolean\"},\"takeover\":{\"type\":\"boolean\"},\"clearCrop\":{\"type\":\"boolean\"},\"crop\":{\"type\":\"object\"},\"bounds\":{\"type\":\"object\"}"),
        McpTool.Define("desktop_input_method", "inputMethod.set", "List, select, optionally lock (plainLayout / IME id), or clear child-session input method without altering main desktop defaults.",
            "\"action\":{\"type\":\"string\",\"enum\":[\"list\",\"set\"]},\"sessionId\":{\"type\":\"integer\",\"minimum\":1},\"id\":{\"type\":\"string\"},\"clear\":{\"type\":\"boolean\"},\"locked\":{\"type\":\"boolean\"},\"scope\":{\"type\":\"string\",\"enum\":[\"session\",\"worker\"]}", "\"sessionId\""),
        McpTool.Define("desktop_start", "worker.start", "Start one direct-pipe Worker executor in the ready Child Session.", "", ""),
        McpTool.Define("desktop_stop", "worker.stop", "Cancel Worker input and stop executor cleanly while keeping child apps and session running.", Desktop),
        McpTool.Define("desktop_pause", "worker.pause", "Pause Worker automation and release held inputs for human takeover.", Desktop),
        McpTool.Define("desktop_resume", "worker.resume", "Resume paused Worker automation.", Desktop),
        McpTool.Define("desktop_windows", "window.list", "List visible allowed application windows with window bounds and clientBounds.", Desktop + Filter, "", true),
        McpTool.Define("desktop_wait_window", "window.wait", "Wait up to 90s. Requires processId or titleContains (or both).", Desktop + Filter + ",\"timeoutSeconds\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":90}", "", true),
        McpTool.Define("desktop_select", "window.select", "Select and focus a child-session window (supports empty-foreground activation).", Desktop + ",\"windowId\":{\"type\":\"string\"}", "\"windowId\""),
        McpTool.Define("desktop_window_set", "window.set", "Move, resize, minimize, maximize, or restore the selected child window.", Desktop + ",\"state\":{\"type\":\"string\",\"enum\":[\"normal\",\"minimized\",\"maximized\"]},\"bounds\":{\"type\":\"object\"}"),
        McpTool.Define("desktop_capture", "window.capture", "Capture selected child window + related popups and return PNG + captureId + windowBounds/clientBounds. Set clientOnly=true to crop to the client area.",
            Desktop + ",\"source\":{\"type\":\"string\",\"enum\":[\"screen\",\"window\"]},\"clientOnly\":{\"type\":\"boolean\"}", ""),
        McpTool.Define("desktop_click", "input.click", "Click a point in the latest capture. Uses latest captureId automatically when omitted.",
            Capture + XY + ",\"button\":{\"type\":\"string\",\"enum\":[\"left\",\"right\",\"middle\",\"x1\",\"x2\"]},\"count\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":12},\"durationMs\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":5000}" + Transport, "\"x\",\"y\""),
        McpTool.Define("desktop_move", "input.move", "Move or hover pointer at image coordinates.",
            Capture + XY + ",\"durationMs\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":5000}" + Transport, "\"x\",\"y\""),
        McpTool.Define("desktop_drag", "input.drag", "Drag pointer between image coordinates in the selected window.",
            Capture + XY + ",\"button\":{\"type\":\"string\",\"enum\":[\"left\",\"right\",\"middle\",\"x1\",\"x2\"]},\"endX\":{\"type\":\"integer\",\"minimum\":0},\"endY\":{\"type\":\"integer\",\"minimum\":0},\"durationMs\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":5000}" + Transport, "\"x\",\"y\",\"endX\",\"endY\""),
        McpTool.Define("desktop_scroll", "input.scroll", "Scroll mouse wheel at image coordinates.",
            Capture + XY + ",\"delta\":{\"type\":\"integer\",\"minimum\":-1200,\"maximum\":1200},\"horizontal\":{\"type\":\"boolean\"},\"count\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":100}" + Transport, "\"x\",\"y\",\"delta\""),
        McpTool.Define("desktop_text", "input.type", "Type up to 4000 Unicode characters into the selected child window (captureId optional).",
            Capture + ",\"text\":{\"type\":\"string\",\"maxLength\":4000},\"intervalMs\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":1000}", "\"text\""),
        McpTool.Define("desktop_key", "input.press", "Supply key (CTRL+A, ESCAPE, RETURN, A, etc.) or scanCode with optional extended. CaptureId optional.",
            Capture + ",\"key\":{\"type\":\"string\"},\"scanCode\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":127},\"extended\":{\"type\":\"boolean\"},\"durationMs\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":5000},\"repeatCount\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":100}" + Transport, ""),
        McpTool.Define("desktop_key_hold", "input.keyDown", "Hold or release one physical key across actions. Specify key or scanCode and action=down/up.",
            Desktop + ",\"action\":{\"type\":\"string\",\"enum\":[\"down\",\"up\"]},\"key\":{\"type\":\"string\"},\"scanCode\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":127},\"extended\":{\"type\":\"boolean\"},\"repeat\":{\"type\":\"boolean\"}" + Transport, "\"action\""),
        McpTool.Define("desktop_elements", "element.list", "UIA list (default) reads 1..64 nodes. find/wait require selector, get requires elementId. Non-list actions support 1..256 nodes. Depth 0..12.",
            Desktop + """
            ,"action":{"type":"string","enum":["list","find","wait","get"],"default":"list"},
            "elementId":{"type":"string"},"selector":{"type":"object","description":"Exact UIA filters including automationId, name, controlType, className, ancestor and optional zero-based index."},
            "maxNodes":{"type":"integer","minimum":1,"maximum":256,"description":"Maximum 64 for list, 256 for find/wait/get."},
            "includeDocumentText":{"type":"boolean"},"maxDepth":{"type":"integer","minimum":0,"maximum":12},"timeoutSeconds":{"type":"integer","minimum":1,"maximum":90}
            """, "", true),
        McpTool.Define("desktop_element_act", "element.invoke", "Invoke, setValue, toggle, or select a UIA control by elementId. setValue requires value.",
            Desktop + ",\"action\":{\"type\":\"string\",\"enum\":[\"invoke\",\"setValue\",\"toggle\",\"select\"]},\"elementId\":{\"type\":\"string\"},\"value\":{\"type\":\"string\"}", "\"action\",\"elementId\""),
        McpTool.Define("desktop_clipboard", "clipboard.get", "Read or write the child-session clipboard. set requires text.",
            Desktop + ",\"action\":{\"type\":\"string\",\"enum\":[\"get\",\"set\"]},\"text\":{\"type\":\"string\"}", "\"action\""),
        McpTool.Define("desktop_launch", "process.launch", "Launch an application inside the child session with optional per-app profileName isolation.",
            Desktop + ",\"executable\":{\"type\":\"string\"},\"arguments\":{\"type\":\"string\"},\"workingDirectory\":{\"type\":\"string\"},\"profileName\":{\"type\":\"string\"},\"elevated\":{\"type\":\"boolean\"},\"allowExistingInstance\":{\"type\":\"boolean\"}", "\"executable\""),
        McpTool.Define("desktop_recorder", "recorder.status", "Control or export the Worker action flight recorder ZIP timeline. export requires outputPath.",
            Desktop + ",\"action\":{\"type\":\"string\",\"enum\":[\"status\",\"set\",\"clear\",\"export\"]},\"enabled\":{\"type\":\"boolean\"},\"capacity\":{\"type\":\"integer\",\"minimum\":8,\"maximum\":128},\"outputPath\":{\"type\":\"string\"},\"overwrite\":{\"type\":\"boolean\"}", "\"action\""),
        McpTool.Define("desktop_audio", "audio.status", "Inspect or sample silent loopback audio inside the child session (status / sample).",
            Desktop + ",\"action\":{\"type\":\"string\",\"enum\":[\"status\",\"sample\"]},\"durationMs\":{\"type\":\"integer\",\"minimum\":50,\"maximum\":5000},\"includeWavBase64\":{\"type\":\"boolean\"}", "\"action\"", true)
    ];

    public static McpTool[] SelectToolset(string mode) => mode switch
    {
        "semantic" => [.. Semantic, .. Recording],
        "computer" => [.. Semantic.Where(t => t.Name is "desktop_host_start" or "desktop_status" or "desktop_viewer" or
            "desktop_input_method" or "desktop_start" or "desktop_stop" or "desktop_windows" or "desktop_select" or "desktop_launch"),
            ComputerUseTool.Definition, .. Recording],
        "agent" => [.. ComputerTools.Catalog.Select(McpTool.FromComputer), .. Recording],
        _ => [.. Semantic, ComputerUseTool.Definition, .. Recording]
    };

    public static string Instructions(McpTool[] tools)
    {
        bool Has(string name) => tools.Any(t => t.Name == name);
        if (Has("computer_open"))
            return "Operate only the AlongDesk child session. Check computer_status, then computer_open. Use your explicit computerId on every operation. Enumerate with computer_observe, select with computer_act, then observe. Never repeat uncertain input. Query computer_status with the original operationId. End with computer_close.";
        return "Use desktop_status or desktop_host_start, then desktop_start, desktop_windows and desktop_select. " +
            (Has("desktop_elements") ? "Use desktop_elements and desktop_element_act for UIA. " : "") +
            (Has("computer") ? "Use computer for screenshots and input. " : "Use desktop_capture and desktop_click for visual input. ") +
            "Use desktop_stop to release your Worker while preserving applications.";
    }

    public static async Task<McpToolResponse> InvokeAsync(McpRuntime runtime, McpTool tool, JsonElement args,
        string defaultTransport, CancellationToken ct)
    {
        if (tool.Name == "computer")
            return await ComputerUseTool.ExecuteAsync(runtime, args, defaultTransport, ct).ConfigureAwait(false);

        switch (tool.Name)
        {
            case "desktop_host_start":
                return new McpToolResponse(await InteractiveDesktopLauncher.EnsureHostAsync(runtime.HostSessionId, args, ct).ConfigureAwait(false));
            case "desktop_status":
                return new McpToolResponse(await runtime.Client.CallHostAsync("session.status", args, ct).ConfigureAwait(false));
            case "desktop_viewer":
            {
                string action = args.TryGetProperty("action", out JsonElement a) ? a.GetString()! : "get";
                if (!args.TryGetProperty("action", out _) && args.TryGetProperty("relativeMouse", out _)) action = "set";
                string hostMethod = action switch { "get" => "viewer.get", "show" => "viewer.show", "hide" => "viewer.hide", _ => "viewer.set" };
                return new McpToolResponse(await runtime.Client.CallHostAsync(hostMethod, args, ct).ConfigureAwait(false));
            }
            case "desktop_input_method":
            {
                string action = args.TryGetProperty("action", out JsonElement a) ? a.GetString()! : "list";
                return new McpToolResponse(await runtime.Client.CallHostAsync(
                    action == "list" ? "inputMethod.list" : "inputMethod.set", args, ct).ConfigureAwait(false));
            }
            case "desktop_start":
                return new McpToolResponse(await runtime.StartWorkerAsync(ct).ConfigureAwait(false));
            case "desktop_stop":
                return new McpToolResponse(await runtime.StopWorkerAsync().ConfigureAwait(false));
            case "desktop_select":
                return await runtime.SelectWindowAsync(args.GetProperty("windowId").GetString()!, ct).ConfigureAwait(false);
            case "desktop_window_set":
            {
                runtime.ClearCapture();
                WorkerResult res = await runtime.Client.CallWorkerAsync(tool.Method, StripKeys(args, "desktopId"), ct).ConfigureAwait(false);
                if (res.Result.Field("window")?.Deserialize<WindowInfo>(Protocol.Json) is { } window)
                    runtime.UpdateSelectedWindow(window);
                return new McpToolResponse(res.Result);
            }
            case "desktop_capture":
            {
                bool clientOnly = args.TryGetProperty("clientOnly", out JsonElement co) && co.GetBoolean();
                string source = args.TryGetProperty("source", out JsonElement src) ? src.GetString()! : "screen";
                return await runtime.CaptureAsync(clientOnly, source, ct).ConfigureAwait(false);
            }
            case "desktop_key_hold":
            {
                string action = args.GetProperty("action").GetString()!;
                string workerMethod = action switch { "down" => "input.keyDown", "up" => "input.keyUp", _ => throw new ArgumentException("action must be down or up.") };
                Dictionary<string, JsonElement> fields = StripKeys(args, "action", "desktopId");
                EnsureDefaultTransport(fields, defaultTransport);
                runtime.ClearCapture();
                WorkerResult res = await runtime.Client.CallWorkerAsync(workerMethod, fields, ct).ConfigureAwait(false);
                return new McpToolResponse(res.Result);
            }
            case "desktop_elements":
            {
                string action = args.TryGetProperty("action", out JsonElement a) ? a.GetString()! : "list";
                if (action == "list" && args.TryGetProperty("maxNodes", out var nodes) && nodes.GetInt32() > 64)
                    throw new ArgumentException("maxNodes: 1..64 for list.");
                if (action is "find" or "wait" && !args.TryGetProperty("selector", out _))
                    throw new ArgumentException($"{action} requires selector.");
                if (action == "get" && !args.TryGetProperty("elementId", out _))
                    throw new ArgumentException("get requires elementId.");
                string workerMethod = action switch
                {
                    "list" => "element.list", "find" => "element.find", "wait" => "element.wait", "get" => "element.get",
                    _ => throw new ArgumentException("action must be list, find, wait, or get.")
                };
                Dictionary<string, JsonElement> fields = StripKeys(args, "action", "desktopId");
                return new McpToolResponse((await runtime.Client.CallWorkerAsync(workerMethod, fields, ct).ConfigureAwait(false)).Result);
            }
            case "desktop_element_act":
            {
                string action = args.GetProperty("action").GetString()!;
                string workerMethod = action switch
                {
                    "invoke" => "element.invoke", "setValue" => "element.setValue", "toggle" => "element.toggle", "select" => "element.select",
                    "expand" => "element.expand", "collapse" => "element.collapse",
                    _ => throw new ArgumentException("action must be invoke, setValue, toggle, select, expand, or collapse.")
                };
                Dictionary<string, JsonElement> fields = StripKeys(args, "action", "desktopId");
                runtime.ClearCapture();
                return new McpToolResponse((await runtime.Client.CallWorkerAsync(workerMethod, fields, ct).ConfigureAwait(false)).Result);
            }
            case "desktop_clipboard":
            {
                string action = args.GetProperty("action").GetString()!;
                string workerMethod = action == "set" ? "clipboard.set" : "clipboard.get";
                Dictionary<string, JsonElement> fields = StripKeys(args, "action", "desktopId");
                return new McpToolResponse((await runtime.Client.CallWorkerAsync(workerMethod, fields, ct).ConfigureAwait(false)).Result);
            }
            case "desktop_recorder":
            {
                string action = args.GetProperty("action").GetString()!;
                string workerMethod = action switch
                {
                    "status" => "recorder.status", "set" => "recorder.set", "clear" => "recorder.clear", "export" => "recorder.export",
                    _ => throw new ArgumentException("action must be status, set, clear, or export.")
                };
                Dictionary<string, JsonElement> fields = StripKeys(args, "action", "desktopId");
                return new McpToolResponse((await runtime.Client.CallWorkerAsync(workerMethod, fields, ct).ConfigureAwait(false)).Result);
            }
            case "desktop_audio":
            {
                string action = args.GetProperty("action").GetString()!;
                string workerMethod = action == "sample" ? "audio.sample" : "audio.status";
                Dictionary<string, JsonElement> fields = StripKeys(args, "action", "desktopId");
                return new McpToolResponse((await runtime.Client.CallWorkerAsync(workerMethod, fields, ct).ConfigureAwait(false)).Result);
            }
            default:
            {
                Dictionary<string, JsonElement> fields = StripKeys(args, "desktopId");
                if (tool.Method is "input.click" or "input.drag" or "input.move" or "input.scroll" && !fields.ContainsKey("captureId"))
                    fields["captureId"] = JsonSerializer.SerializeToElement(runtime.RequireCaptureId(args), Protocol.Json);
                if (tool.Method is "input.click" or "input.drag" or "input.move" or "input.scroll" or "input.press")
                    EnsureDefaultTransport(fields, defaultTransport);
                WorkerResult res = await runtime.Client.CallWorkerAsync(tool.Method, fields, ct).ConfigureAwait(false);
                if (tool.Method.StartsWith("input.", StringComparison.Ordinal) &&
                    !(fields.TryGetValue("keepCapture", out JsonElement kc) && kc.GetBoolean()))
                    runtime.ClearCapture();
                return new McpToolResponse(res.Result, res.Image);
            }
        }
    }

    private static Dictionary<string, JsonElement> StripKeys(JsonElement args, params string[] keysToRemove)
    {
        Dictionary<string, JsonElement> dict = args.Deserialize<Dictionary<string, JsonElement>>(Protocol.Json) ?? [];
        foreach (string key in keysToRemove) dict.Remove(key);
        return dict;
    }

    private static void EnsureDefaultTransport(Dictionary<string, JsonElement> fields, string defaultTransport)
    {
        if (!fields.ContainsKey("transport") && defaultTransport != "sendInput")
            fields["transport"] = JsonSerializer.SerializeToElement(defaultTransport, Protocol.Json);
    }
}
