using System.Text.Json;

namespace AlongDesk;

// Shared with the CLI's offline computer.describe. No MCP or desktop initialization here.
internal sealed record ComputerTool(string Method, string Description, JsonElement InputSchema, bool ReadOnly = false);

internal static class ComputerTools
{
    public const string LegacyProtocol = "2025-11-25";
    public const string ModernProtocol = "2026-07-28";
    public static readonly string[] ProtocolVersions = [ModernProtocol, LegacyProtocol];

    private const string ComputerId = """
        "computerId":{"type":"string","minLength":1,"description":"Handle returned when opening this task."}
        """;
    private const string OperationId = """
        "operationId":{"type":"string","minLength":1,"maxLength":128,"description":"Caller-generated ID for one action. Reuse to query its outcome, never for a different action."}
        """;
    private const string OpenRequestId = """
        "openRequestId":{"type":"string","minLength":1,"maxLength":128,"description":"Unique ID for this open attempt. Keep for status if the call times out."}
        """;
    private const string Observation = """
        "scope":{"type":"string","enum":["windows","selected","desktop"],"default":"selected","description":"desktop observes the full child desktop (taskbar, tray, popups, multi-window); selected observes the window chosen by window.select; windows lists top-level windows."},
        "processId":{"type":"integer","minimum":1},"titleContains":{"type":"string"},"maxResults":{"type":"integer","minimum":1,"maximum":128},
        "mode":{"type":"string","enum":["auto","tree","image","both"],"default":"auto"},
        "includeDocumentText":{"type":"boolean","default":false,"description":"For a selected UIA list, return up to 4096 characters of focused document text alongside the focus and selection summary."},
        "filter":{"type":"string","enum":["interactive","all"],"description":"UIA list filter: interactive prunes empty layout wrappers; all keeps raw containers."},
        "selector":{"type":"object","description":"Exact UIA filters: automationId, name, controlType (integer), className, ancestor and optional zero-based index."},
        "maxNodes":{"type":"integer","minimum":1,"maximum":256,"description":"Up to 128 for an interactive list (64 for raw list) or 256 for a selector search."},
        "maxDepth":{"type":"integer","minimum":0,"maximum":16},
        "source":{"type":"string","enum":["screen","window","desktop"]},"clientOnly":{"type":"boolean"},
        "crop":{"type":"object","description":"Rectangle in child screen pixels.","properties":{"x":{"type":"integer"},"y":{"type":"integer"},"width":{"type":"integer","minimum":1},"height":{"type":"integer","minimum":1}},"required":["x","y","width","height"]},
        "maxWidth":{"type":"integer","minimum":1},"maxHeight":{"type":"integer","minimum":1},
        "diffFrom":{"type":"string","description":"Previous observationId for UIA or image comparison."},
        "annotate":{"type":"boolean"},"keyframes":{"type":"boolean"}
        """;

