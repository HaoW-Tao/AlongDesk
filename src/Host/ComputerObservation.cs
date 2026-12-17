using System.Diagnostics;
using System.Text.Json;

namespace AlongDesk;

/// <summary>One owner's last published observation. No input is inferred from a background capture.</summary>
internal sealed partial class ComputerObservation : IDisposable
{
    private readonly string _computerId;
    private readonly Func<string, object, CancellationToken, Task<WorkerResult>> _call;
    private readonly bool _direct;
    private readonly object _gate = new();
    private long _generation;
    private Snapshot? _latest, _baseline;
    private bool _disposed;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private sealed record Snapshot(string Id, long Started, string WindowId, JsonElement Window, ElementList? Tree,
        DateTimeOffset? TreeAt, Frame? Frame, string? Selector)
    {
        public bool Expired => Stopwatch.GetElapsedTime(Started) >= Lifetime;
    }

    internal ComputerObservation(AlongDeskClient client, string computerId)
        : this(computerId, (method, p, ct) => client.CallWorkerAsync(method, p, ct), client.Worker?.DirectPipe is not null) { }

    internal ComputerObservation(string computerId, Func<string, object, CancellationToken, Task<WorkerResult>> call, bool direct = true)
    {
        if (!Guid.TryParseExact(computerId, "N", out _)) throw new ArgumentException("Invalid computerId.");
        _computerId = computerId;
        _call = call;
        _direct = direct;
    }

    internal string? LatestId { get { lock (_gate) return _latest is { Expired: false } item ? item.Id : null; } }

    // A retired view remains usable for a bounded diff, never for input.
    internal void Invalidate()
    {
        lock (_gate)
        {
            _generation++;
            _latest = null;
        }
    }

