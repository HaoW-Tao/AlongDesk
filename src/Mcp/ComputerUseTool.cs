using System.Drawing;
using System.Text.Json;

namespace AlongDesk;

internal static class ComputerUseTool
{
    public static readonly McpTool Definition = McpTool.Define(
        "computer",
        "computer",
        "Operate the selected child window. select_window needs windowId. Pointer actions need coordinate or x,y except mouse_up or left_mouse_up (no capture needed). Drag from start_coordinate or coordinate to end_coordinate or endX,endY. type needs text. key and hold_key need key. hold_key persists until keyAction=up. observeAfterMs requests a new PNG. If the action succeeded but capture failed, inspect again without repeating input.",
        """
        "action":{"type":"string","enum":["screenshot","left_click","right_click","middle_click","x1_click","x2_click","double_click","triple_click","mouse_move","left_click_drag","left_mouse_down","left_mouse_up","mouse_down","mouse_up","drag","scroll","type","key","hold_key","wait","cursor_position","select_window"]},
        "windowId":{"type":"string"},
        "coordinate":{"type":"array","items":{"type":"integer"},"minItems":2,"maxItems":2},
        "start_coordinate":{"type":"array","items":{"type":"integer"},"minItems":2,"maxItems":2},
        "end_coordinate":{"type":"array","items":{"type":"integer"},"minItems":2,"maxItems":2},
        "x":{"type":"integer"},
        "y":{"type":"integer"},
        "endX":{"type":"integer"},
        "endY":{"type":"integer"},
        "coordinateSpace":{"type":"string","enum":["image_pixels","client_pixels","normalized_1000"],"description":"Default is returned PNG pixels. normalized_1000 is 0..1000 inclusive, relative to client bounds when known."},
        "clientOnly":{"type":"boolean"},
        "text":{"type":"string","maxLength":4000},
        "key":{"type":"string"},
        "keyAction":{"type":"string","enum":["down","up"]},
        "delta":{"type":"integer","minimum":-1200,"maximum":1200},
        "button":{"type":"string","enum":["left","right","middle","x1","x2"]},
        "scroll_direction":{"type":"string","enum":["up","down","left","right"]},
        "scroll_amount":{"type":"integer","minimum":1,"maximum":20},
        "durationMs":{"type":"integer","minimum":0,"maximum":10000,"description":"Up to 10000 for wait, up to 5000 for clicks, drag, move and key. hold_key uses explicit down/up instead."},
        "transport":{"type":"string","enum":["sendInput","rdp"]},
        "observeAfterMs":{"type":"integer","minimum":0,"maximum":5000}
        """,
        "\"action\"");

    public static (int X, int Y) ResolvePoint(int rawX, int rawY, string coordinateSpace, CaptureSnapshot capture)
    {
        if (coordinateSpace == "image_pixels")
            return (rawX, rawY);

        int targetX = 0, targetY = 0, targetW = capture.Width, targetH = capture.Height;
        if (!capture.ClientOnly && capture.ClientBounds is { Width: > 0, Height: > 0 } cb)
        {
            targetX = cb.X - capture.OriginX;
            targetY = cb.Y - capture.OriginY;
            targetW = cb.Width;
            targetH = cb.Height;
        }

        if (coordinateSpace == "client_pixels")
            return (targetX + rawX, targetY + rawY);

        if (coordinateSpace == "normalized_1000")
        {
            if (rawX is < 0 or > 1000 || rawY is < 0 or > 1000)
                throw new ArgumentException("normalized_1000 coordinates must be 0..1000.");
            int scaledX = targetX + (int)Math.Round(rawX * Math.Max(0, targetW - 1) / 1000.0);
            int scaledY = targetY + (int)Math.Round(rawY * Math.Max(0, targetH - 1) / 1000.0);
            return (scaledX, scaledY);
        }

        throw new ArgumentException("coordinateSpace must be image_pixels, client_pixels, or normalized_1000.");
    }

