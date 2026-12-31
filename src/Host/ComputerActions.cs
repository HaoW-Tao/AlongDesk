using System.Text.Json;
using static AlongDesk.ComputerProtocol;

namespace AlongDesk;

internal sealed partial class ComputerSession
{
    private static void ValidateAction(string method, JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object) throw new ArgumentException("params must be an object.");
        switch (method)
        {
            case "window.wait": case "element.wait": ValidateWait(method, p); break;
            case "window.select": p.Only("windowId"); p.Id("windowId"); break;
            case "window.set": p.Only("state", "bounds"); break;
            case "process.launch":
                p.Only("executable", "arguments", "workingDirectory", "profileName", "profileRedirectTemp", "redirectUserProfile", "elevated", "allowExistingInstance", "captureOutput", "waitSeconds", "environment");
                _ = p.Bool("elevated");
                Executable(p.Text("executable"));
                if (p.Int("waitSeconds") is < 1 or > 45)
                    throw new ArgumentException("waitSeconds must be 1..45.");
                _ = p.Bool("captureOutput");
                break;
            case "element.invoke": case "element.select": case "element.toggle": case "element.expand": case "element.collapse":
                p.Only("elementId"); p.Id("elementId"); break;
            case "element.setValue":
                p.Only("elementId", "value");
                p.Id("elementId");
                if (p.Text("value") == null) throw new ArgumentException("value is required.");
                break;
            case "input.press": case "input.keyDown": case "input.keyUp": case "input.type":
            case "input.mouseDown": case "input.mouseUp": case "input.click": case "input.hover":
            case "input.scroll": case "input.drag": case "input.move":
                if (method == "input.type" && p.Text("text") == null) throw new ArgumentException("text is required.");
                if (method is "input.press" or "input.keyDown" or "input.keyUp")
                {
                    if (p.Int("scanCode") is int scan)
                    {
                        if (p.Field("key") != null || scan is < 1 or > 127) throw new ArgumentException("Expected key or scanCode (1..127).");
                    }
                    else p.Id("key");
                }
                if (p.Field("renew") != null && method is not ("input.keyDown" or "input.mouseDown"))
                    throw new ArgumentException("Only held inputs can be renewed.");
                if (p.Field("holdMs") != null && method is not ("input.keyDown" or "input.mouseDown"))
                    throw new ArgumentException("Use durationMs for a single action.");
                break;
            default: throw new ArgumentException("Unknown managed action.");
        }
    }

    private static void ValidateWait(string method, JsonElement args)
    {
        if ((args.Int("timeoutSeconds") ?? 15) is < 1 or > 90)
            throw new ArgumentException("timeoutSeconds must be 1..90.");
        switch (method)
        {
            case "element.wait":
                args.Only("selector", "filter", "timeoutSeconds", "maxNodes", "maxDepth", "windowId");
                if (args.Field("windowId") != null) args.Id("windowId");
                _ = ElementQuery.Parse(args);
                if (args.Text("filter") is not (null or "interactive" or "all") ||
                    args.Int("maxNodes") is < 1 or > 4096 || args.Int("maxDepth") is < 0 or > 16)
                    throw new ArgumentException("Invalid element wait filter.");
                break;
            case "window.wait":
                args.Only("processId", "titleContains", "maxResults", "timeoutSeconds", "requireForeground");
                if (args.Field("processId") is null && string.IsNullOrWhiteSpace(args.Text("titleContains")) ||
                    args.Int("processId") is < 1 || args.Int("maxResults") is < 1 or > 128)
                    throw new ArgumentException("Invalid window wait filter.");
                _ = args.Bool("requireForeground");
                break;
            default: throw new ArgumentException("Only window.wait and element.wait are supported.");
        }
    }

    private static void ValidateAfter(JsonElement after)
    {
        after.Only("includeDocumentText", "scope", "mode", "filter", "selector", "maxNodes", "maxDepth", "source", "clientOnly", "crop", "maxWidth", "maxHeight",
            "processId", "titleContains", "maxResults", "diffFrom", "annotate", "keyframes", "wait", "check", "requireChange");
        ComputerObservation.Validate(after);
        if (after.Field("wait") is { } wait)
        {
            wait.Only("method", "params");
            ValidateWait(wait.Id("method"), wait.RequireObject("params"));
        }
        if (after.Field("check") is { } check)
        {
            check.Only("windowId", "titleContains", "name", "automationId", "value", "toggleState", "selected", "focused", "enabled");
            if (!check.EnumerateObject().Any()) throw new ArgumentException("Empty check.");
            foreach (var f in check.EnumerateObject())
            {
                if (f.Name is "enabled" or "focused" or "selected") _ = check.Bool(f.Name);
                else _ = check.Text(f.Name);
                if (f.Name is not ("windowId" or "titleContains") &&
                    (after.Field("selector") == null || after.Text("scope") == "windows" || after.Text("mode") == "image"))
                    throw new ArgumentException("Use a selected tree with a unique selector for a control check.");
            }
        }
        if (after.Bool("requireChange") == true && after.Field("check") == null && after.Field("wait") == null)
            throw new ArgumentException("requireChange needs check or wait.");
    }

    private static bool WindowMatches(JsonElement w, JsonElement check) =>
        (check.Field("processId") is not { } pid || w.Field("processId")?.GetUInt32() == pid.GetUInt32()) &&
        (!check.Flag("requireForeground") || w.Flag("foreground")) &&
        (check.Text("windowId") is not { } id || w.Text("windowId") == id) &&
        (check.Text("titleContains") is not { } title || w.Text("title")?.Contains(title, StringComparison.OrdinalIgnoreCase) == true);

    internal static bool PossiblyTrimmed(string name, JsonElement field) =>
        field.ValueKind == JsonValueKind.String && field.GetString()!.Length >=
            (name switch { "name" => 128, "value" => 256, "automationId" => 96, _ => int.MaxValue });

    private static bool? Match(JsonElement snapshot, JsonElement check)
    {
        if (snapshot.Field("windows") is { } windows)
            return windows.EnumerateArray().Any(w => WindowMatches(w, check)) ? true : snapshot.Flag("truncated") ? null : false;
        if (snapshot.Field("window") is not { } window) return null;
        if (!WindowMatches(window, check)) return false;
        foreach (var prop in check.EnumerateObject())
        {
            if (prop.Name is "windowId" or "titleContains") continue;
            if (snapshot.Field("tree")?.Field("elements") is not { } elements || elements.GetArrayLength() != 1 ||
                elements[0].Field(prop.Name) is not { } actual || PossiblyTrimmed(prop.Name, actual)) return null;
            if (!JsonElement.DeepEquals(actual, prop.Value)) return false;
        }
        return true;
    }

    private static JsonElement? MergeExpect(JsonElement? outer, JsonElement? local)
    {
        if (outer is null || local is null) return local ?? outer;
        if (outer.Value.ValueKind != JsonValueKind.Object || local.Value.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Expected an object for preconditions.");
        var combined = outer.Value.EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
        foreach (var field in local.Value.EnumerateObject())
        {
            if (combined.TryAdd(field.Name, field.Value)) continue;
            if (field.Name is "receiver" or "focused")
                combined[field.Name] = MergeExpect(combined[field.Name], field.Value)!.Value;
            else if (!JsonElement.DeepEquals(combined[field.Name], field.Value))
                throw new ArgumentException($"Conflicting expect.{field.Name}.");
        }
        return Json(combined);
    }

    private ComputerObservation.ActionPlan[] Plan(JsonElement p, out int delay)
    {
        var observation = p.Text("observationId");
        var expect = p.Field("expect");
        delay = 0;
        if (p.Field("steps") is not { } steps)
        {
            if (p.Field("stepDelayMs") != null) throw new ArgumentException("stepDelayMs requires steps.");
            string method = p.Id("method");
            if (method is "window.wait" or "element.wait") throw new ArgumentException("Use steps or after.wait.");
            return [Prepare(method, p.RequireObject("params"), expect, false, false, false)];
        }
        if (p.Field("method") != null || p.Field("params") != null ||
            steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() is < 1 or > 16)
            throw new ArgumentException("Specify 1..16 steps instead of method and params.");
        delay = p.Int("stepDelayMs") ?? 40;
        if (delay is < 0 or > 2000) throw new ArgumentException("stepDelayMs must be 0..2000.");
        var plans = new ComputerObservation.ActionPlan[steps.GetArrayLength()];
        int i = 0;
        bool afterWindowWait = false;
        foreach (var step in steps.EnumerateArray())
        {
            step.Only("method", "params", "expect");
            var local = step.Field("expect");
            string stepMethod = step.Id("method");
            plans[i] = Prepare(stepMethod, step.RequireObject("params"),
                i == 0 ? MergeExpect(expect, local) : local, i + 1 < plans.Length, i > 0, afterWindowWait);
            if (stepMethod == "window.wait") afterWindowWait = true;
            i++;
        }
        return plans;

        ComputerObservation.ActionPlan Prepare(string method, JsonElement args, JsonElement? guard, bool keep, bool subsequent, bool waitedWindow)
        {
            ValidateAction(method, args);
            if (method is "window.wait" or "element.wait" && !_features.Contains("stepWait") ||
                guard?.Field("receiver") != null && !_features.Contains("desktopReceiver") ||
                guard?.Field("focused") is { ValueKind: JsonValueKind.Object } && !_features.Contains("focusSpecGuard"))
                throw new ApiException("version_mismatch", "Worker lacks the requested step capability.");
            return _view!.PlanAction(method, args, observation, guard, keep, subsequent, waitedWindow);
        }
    }

    // Publish the token before the command can reach either Worker transport.
    private string BeginStep(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_state != "running" || _takeover || _controlling) throw new ApiException("busy", "Task interrupted.");
        return _step = Guid.NewGuid().ToString("N");
    }

    private async Task<WorkerResult> ReadAsync(string method, object args, CancellationToken ct)
    {
        if (_active == null) return await _client.CallWorkerAsync(method, args, ct);
        var fields = args as Dictionary<string, JsonElement> ??
            (args is JsonElement e ? e : Json(args)).EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
        lock (_gate) fields["_managedStep"] = Json(BeginStep(ct));
        try { return await _client.CallWorkerAsync(method, fields, ct); }
        finally { lock (_gate) _step = null; }
    }

    private async Task<bool?> BaselineAsync(JsonElement after, CancellationToken ct)
    {
        if (!after.Flag("requireChange")) return null;
        var wait = after.Field("wait");
        var check = after.Field("check");
        var filter = check != null ? after : wait!.Value.GetProperty("params");
        if (after.Text("scope") == "windows" && check != null || check == null && wait?.Text("method") == "window.wait")
        {
            var args = filter.EnumerateObject().Where(x => x.Name is "processId" or "titleContains" or "maxResults")
                .ToDictionary(x => x.Name, x => x.Value);
            var before = (await ReadAsync("window.list", args, ct)).Result;
            return Match(before, check ?? filter);
        }
        var known = _view!.Baseline(after, out string? windowId);
        if (known.HasValue || windowId == null || filter.Field("selector") == null || !_features.Contains("interactiveUia"))
            return known;
        var probe = filter.EnumerateObject().Where(x => x.Name is "selector" or "maxDepth" or "maxNodes" or "check")
            .ToDictionary(x => x.Name, x => x.Value);
        probe["windowId"] = Json(windowId);
        var result = (await ReadAsync("element.check", probe, ct)).Result;
        return result.Field("matched")?.GetBoolean();
    }

    internal static string Verification(bool? before, bool? after, bool requireChange) => after switch
    {
        false => "unmatched",
        true when !requireChange || before == false => "matched",
        true when before == true => "unmatched",
        _ => "unknown"
    };

    private static bool? MatchWait(JsonElement view, JsonElement wait, JsonElement options)
    {
        var args = wait.GetProperty("params");
        if (wait.Text("method") == "window.wait")
        {
            if (view.Field("windows") is { } windows)
                return windows.EnumerateArray().Any(w => WindowMatches(w, args)) ? true :
                    view.Flag("truncated") || options.Field("processId") != null || options.Field("titleContains") != null ? null : false;
            if (view.Field("foregroundWindow") is { } fg && WindowMatches(fg, args)) return true;
            return view.Field("window") is { } w && WindowMatches(w, args) ? true : null;
        }
        if (view.Field("tree")?.Field("elements") is not { } elements) return null;
        if (options.Field("selector") is { } sel)
            return JsonElement.DeepEquals(sel, args.GetProperty("selector")) ? elements.GetArrayLength() == 1 : null;
        var selector = ElementQuery.Parse(args);
        bool completeTree = view.GetProperty("tree").Flag("complete");
        if (!completeTree && (selector.Ancestor != null || selector.Index != null)) return null;
        var parsed = elements.Deserialize<ElementInfo[]>(Protocol.Json) ?? [];
        var byId = completeTree ? parsed.ToDictionary(x => x.ElementId) : null;
        int hits = parsed.Count(e => ElementQuery.Matches(selector, e, ComputerObservation.Ancestors(e, byId)));
        return selector.Index is int idx ? (hits > idx ? true : completeTree ? false : null) : (hits > 0 ? true : completeTree ? false : null);
    }

    private async Task<JsonElement> ActAsync(string op, JsonElement p, CancellationToken ct, CancellationToken caller)
    {
        long deadline = Environment.TickCount64 + OperationSeconds * 1000L;
        bool batch = p.Field("steps") != null;
        string? method = batch ? "steps" : null;
        string dispatch = "not_sent", verification = "unknown";
        object? result = null;
        JsonElement? error = null;
        JsonElement after = Json(new { status = "skipped" });
        bool? before = null, matchedAfter = null;
        JsonElement Receipt(string state) => Json(new { computerId = Id, operationId = op, method, state, dispatch,
            result, error, after, verification, matchedBefore = before, matchedAfter,
            verificationReason = matchedAfter == true && verification == "unknown" ? "baseline_incomplete" : null,
            next = state == "running" ? "computer.status" : dispatch is "unknown" or "partial" || error != null || after.Text("status") == "error"
                ? "inspect_before_retry" : verification == "matched" ? "continue" : "check_result" });
        try
        {
            p.Only("computerId", "operationId", "method", "params", "steps", "stepDelayMs", "observationId", "expect", "after", "_connection");
            var follow = p.Field("after");
            if (follow.HasValue) ValidateAfter(follow.Value);
            var plans = Plan(p, out int delay);
            method ??= plans[0].Method;
            List<object>? results = batch ? [] : null;
            bool dispatched = false;
            void Publish(int? active = null, int? halted = null, string? evidence = null)
            {
                if (results != null)
                {
                    int next = active + 1 ?? (halted.HasValue && evidence != "not_sent" ? halted.Value + 1 : results.Count);
                    var progress = new Dictionary<string, object>
                    {
                        ["totalSteps"] = plans.Length, ["completedSteps"] = results.Count,
                        ["notSentFromStep"] = next, ["stepResults"] = results
                    };
                    if (active.HasValue) progress["inFlightStep"] = active.Value;
                    if (halted.HasValue)
                    {
                        progress["haltedAtStep"] = progress["failedStep"] = halted.Value;
                        progress["haltStepDispatch"] = evidence!;
                    }
                    result = progress;
                }
                _receipts[op] = Receipt("running");
            }

            for (int i = 0; i < plans.Length; i++)
            {
                var step = plans[i];
                bool started = false;
                try
                {
                    if (i == 0)
                    {
                        await VerifyAsync(ct);
                        if (follow is { } options) before = await BaselineAsync(options, ct);
                    }
                    else if (delay > 0) await Task.Delay(delay, ct);
                    step.PrepareStep(deadline);
                    lock (_gate)
                    {
                        if (i == 0) caller.ThrowIfCancellationRequested();
                        step.Fields["_managedStep"] = Json(BeginStep(ct));
                        if (i == 0) _view!.Invalidate();
                        started = true;
                        if (!step.Waiting)
                        {
                            _released = false;
                            dispatch = dispatched ? "partial" : "unknown";
                        }
                        Publish(active: i);
                    }
                    // A detached CLI must not abandon a named write. Control owns cancellation.
                    var reply = (await _client.CallWorkerAsync(step.Method, step.Fields, CancellationToken.None)).Result;
                    string evidence = step.Waiting ? "not_sent" : reply.Text("dispatch") ??
                        (reply.Flag("alreadySatisfied") ? "not_sent" : "dispatched");
                    dispatched |= evidence != "not_sent";
                    dispatch = dispatched ? "dispatched" : "not_sent";
                    if (batch) results!.Add(new { step = i, method = step.Method, dispatch = evidence, result = reply });
                    else result = reply;
                    lock (_gate)
                    {
                        _step = null;
                        if (step.Method == "window.select") _window = step.Fields["windowId"].GetString();
                        else if (step.Method == "window.wait" && i + 1 < plans.Length && _window != null &&
                                 reply.Field("windows") is { ValueKind: JsonValueKind.Array } waitedWins &&
                                 waitedWins.GetArrayLength() > 0 && waitedWins[0].Text("windowId") is { } waitedWinId)
                            _window = waitedWinId;
                        if (reply.Field("input") is { } input)
                        {
                            _input = input;
                            _held = input.Field("held")?.GetArrayLength() > 0;
                            _released = reply.Flag("inputReleased");
                        }
                        else if (step.Method is "input.keyDown" or "input.mouseDown") _held = true;
                        Publish();
                    }
                }
                catch (Exception ex)
                {
                    string evidence = !started || step.Waiting ? "not_sent" : (ex as ApiException)?.Dispatch ?? "unknown";
                    dispatch = dispatched ? "partial" : evidence;
                    error = Error(ex);
                    lock (_gate)
                    {
                        _step = null;
                        Publish(halted: i, evidence: evidence);
                    }
                    break;
                }
            }
            if (follow is { } read && (error == null || dispatch == "partial"))
            {
                JsonElement? waited = null;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var wait = read.Field("wait");
                    if (wait is { } condition)
                    {
                        var args = condition.GetProperty("params").EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
                        var plan = new ComputerObservation.ActionPlan(condition.Id("method"), args);
                        plan.PrepareStep(deadline);
                        if (plan.Method == "element.wait" && _features.Contains("stepWait")) args["_keepManagedObservation"] = Json(true);
                        waited = (await ReadAsync(plan.Method, args, ct)).Result;
                    }
                    ct.ThrowIfCancellationRequested();
                    var readFields = read.EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
                    if (read.Field("check") != null || wait != null) readFields.Remove("diffFrom");
                    var view = await _view!.ObserveAsync(Json(readFields), ct);
                    if (view.Text("windowId") is { } observedWin && observedWin != "desktop")
                        lock (_gate) _window = observedWin;
                    ct.ThrowIfCancellationRequested();
                    var fields = view.EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
                    fields["status"] = Json("ok");
                    if (waited.HasValue) fields["waitResult"] = waited.Value;
                    after = Json(fields);
                    matchedAfter = read.Field("check") is { } check ? Match(view, check) :
                        wait.HasValue ? MatchWait(view, wait.Value, read) : null;
                    verification = Verification(before, matchedAfter, read.Flag("requireChange"));
                }
                catch (Exception ex) { _view!.Invalidate(); after = Json(new { status = "error", error = Error(ex), waitResult = waited }); }
            }
        }
        catch (Exception ex)
        {
            error = Error(ex);
        }
        lock (_gate)
        {
            _completed.Enqueue(op);
            while (_completed.Count > 16) _receipts.Remove(_completed.Dequeue());
            return _receipts[op] = Receipt("finished");
        }
    }
}