    private static JsonElement Json(object? value) => JsonSerializer.SerializeToElement(value, Protocol.Json);
    private static bool Flag(JsonElement p, string key) => p.TryGetProperty(key, out var v) && v.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new ArgumentException($"{key} must be a boolean.")
    };
    private static string? Text(JsonElement p, string key) => !p.TryGetProperty(key, out var v) ? null :
        v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"{key} must be a string.");
    private static int Number(JsonElement p, string key, int min = int.MinValue, int max = int.MaxValue)
    {
        if (!p.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.Number ||
            !v.TryGetInt32(out int n) || n < min || n > max)
            throw new ArgumentException($"{key} must be an integer in {min}..{max}.");
        return n;
    }
    private static Dictionary<string, JsonElement> Fields(JsonElement p, params string[] names) =>
        p.EnumerateObject().Where(f => names.Contains(f.Name)).ToDictionary(f => f.Name, f => f.Value);
    private static Rectangle Rect(JsonElement v)
    {
        int x = Number(v, "x"), y = Number(v, "y"), w = Number(v, "width", 1), h = Number(v, "height", 1);
        if ((long)x + w > int.MaxValue || (long)y + h > int.MaxValue)
            throw new ArgumentException("Invalid rectangle.");
        return new(x, y, w, h);
    }
    private static object Box(Rectangle r) => new { r.X, r.Y, r.Width, r.Height };

    internal static void Validate(JsonElement p)
    {
        p.Only("includeDocumentText", "computerId", "_connection", "scope", "mode", "filter", "processId", "titleContains", "maxResults", "selector",
            "maxNodes", "maxDepth", "source", "clientOnly", "crop", "maxWidth", "maxHeight", "diffFrom", "annotate",
            "keyframes", "check", "wait", "requireChange", "timeoutSeconds");
        string scope = Text(p, "scope") ?? "selected";
        if (Flag(p, "includeDocumentText") && (scope != "selected" || Text(p, "mode") == "image" || p.TryGetProperty("selector", out _)))
            throw new ArgumentException("includeDocumentText requires a selected UIA list without a selector.");
        if (scope == "windows")
        {
            if (p.TryGetProperty("maxResults", out _)) Number(p, "maxResults", 1, 128);
            if (p.TryGetProperty("processId", out _)) Number(p, "processId", 1);
            _ = Text(p, "titleContains");
            return;
        }
        if (scope is not ("selected" or "desktop")) throw new ArgumentException("scope must be selected, desktop or windows.");
        string mode = Text(p, "mode") ?? "auto";
        if (mode is not ("tree" or "image" or "both" or "auto"))
            throw new ArgumentException("mode must be auto, tree, image or both.");
        if (Text(p, "filter") is not (null or "interactive" or "all"))
            throw new ArgumentException("filter must be interactive or all.");
        string defaultSource = scope == "desktop" ? "desktop" : "screen";
        string source = Text(p, "source") ?? defaultSource;
        if (source is not ("screen" or "window" or "desktop"))
            throw new ArgumentException("source must be screen, window or desktop.");
        if (scope == "desktop")
        {
            if (mode is "tree" or "both") throw new ArgumentException("scope=desktop supports mode=image or auto.");
            if (source == "window") throw new ArgumentException("scope=desktop does not support source=window.");
            if (p.TryGetProperty("selector", out _) || Flag(p, "clientOnly") || Flag(p, "annotate"))
                throw new ArgumentException("scope=desktop does not support selector, clientOnly or annotate.");
        }
        if (p.TryGetProperty("crop", out var crop))
        {
            crop.Only("x", "y", "width", "height");
            _ = Rect(crop);
        }
        bool find = p.TryGetProperty("selector", out _);
        if (find) _ = ElementQuery.Parse(p);
        bool interactiveList = !find && Text(p, "filter") == "interactive";
        if (p.TryGetProperty("maxNodes", out _)) Number(p, "maxNodes", 1, find ? 256 : interactiveList ? 128 : 64);
        if (p.TryGetProperty("maxDepth", out _)) Number(p, "maxDepth", 0, 16);
        if (p.TryGetProperty("maxWidth", out _)) Number(p, "maxWidth", 1);
        if (p.TryGetProperty("maxHeight", out _)) Number(p, "maxHeight", 1);
        _ = Text(p, "diffFrom");
        _ = Flag(p, "clientOnly");
        _ = Flag(p, "annotate");
        _ = Flag(p, "keyframes");
    }

    private async Task<JsonElement> WindowAsync(CancellationToken ct, bool verify = false)
    {
        JsonElement window;
        try { window = (await _call("window.get", new { requirePreviousObservation = verify }, ct).ConfigureAwait(false)).Result; }
        catch (ApiException ex) when (ex.Code == "no_window" && !ex.Message.Contains("desktop", StringComparison.OrdinalIgnoreCase))
        {
            throw new ApiException("no_window", "No window selected. Pass scope:\"desktop\" to observe the full child desktop, or select a window from scope:\"windows\".");
        }
        if (!Flag(window, "foreground") || Flag(window, "minimized"))
            throw new ApiException("focus_changed", "The selected window is not in the foreground. Select it explicitly.");
        return window;
    }

    private static void CheckWindow(JsonElement before, JsonElement after)
    {
        foreach (string key in new[] { "windowId", "processId", "bounds", "clientBounds", "dpi", "foreground", "state" })
            if (before.TryGetProperty(key, out var a) != after.TryGetProperty(key, out var b) ||
                (a.ValueKind != JsonValueKind.Undefined && !JsonElement.DeepEquals(a, b)))
                throw new ApiException("window_changed", "Window identity, focus or geometry changed. Observe again.");
    }

    private async Task<ElementList> ReadTreeAsync(JsonElement p, string windowId, CancellationToken ct)
    {
        bool find = p.TryGetProperty("selector", out _);
        var fields = Fields(p, "maxNodes", "maxDepth", "selector", "filter", "includeDocumentText");
        if (!find && !fields.ContainsKey("filter")) fields["filter"] = Json("interactive");
        var result = (await _call(find ? "element.find" : "element.list", fields, ct).ConfigureAwait(false)).Result;
        ElementList tree = find
            ? new(windowId, [result.Deserialize<ElementInfo>(Protocol.Json)!], false, null)
            : result.Deserialize<ElementList>(Protocol.Json)!;
        if (tree.WindowId != windowId || tree.Elements.Any(e => e.WindowId != windowId))
            throw new ApiException("window_changed", "UIA window changed during observation.");
        return tree with { Elements = tree.Elements.Select(e => e.IsPassword ? e with { Name = null, Value = null } : e).ToArray() };
    }

    internal async Task<JsonElement> ObserveAsync(JsonElement p, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (p.ValueKind != JsonValueKind.Object) throw new ArgumentException("Observation must be an object.");
        if (Text(p, "scope") == "windows")
        {
            Validate(p);
            var list = (await _call("window.list", Fields(p, "processId", "titleContains", "maxResults"), ct).ConfigureAwait(false)).Result;
            return Json(new { computerId = _computerId, scope = "windows", windows = list.GetProperty("windows"),
                truncated = list.GetProperty("truncated") });
        }

        long version;
        Snapshot? previous;
        lock (_gate)
        {
            version = ++_generation;
            _latest = null;
            previous = _baseline is { Expired: false } item ? item : null;
        }
        Validate(p);
        long started = Stopwatch.GetTimestamp();
        string id = Guid.NewGuid().ToString("N");
        string scope = Text(p, "scope") ?? "selected";
        if (scope == "desktop")
        {
            string? diffDesktop = Text(p, "diffFrom");
            bool keyframesDesktop = Flag(p, "keyframes");
            if (previous?.WindowId != "desktop" || diffDesktop != null && previous?.Id != diffDesktop) previous = null;
            var desktopFiles = new List<string>();
            List<object> desktopDegraded = [];
            try
            {
                var (desktopFrame, desktopWindow, foregroundWindow) = await CaptureFrameAsync(p, id, null, false, desktopFiles, ct).ConfigureAwait(false);
                var desktopSnapshot = new Snapshot(id, started, "desktop", desktopWindow, null, null, desktopFrame, null);
                var desktopResult = new Dictionary<string, object?>
                {
                    ["computerId"] = _computerId, ["observationId"] = id, ["windowId"] = "desktop",
                    ["scope"] = "desktop", ["window"] = desktopWindow, ["foregroundWindow"] = foregroundWindow,
                    ["dpi"] = desktopWindow.GetProperty("dpi"), ["mode"] = "image", ["degraded"] = desktopDegraded,
                    ["image"] = desktopFrame.Image
                };
                var desktopDiff = new Dictionary<string, object?> { ["from"] = diffDesktop };
                if (diffDesktop != null) desktopResult["diff"] = desktopDiff;
                if (keyframesDesktop || diffDesktop != null)
                    AddVisualDetails(desktopSnapshot, previous, false, keyframesDesktop, diffDesktop != null, desktopResult, desktopDiff, desktopFiles, desktopDegraded, ct);
                var desktopJson = Json(desktopResult);
                lock (_gate)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_disposed || _generation != version || desktopSnapshot.Expired)
                        throw new ApiException("stale_observation", "Observation invalidated before delivery.");
                    _latest = _baseline = desktopSnapshot;
                    TrackFiles(desktopFiles);
                    desktopFiles.Clear();
                }
                return desktopJson;
            }
            finally { foreach (string file in desktopFiles) DeleteFile(file); }
        }
        string mode = Text(p, "mode") ?? "auto";
        bool annotate = Flag(p, "annotate"), keyframes = Flag(p, "keyframes");
        string? diffFrom = Text(p, "diffFrom");
        var window = await WindowAsync(ct).ConfigureAwait(false);
        string windowId = window.GetProperty("windowId").GetString()!;
        string? selector = p.TryGetProperty("selector", out var sel) ? ComputerProtocol.Digest(sel) : null;
        if (previous?.WindowId != windowId || diffFrom != null && previous?.Id != diffFrom) previous = null;

        List<object> degraded = [];
        ElementList? tree = null;
        DateTimeOffset? treeAt = null;
        if (mode != "image" || annotate)
        {
            try
            {
                tree = await ReadTreeAsync(p, windowId, ct).ConfigureAwait(false);
                treeAt = DateTimeOffset.UtcNow;
            }
            catch (ApiException ex) when (mode != "tree" && ex.Code is "uia_unavailable" or "timeout" or "element_not_found" or "stale_element")
            {
                degraded.Add(new { channel = "tree", code = ex.Code, message = ex.Message });
            }
        }
        bool needsImage = mode is "both" or "image" || annotate || keyframes ||
            mode == "auto" && (tree == null || tree.Truncated || !HasWorkspaceSemantics(tree, selector != null) ||
                               p.TryGetProperty("crop", out _) || Flag(p, "clientOnly"));
        var files = new List<string>();
        try
        {
            Frame? frame = null;
            if (needsImage)
            {
                try { frame = await CaptureAsync(p, id, window, tree != null, files, ct).ConfigureAwait(false); }
                catch (ApiException ex) when (tree != null && mode != "image" &&
                    ex.Code is "capture_unsupported" or "capture_unavailable" or "capture_too_large" or "attachment_unavailable")
                {
                    degraded.Add(new { channel = "image", code = ex.Code, message = ex.Message });
                    // A failed Worker call retires its element handles. Rebuild the UIA fallback before exposing it.
                    tree = await ReadTreeAsync(p, windowId, ct).ConfigureAwait(false);
                    treeAt = DateTimeOffset.UtcNow;
                }
            }

            var snapshot = new Snapshot(id, started, windowId, window, tree, treeAt, frame, selector);
            var result = new Dictionary<string, object?>
            {
                ["computerId"] = _computerId, ["observationId"] = id, ["windowId"] = windowId,
                ["scope"] = "selected", ["window"] = window, ["dpi"] = window.GetProperty("dpi"),
                ["mode"] = tree == null ? "image" : frame == null ? "tree" : "both",
                ["degraded"] = degraded
            };
            var diff = new Dictionary<string, object?> { ["from"] = diffFrom };
            if (diffFrom != null) result["diff"] = diff;
            if (tree != null) result["tree"] = TreeView(snapshot, previous, diffFrom != null, diff);
            if (frame != null)
            {
                result["image"] = frame.Image;
                if (annotate || keyframes || diffFrom != null)
                    AddVisualDetails(snapshot, previous, annotate, keyframes, diffFrom != null, result, diff, files, degraded, ct);
            }
            CheckWindow(window, await WindowAsync(ct, verify: true).ConfigureAwait(false));
            var json = Json(result);
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                if (_disposed || _generation != version || snapshot.Expired)
                    throw new ApiException("stale_observation", "Observation invalidated before delivery.");
                _latest = _baseline = snapshot;
                TrackFiles(files);
                files.Clear();
            }
            return json;
        }
        finally { foreach (string file in files) DeleteFile(file); }
    }
}
