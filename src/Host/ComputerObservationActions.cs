using System.Text.Json;

namespace AlongDesk;

internal sealed partial class ComputerObservation
{
    internal JsonElement PrepareAction(string method, JsonElement p, string? observationId, JsonElement? expect,
        bool keepObservation = false, bool subsequentStep = false, bool afterWindowWait = false) =>
        Json(PlanAction(method, p, observationId, expect, keepObservation, subsequentStep, afterWindowWait).Fields);

    internal sealed record ActionPlan(string Method, Dictionary<string, JsonElement> Fields, long? Started = null)
    {
        internal bool Waiting => Method is "window.wait" or "element.wait";

        internal void PrepareStep(long deadline)
        {
            if (Started is long start && System.Diagnostics.Stopwatch.GetElapsedTime(start) >= Lifetime)
                throw new ApiException("stale_observation", "Observe the target again.");
            if (!Waiting) return;
            int remaining = (int)((deadline - Environment.TickCount64) / 1000);
            if (remaining < 1) throw new TimeoutException("Operation budget exhausted.");
            int requested = Fields.TryGetValue("timeoutSeconds", out var seconds) ? seconds.GetInt32() : 15;
            Fields["timeoutSeconds"] = Json(Math.Min(requested, remaining));
        }
    }

    internal ActionPlan PlanAction(string method, JsonElement p, string? observationId, JsonElement? expect,
        bool keepObservation, bool subsequentStep, bool afterWindowWait = false)
    {
        var fields = p.EnumerateObject().ToDictionary(f => f.Name, f => f.Value);
        foreach (string key in new[] { "captureId", "desktopId", "keepCapture", "expect", "_keepManagedObservation", "_managedStep" })
            if (fields.ContainsKey(key)) throw new ArgumentException($"params.{key} is reserved.");
        if (method is "window.wait" or "element.wait")
        {
            if (expect.HasValue) throw new ArgumentException("Specify wait conditions in params.");
            if (method == "window.wait") fields.TryAdd("requireForeground", Json(true));
            // Even the last batch wait uses the non-destructive condition reader.
            if (keepObservation || method == "element.wait") fields["_keepManagedObservation"] = Json(true);
            return new(method, fields);
        }
        if (method is "process.launch" or "window.select" or "input.keyUp" or "input.mouseUp" ||
            method is "input.keyDown" or "input.mouseDown" && Flag(p, "renew"))
        {
            if (expect.HasValue) throw new ArgumentException($"expect is not supported for {method}.");
            if (keepObservation && method.StartsWith("input.", StringComparison.Ordinal))
            {
                fields["_keepManagedObservation"] = Json(true);
                fields["keepCapture"] = Json(true);
            }
            return new(method, fields);
        }

        Snapshot view;
        lock (_gate)
        {
            if (_latest is not { Expired: false } current || current.Id != observationId)
                throw new ApiException("stale_observation", "Observe the selected target again before sending this action.");
            view = current;
        }
        bool postWaitKeyboard = afterWindowWait && view.WindowId != "desktop" &&
            method is ("input.type" or "input.press" or "input.keyDown");
        if (expect.HasValue && expect.Value.ValueKind != JsonValueKind.Object) throw new ArgumentException("expect must be an object.");
        var guard = expect.HasValue ? expect.Value.EnumerateObject().ToDictionary(f => f.Name, f => f.Value) : [];
        if (!postWaitKeyboard && guard.TryGetValue("windowId", out var windowId) && windowId.GetString() != view.WindowId)
            throw new ApiException("precondition_failed", "The observed window differs from expect.windowId.");
        if (method.StartsWith("input.", StringComparison.Ordinal) && expect.HasValue)
            expect.Value.Only("windowId", "receiver", "focusedElementId", "focused");
        if (method.StartsWith("input.", StringComparison.Ordinal) && guard.TryGetValue("focused", out var spec))
        {
            if (method is not ("input.type" or "input.press" or "input.keyDown"))
                throw new ArgumentException("expect.focused requires keyboard input.");
            spec.Only("automationId", "name", "nameContains", "controlType", "className", "editable");
            if (!spec.EnumerateObject().Any()) throw new ArgumentException("Empty expect.focused.");
            var normalized = Fields(spec, "automationId", "name", "nameContains", "className", "editable");
            foreach (var field in spec.EnumerateObject())
            {
                if (field.Name == "editable") _ = Flag(spec, field.Name);
                else if (field.Name == "controlType")
                    normalized[field.Name] = Json(field.Value.ValueKind == JsonValueKind.Number
                        ? Number(spec, field.Name, 1) : ControlTypeId(Text(spec, field.Name)!));
                else if (string.IsNullOrWhiteSpace(Text(spec, field.Name))) throw new ArgumentException("Empty focused field.");
            }
            guard["focused"] = Json(normalized);
        }
        if (guard.TryGetValue("receiver", out var receiver))
        {
            if (!method.StartsWith("input.", StringComparison.Ordinal) || Text(p, "mode") == "relative")
                throw new ArgumentException("expect.receiver requires keyboard or absolute pointer input.");
            receiver.Only("windowId", "processId", "titleContains", "className");
            if (!receiver.EnumerateObject().Any()) throw new ArgumentException("Empty receiver.");
            foreach (var field in receiver.EnumerateObject())
            {
                if (field.Name == "processId") Number(receiver, field.Name, 1);
                else if (string.IsNullOrWhiteSpace(Text(receiver, field.Name))) throw new ArgumentException("Empty receiver field.");
            }
        }
        if (!postWaitKeyboard) guard["windowId"] = Json(view.WindowId);
        switch (method)
        {
            case "window.set":
                if (view.WindowId == "desktop") throw new ArgumentException("window.set requires a selected window.");
                if (guard.Count != 1) throw new ArgumentException("window.set only supports expect.windowId.");
                if (keepObservation) fields["_keepManagedObservation"] = Json(true);
                return new(method, fields, view.Started);
            case "element.invoke":
            case "element.setValue":
            case "element.toggle":
            case "element.select":
            case "element.expand":
            case "element.collapse":
                string? id = Text(p, "elementId");
                var element = view.Tree?.Elements.FirstOrDefault(e => e.ElementId == id);
                if (element == null)
                    throw new ApiException("stale_element", "Use an elementId from this observation's UIA results.");
                if (element.IsPassword)
                    throw new ApiException("password_element", "Password controls do not support element actions.");
                if (!element.Enabled) throw new ApiException("element_disabled", "The observed control is disabled.");
                if (method == "element.setValue" && element.ReadOnly == true && !(element.ControlType == 50003 && element.SupportedPatterns.Contains("ExpandCollapse")))
                    throw new ApiException("element_read_only", "The observed control is read-only.");
                if (!Actions(element).Contains(method))
                    throw new ApiException("pattern_not_supported", "This action was not available in the observed UIA control.");
                // Preserve the user's assertions. Truncated labels cannot be used as exact provider values.
                guard.TryAdd("controlType", Json(element.ControlType));
                if (element.AutomationId is { Length: > 0 and < 96 } aid) guard.TryAdd("automationId", Json(aid));
                if (element.ClassName is { Length: > 0 and < 64 } cls) guard.TryAdd("className", Json(cls));
                if (element.Name is { Length: > 0 and < 128 } name) guard.TryAdd("name", Json(name));
                break;
            case "input.type":
            case "input.press":
            case "input.keyDown":
                if (view.Frame != null && !postWaitKeyboard) fields["captureId"] = Json(view.Frame.CaptureId);
                if (!subsequentStep && method == "input.type" && view.Tree?.Elements.FirstOrDefault(e => e.Focused) is { } focused)
                    guard.TryAdd("focusedElementId", Json(focused.ElementId));
                break;
            case "input.click":
            case "input.hover":
            case "input.move":
            case "input.drag":
            case "input.scroll":
            case "input.mouseDown":
                var frame = view.Frame ?? throw new ApiException("image_required", "Observe and inspect an image before using coordinates.");
                fields["captureId"] = Json(frame.CaptureId);
                MapPoints(frame, method, p, fields);
                break;
            default:
                throw new ArgumentException($"Unsupported observation action: {method}.");
        }
        if (guard.TryGetValue("focusedElementId", out var focus) &&
            view.Tree?.Elements.Any(e => e.Focused && e.ElementId == focus.GetString()) != true)
            throw new ApiException("precondition_failed", "The expected focused element is absent from this observation.");
        fields["expect"] = Json(guard);
        if (keepObservation)
        {
            fields["_keepManagedObservation"] = Json(true);
            if (fields.ContainsKey("captureId")) fields["keepCapture"] = Json(true);
        }
        return new(method, fields, view.Started);
    }