    public static readonly ComputerTool[] Catalog =
    [
        Define("computer.open", "Open a managed Windows child desktop context. Check computer.status first to record whether Host and a child session already existed beforehand. Cold-starting Host automatically enables view-only protection; while automation runs, Host locks the viewer input shield and a plain keyboard layout (restored on close). Preserve the returned computerId for all calls.",
            OpenRequestId + """
            ,"route":{"type":"string","enum":["rdp","full"]},
            "allowedExecutables":{"type":"array","minItems":1,"items":{"type":"string","minLength":1},"description":"Optional full EXE paths. Omit to allow operating the entire child desktop."},
            "defaultTransport":{"type":"string","enum":["sendInput","rdp"]},
            "inputMethod":{"type":"string","description":"plainLayout (default, avoids IME intercepting shortcuts; restored on close), preserve (keep active IME), or an inputMethod.list ID."},
            "idleSeconds":{"type":"integer","minimum":30,"maximum":86400,"default":900},
            "timeoutSeconds":{"type":"integer","minimum":5,"maximum":180,"default":60}
            """, ["openRequestId"]),
        Define("computer.status", "Check availability without starting a desktop. Use computerId or openRequestId to query this task. Add operationId to recover a receipt. With no handle, use probe=image locally or probe=host_image to check delivery from a running Host. Return probeId and answer with code and relative x,y in [0,1].",
            ComputerId + "," + OpenRequestId + "," + OperationId + """
            ,"probe":{"type":"string","enum":["image","host_image"]},"probeId":{"type":"string"},
            "answer":{"type":"object","properties":{"code":{"type":"string"},"x":{"type":"number","minimum":0,"maximum":1},"y":{"type":"number","minimum":0,"maximum":1}},"required":["code","x","y"]}
            """, [], true),
        Define("computer.observe", "Observe the full child desktop with scope=desktop, list top-level windows with scope=windows, or inspect a selected window with scope=selected using UIA, PNG or both. Keep observationId.",
            ComputerId + "," + Observation, ["computerId"], true),
        Define("computer.act", "Perform one action (method + params) or a bounded sequence (steps) with a fresh operationId. Use observationId for UIA or input (from scope=desktop or scope=selected). Optional after reads the post-action observation.",
            ComputerId + "," + OperationId + """
            ,"observationId":{"type":"string","description":"Required for window.set, UIA and input except releases or hold renewals."},
            "method":{"type":"string","enum":["process.launch","window.select","window.set","element.invoke","element.setValue","element.toggle","element.select","element.expand","element.collapse","input.click","input.hover","input.move","input.scroll","input.drag","input.press","input.type","input.keyDown","input.keyUp","input.mouseDown","input.mouseUp"]},
            "params":{"type":"object","properties":{"button":{"type":"string","enum":["left","right","middle","x1","x2"]},"horizontal":{"type":"boolean"}},"description":"Method fields, e.g. executable (process.launch defaults to standard privileges and accepts elevated=true, captureOutput=true and waitSeconds=1..45), windowId, elementId/value, key, text or x,y (endX,endY for drag)."},
            "steps":{"type":"array","minItems":1,"maxItems":16,"description":"Optional bounded sequence of {method, params, expect?} (also supports window.wait and element.wait in-batch); halts with preserved stepResults and notSentFromStep if receiver focus diverges or a condition fails.","items":{"type":"object","properties":{"method":{"type":"string"},"params":{"type":"object","properties":{"button":{"type":"string","enum":["left","right","middle","x1","x2"]},"horizontal":{"type":"boolean"}}},"expect":{"type":"object","description":"Optional step preconditions, including receiver:{windowId,processId,titleContains,className}, focusedElementId, keyboard focused:{automationId,name,nameContains,controlType (ID or short name),className,editable} or UIA properties."}},"required":["method","params"],"additionalProperties":false}},
            "stepDelayMs":{"type":"integer","minimum":0,"maximum":2000,"default":40},
            "expect":{"type":"object","description":"Preconditions for this target (or step 0), e.g. windowId, receiver:{windowId,processId,titleContains,className}, focusedElementId, keyboard focused:{automationId,name,nameContains,controlType (ID or short name),className,editable} or UIA properties."},
            "after":{"type":"object","properties":{
            """ + Observation + """
            ,"wait":{"type":"object","properties":{"method":{"type":"string","enum":["window.wait","element.wait"]},"params":{"type":"object","description":"window.wait requires processId or titleContains. element.wait requires selector. Optional timeoutSeconds: 1..90."}},"required":["method","params"]},
            "requireChange":{"type":"boolean","description":"Use with wait or check to require a transition from the previous state."},"check":{"type":"object","description":"For a control property, supply a unique after.selector and a tree observation.",
            "properties":{"name":{"type":"string"},"automationId":{"type":"string"},"value":{"type":"string"},"toggleState":{"type":"string"},
            "selected":{"type":"boolean"},"focused":{"type":"boolean"},"enabled":{"type":"boolean"},"windowId":{"type":"string"},"titleContains":{"type":"string"}}}}}
            """, ["computerId", "operationId"]),
        Define("computer.control", "Pause to release held input, explicitly resume, or cancel the named operationId only. After resuming select the window and observe again.",
            ComputerId + "," + OperationId + """
            ,"action":{"type":"string","enum":["cancel","pause","resume"],"description":"cancel requires operationId."}
            """, ["computerId", "action"]),
        Define("computer.close", "Release this task's inputs and automation context, preserving child applications. Verify stopped and inputReleased. If this task created a temporary child session or cold-started Host (for example during a smoke test or self-contained run where no child session existed beforehand), follow up via alongdeskctl with session.logoff (passing childSessionId while Host is still running) and then host.quit.",
            ComputerId, ["computerId"])
    ];

    private static ComputerTool Define(string method, string description, string properties, string[] required, bool readOnly = false)
    {
        JsonElement schema = JsonSerializer.SerializeToElement(new
        {
            type = "object", properties = JsonSerializer.Deserialize<JsonElement>("{" + properties + "}"),
            required, additionalProperties = false
        });
        return new(method, description, schema, readOnly);
    }
}