internal sealed partial class ComputerObservation
{
    internal static ElementInfo[] Ancestors(ElementInfo e, Dictionary<string, ElementInfo>? nodes)
    {
        if (nodes == null) return [];
        List<ElementInfo> chain = [];
        while (e.ParentId is { } id && nodes.TryGetValue(id, out var parent)) { chain.Add(parent); e = parent; }
        chain.Reverse();
        return chain.ToArray();
    }

    internal bool? Baseline(JsonElement after, out string? windowId)
    {
        windowId = null;
        lock (_gate)
        {
            if (_latest is not { Expired: false } prior) return null;
            JsonElement filter = after.Field("check") != null ? after : after.GetProperty("wait").GetProperty("params");
            if (filter.Field("check") is { } windowCheck)
            {
                if (windowCheck.Text("windowId") is { } id && id != prior.WindowId ||
                    windowCheck.Text("titleContains") is { } title && prior.Window.Text("title")?.Contains(title, StringComparison.OrdinalIgnoreCase) != true) return false;
                if (windowCheck.EnumerateObject().All(x => x.Name is "windowId" or "titleContains")) return true;
            }
            if (prior.WindowId == "desktop") return null;
            windowId = prior.WindowId;
            if (filter.Field("selector") == null || prior.Tree is not { Complete: true } tree) return null;
            var selector = ElementQuery.Parse(filter);
            var nodes = tree.Elements.ToDictionary(x => x.ElementId);
            var matching = tree.Elements.Where(e => ElementQuery.Matches(selector, e, Ancestors(e, nodes))).ToArray();
            int index = selector.Index ?? 0;
            if (index >= matching.Length) return false;
            if (selector.Index == null && matching.Length != 1) return null;
            if (after.Field("check") is not { } check) return true;
            var item = Json(matching[index]);
            foreach (var prop in check.EnumerateObject())
            {
                if (prop.Name is "windowId" or "titleContains") continue;
                if (item.Field(prop.Name) is not { } actual || ComputerSession.PossiblyTrimmed(prop.Name, actual)) return null;
                if (!JsonElement.DeepEquals(actual, prop.Value)) return false;
            }
            return true;
        }
    }
}