    public static async Task<McpToolResponse> ExecuteAsync(McpRuntime runtime, JsonElement args,
        string defaultTransport, CancellationToken cancellation)
    {
        string action = args.GetProperty("action").GetString()!;
        bool clientOnly = args.TryGetProperty("clientOnly", out JsonElement co) && co.GetBoolean();
        string coordSpace = args.TryGetProperty("coordinateSpace", out JsonElement cs) && cs.ValueKind == JsonValueKind.String
            ? cs.GetString()! : "image_pixels";
        string transport = args.TryGetProperty("transport", out JsonElement tr) && tr.ValueKind == JsonValueKind.String
            ? tr.GetString()! : defaultTransport;

        if (action == "select_window")
        {
            string winId = args.GetProperty("windowId").GetString()!;
            return await runtime.SelectWindowAsync(winId, cancellation).ConfigureAwait(false);
        }

        if (action == "screenshot")
            return await runtime.CaptureAsync(clientOnly, "screen", cancellation).ConfigureAwait(false);

        if (action == "cursor_position")
            return await runtime.CaptureAsync(clientOnly, "screen", cancellation).ConfigureAwait(false);

        if (action == "wait")
        {
            int waitMs = args.TryGetProperty("durationMs", out JsonElement d) ? d.GetInt32() : 500;
            await Task.Delay(waitMs, cancellation).ConfigureAwait(false);
            if (args.TryGetProperty("observeAfterMs", out _))
                return await runtime.CaptureAsync(clientOnly, "screen", cancellation).ConfigureAwait(false);
            return new McpToolResponse(new { waitedMs = waitMs });
        }

        if (args.TryGetProperty("durationMs", out var duration) && duration.GetInt32() > 5000 &&
            action is "left_click" or "right_click" or "middle_click" or "x1_click" or "x2_click" or "double_click" or "triple_click" or "mouse_move" or "left_click_drag" or "drag" or "key")
            throw new ArgumentException("durationMs must be 0..5000 for this action.");

        Task<McpToolResponse> MaybeObserveAsync(object actionResult) =>
            args.TryGetProperty("observeAfterMs", out JsonElement obs)
                ? ObserveAfterAsync(actionResult, obs.GetInt32(), () => runtime.CaptureAsync(clientOnly, "screen", cancellation), cancellation)
                : Task.FromResult(new McpToolResponse(actionResult));

        // Release only the held button. A disappearing target must never prevent cleanup.
        string requestedButton = action is "mouse_down" or "mouse_up" or "drag" && args.TryGetProperty("button", out var requested)
            ? requested.GetString()! : "left";
        if (action is "left_mouse_up" or "mouse_up")
        {
            runtime.ClearCapture();
            WorkerResult release = await runtime.Client.CallWorkerAsync("input.mouseUp", new { button = requestedButton }, cancellation).ConfigureAwait(false);
            return await MaybeObserveAsync(release.Result).ConfigureAwait(false);
        }

        if (action is "type")
        {
            if (!args.TryGetProperty("text", out var value)) throw new ArgumentException("type requires text.");
            string text = value.GetString()!;
            WorkerResult res = await runtime.Client.CallWorkerAsync("input.type", new
            {
                captureId = runtime.LastCapture?.CaptureId,
                text
            }, cancellation).ConfigureAwait(false);
            runtime.ClearCapture();
            return await MaybeObserveAsync(res.Result).ConfigureAwait(false);
        }

        if (action is "key" or "hold_key")
        {
            if (!args.TryGetProperty("key", out var value)) throw new ArgumentException($"{action} requires key.");
            string key = value.GetString()!;
            if (action == "key")
            {
                int durationMs = args.TryGetProperty("durationMs", out JsonElement dur) ? dur.GetInt32() : 0;
                WorkerResult res = await runtime.Client.CallWorkerAsync("input.press", new
                {
                    captureId = runtime.LastCapture?.CaptureId,
                    key,
                    durationMs,
                    transport
                }, cancellation).ConfigureAwait(false);
                runtime.ClearCapture();
                return await MaybeObserveAsync(res.Result).ConfigureAwait(false);
            }
            string keyAction = args.TryGetProperty("keyAction", out JsonElement ka) ? ka.GetString()! : "down";
            string workerMethod = keyAction switch
            {
                "down" => "input.keyDown",
                "up" => "input.keyUp",
                _ => throw new ArgumentException("keyAction must be down or up.")
            };
            WorkerResult holdRes = await runtime.Client.CallWorkerAsync(workerMethod,
                keyAction == "down" ? (object)new { key, transport } : new { key }, cancellation).ConfigureAwait(false);
            runtime.ClearCapture();
            return await MaybeObserveAsync(holdRes.Result).ConfigureAwait(false);
        }

        CaptureSnapshot capture = runtime.LastCapture ?? (CaptureSnapshot?)await EnsureSnapshotAsync(runtime, clientOnly, cancellation).ConfigureAwait(false)
            ?? throw new ApiException("stale_capture", "Capture a screenshot first.");

        string start = action is "left_click_drag" or "drag" && args.TryGetProperty("start_coordinate", out _) ? "start_coordinate" : "coordinate";
        (int x, int y) = ExtractPoint(args, start, "x", "y", coordSpace, capture);
        object? result = null;

        switch (action)
        {
            case "left_click":
            case "right_click":
            case "middle_click":
            case "x1_click":
            case "x2_click":
            case "double_click":
            case "triple_click":
            {
                string button = action switch { "right_click" => "right", "middle_click" => "middle", "x1_click" => "x1", "x2_click" => "x2", _ => "left" };
                int count = action switch { "double_click" => 2, "triple_click" => 3, _ => 1 };
                int durationMs = args.TryGetProperty("durationMs", out JsonElement d) ? d.GetInt32() : 0;
                WorkerResult r = await runtime.Client.CallWorkerAsync("input.click", new
                {
                    captureId = capture.CaptureId, x, y, button, count, durationMs, transport
                }, cancellation).ConfigureAwait(false);
                runtime.ClearCapture();
                result = r.Result;
                break;
            }
            case "mouse_move":
            {
                int durationMs = args.TryGetProperty("durationMs", out JsonElement d) ? d.GetInt32() : 0;
                WorkerResult r = await runtime.Client.CallWorkerAsync("input.move", new
                {
                    captureId = capture.CaptureId, x, y, durationMs, transport
                }, cancellation).ConfigureAwait(false);
                runtime.ClearCapture();
                result = r.Result;
                break;
            }
            case "mouse_down":
            case "left_mouse_down":
            {
                WorkerResult r = await runtime.Client.CallWorkerAsync("input.mouseDown", new
                {
                    captureId = capture.CaptureId, x, y, button = requestedButton, transport
                }, cancellation).ConfigureAwait(false);
                runtime.ClearCapture();
                result = r.Result;
                break;
            }
            case "drag":
            case "left_click_drag":
            {
                (int ex, int ey) = ExtractPoint(args, "end_coordinate", "endX", "endY", coordSpace, capture);
                int durationMs = args.TryGetProperty("durationMs", out JsonElement d) ? d.GetInt32() : 500;
                WorkerResult r = await runtime.Client.CallWorkerAsync("input.drag", new
                {
                    captureId = capture.CaptureId, x, y, endX = ex, endY = ey, button = requestedButton, durationMs, transport
                }, cancellation).ConfigureAwait(false);
                runtime.ClearCapture();
                result = r.Result;
                break;
            }
            case "scroll":
            {
                string dir = args.TryGetProperty("scroll_direction", out JsonElement sd) ? sd.GetString()! : "down";
                int amount = args.TryGetProperty("scroll_amount", out JsonElement sa) ? sa.GetInt32() : 3;
                int delta = args.TryGetProperty("delta", out JsonElement dt) ? dt.GetInt32()
                    : (dir is "up" or "right" ? 120 * Math.Min(amount, 10) : -120 * Math.Min(amount, 10));
                bool horizontal = dir is "left" or "right";
                WorkerResult r = await runtime.Client.CallWorkerAsync("input.scroll", new
                {
                    captureId = capture.CaptureId, x, y, delta, horizontal, transport
                }, cancellation).ConfigureAwait(false);
                runtime.ClearCapture();
                result = r.Result;
                break;
            }
            default:
                throw new ArgumentException($"Unsupported computer action: {action}");
        }

        return await MaybeObserveAsync(result).ConfigureAwait(false);
    }