    private static int ControlTypeId(string name) => name.ToLowerInvariant() switch
    {
        "edit" => 50004, "document" => 50030, "combobox" => 50003, "button" => 50000,
        "checkbox" => 50002, "radiobutton" => 50013, "listitem" => 50007, "treeitem" => 50024,
        "dataitem" => 50029, "tabitem" => 50019, "hyperlink" => 50005, "menuitem" => 50011,
        "pane" => 50033, "custom" => 50025,
        _ => throw new ArgumentException("Unknown focused controlType. Use the numeric UIA ID.")
    };

    private static void MapPoints(Frame frame, string method, JsonElement p, Dictionary<string, JsonElement> fields)
    {
        var space = Text(p, "coordinateSpace") ?? "image_pixels";
        var image = frame.Rect;
        var client = frame.Client;
        int width = frame.Width, height = frame.Height;
        if (p.TryGetProperty("viewWidth", out _) || p.TryGetProperty("viewHeight", out _))
        {
            if (space != "image_pixels") throw new ArgumentException("viewWidth and viewHeight require image_pixels.");
            width = Number(p, "viewWidth", 1);
            height = Number(p, "viewHeight", 1);
            if (Math.Abs((long)width * frame.Height - (long)height * frame.Width) > Math.Max(frame.Height, frame.Width))
                throw new ArgumentException("The view is not a proportional resize of this image. Request a crop or use the original PNG.");
        }
        fields.Remove("coordinateSpace");
        fields.Remove("viewWidth");
        fields.Remove("viewHeight");
        if (method == "input.move" && Text(p, "mode") == "relative")
        {
            if (p.TryGetProperty("coordinateSpace", out _) || p.TryGetProperty("viewWidth", out _) ||
                fields.ContainsKey("path") || fields.ContainsKey("x") || fields.ContainsKey("y"))
                throw new ArgumentException("Relative motion uses physical dx and dy only.");
            if (frame.Rect != frame.Capture) throw new ArgumentException("Use absolute points inside this locally cropped frame.");
            return; // Worker checks the current cursor and destination in the captured surfaces.
        }
        static int Pixel(JsonElement point, string key, int viewSize, int sourceSize) =>
            (int)Math.Floor((Number(point, key, 0, viewSize - 1) + .5) * sourceSize / viewSize);
        static int Fraction(JsonElement point, string key, int sourceSize)
        {
            if (!point.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Number ||
                !value.TryGetDouble(out double n) || !double.IsFinite(n) || n < 0 || n >= 1)
                throw new ArgumentException($"{key} must be a fraction in [0, 1).");
            return (int)Math.Floor(n * sourceSize);
        }
        static int Normalized(JsonElement point, string key, int size) =>
            (int)Math.Round(Number(point, key, 0, 1000) * (size - 1d) / 1000);
        Point ConvertPoint(JsonElement point, string x = "x", string y = "y")
        {
            Point screen = space switch
            {
                "image_pixels" => new(image.X + Pixel(point, x, width, image.Width), image.Y + Pixel(point, y, height, image.Height)),
                "image_fraction" => new(image.X + Fraction(point, x, image.Width), image.Y + Fraction(point, y, image.Height)),
                "client_pixels" => new(client.X + Number(point, x, 0, client.Width - 1), client.Y + Number(point, y, 0, client.Height - 1)),
                "normalized_1000" => new(client.X + Normalized(point, x, client.Width), client.Y + Normalized(point, y, client.Height)),
                _ => throw new ArgumentException("Unknown coordinateSpace.")
            };
            if (!image.Contains(screen))
                throw new ApiException("outside_observation", "The point is outside the observed portion of the window.");
            if (!frame.Surfaces.Any(s => s.InputAllowed && s.Bounds.Contains(screen)) ||
                frame.Surfaces.Any(s => !s.InputAllowed && s.Bounds.Contains(screen)))
                throw new ApiException("window_occluded", "No interactive surface at this point.");
            return new(screen.X - frame.Capture.X, screen.Y - frame.Capture.Y);
        }
        void ConvertPair(string x, string y)
        {
            Point point = ConvertPoint(p, x, y);
            fields[x] = Json(point.X);
            fields[y] = Json(point.Y);
        }
        bool path = p.TryGetProperty("path", out var points);
        if (path)
        {
            if (method is not ("input.drag" or "input.move" or "input.hover") ||
                points.ValueKind != JsonValueKind.Array || points.GetArrayLength() is < 1 or > 128)
                throw new ArgumentException("path is supported for drag, move or hover and must have 1..128 points.");
            if (fields.ContainsKey("endX") || fields.ContainsKey("endY") ||
                (method != "input.drag" && (fields.ContainsKey("x") || fields.ContainsKey("y"))))
                throw new ArgumentException("Specify either a path or an endpoint.");
            fields["path"] = Json(points.EnumerateArray().Select(pt => ConvertPoint(pt)).Select(pt => new { pt.X, pt.Y }));
        }
        if (!path || method == "input.drag") ConvertPair("x", "y");
        if (method == "input.drag" && !path) ConvertPair("endX", "endY");
    }
}