    internal static async Task<McpToolResponse> ObserveAfterAsync(object actionResult, int delay,
        Func<Task<McpToolResponse>> capture, CancellationToken cancellation)
    {
        try
        {
            if (delay > 0) await Task.Delay(delay, cancellation).ConfigureAwait(false);
            McpToolResponse cap = await capture().ConfigureAwait(false);
            return new McpToolResponse(new { actionResult, capture = cap.Result }, cap.Image);
        }
        catch (Exception error)
        {
            // The Worker already confirmed this action. A failed observation must not invite a retry.
            return new McpToolResponse(new
            {
                actionResult, capture = (object?)null, dispatch = "dispatched",
                after = new { status = "error", error = Protocol.Failure("", error).Error },
                verification = "unknown", next = "Observe the current window or reselect it. Do not replay the input."
            });
        }
    }

    private static async Task<CaptureSnapshot?> EnsureSnapshotAsync(McpRuntime runtime, bool clientOnly, CancellationToken ct)
    {
        if (runtime.SelectedWindow is null) return null;
        await runtime.CaptureAsync(clientOnly, "screen", ct).ConfigureAwait(false);
        return runtime.LastCapture;
    }

    private static (int X, int Y) ExtractPoint(JsonElement args, string arrayProp, string fallbackX, string fallbackY,
        string coordSpace, CaptureSnapshot capture)
    {
        int rawX, rawY;
        if (args.TryGetProperty(arrayProp, out JsonElement arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() == 2)
        {
            rawX = arr[0].GetInt32();
            rawY = arr[1].GetInt32();
        }
        else if (args.TryGetProperty(fallbackX, out JsonElement xp) && args.TryGetProperty(fallbackY, out JsonElement yp))
        {
            rawX = xp.GetInt32();
            rawY = yp.GetInt32();
        }
        else throw new ArgumentException($"Missing {arrayProp} or {fallbackX}/{fallbackY}.");
        return ResolvePoint(rawX, rawY, coordSpace, capture);
    }
}
