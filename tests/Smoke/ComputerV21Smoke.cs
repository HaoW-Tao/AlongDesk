using System.Text.Json;
using AlongDesk;
using static AlongDesk.ComputerProtocol;

internal static class ComputerV21Smoke
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task Reject(Task task, string code)
    {
        try { await task; }
        catch (ApiException e) when (e.Code == code) { return; }
        throw new Exception("Expected " + code);
    }

    private static async Task Receivers()
    {
        DesktopReceiver receiver = new();
        ReceiverWindow a = new("a", 1), b = new("b", 2, "Save As", "dialog"), c = new("popup", 2);
        ReceiverWindow? current = a;
        int elapsed = 0, activate = -1;
        Task Delay(int ms, CancellationToken _)
        {
            elapsed += ms;
            if (elapsed == activate) current = b;
            return Task.CompletedTask;
        }
        Task<ReceiverWindow> Settle(JsonElement? spec = null) =>
            receiver.SettleAndVerifyKeyboardAsync(() => current, spec, Delay, default);

        receiver.Anchor(a, "observed_foreground");
        current = c;
        await Reject(Settle(), "focus_changed");
        current = a;
        receiver.AfterPointer(b, a);
        activate = 45;
        Check(await Settle() == b && elapsed == 45, "R02 pending activation");
        receiver.AfterKeyPress(b);
        Check(await Settle() == b && elapsed == 45, "R04 same window transition");
        await Reject(Settle(Json(new { processId = 1 })), "precondition_failed");
        await Settle(Json(new { processId = 2, titleContains = "save", className = "dialog" }));
        receiver.AfterPointer(a, b);
        current = c;
        await Reject(Settle(), "focus_changed");
        Check(elapsed == 45 && receiver.State == ReceiverState.Unknown, "R03 modal must stop immediately");
        elapsed = 0;
        activate = -1;
        current = a;
        receiver.Anchor(a, "observed_foreground");
        receiver.AfterPointer(b, a);
        await Reject(Settle(), "focus_changed");
        Check(elapsed == 150, "R02 activation timeout");
        receiver.Anchor(b, "window_wait");
        current = null;
        await Reject(Settle(), "focus_changed"); // W03 disappeared between wait and send
        current = b;
        int sent = 0;
        bool allowed = true;
        Task Send(NativeDesktop.Input[] _, string __, bool ___, CancellationToken ____)
        {
            sent++;
            return Task.CompletedTask;
        }
        InputSession input = new(Send, Send, () =>
        {
            if (!allowed) throw new ApiException("app_not_allowed", "fixture");
            receiver.VerifyContinuingKeyboard(current);
        });
        var key = new InputKey(65, 30, false, false);
        await input.KeyDownAsync(key, "sendInput", false, default);
        current = c;
        await Reject(input.SendAsync([key.Event(false)], "sendInput", default), "focus_changed");
        allowed = false;
        await Reject(input.SendAsync([key.Event(false)], "rdp", default), "app_not_allowed");
        Check(await input.ReleaseAllAsync() && sent == 2, "R05-R07 receiver rejection or release");
    }

    internal static async Task RunAsync(MockHost mock, ComputerSessions sessions, string computerId,
        Func<string, object, Task<JsonElement>> call, Func<Task<JsonElement>> observe, CancellationToken ct)
    {
        await Receivers();
        Check(!VirtualDesktopHelper.TryGetStatus(IntPtr.Zero, out _, out var desktopId) && desktopId == null, "Invented virtual desktop ID");
        var hostOnly = EffectiveFeatures([]);
        Check(hostOnly.Contains("hostImageProbe") && hostOnly.Contains("virtualDesktopSummon") &&
            !hostOnly.Contains("focusSpecGuard") && !hostOnly.Contains("treeFocusDigest"), "feature negotiation");
        foreach (var (before, after, change, expected) in new (bool?, bool?, bool, string)[] {
            (false,true,true,"matched"), (true,true,true,"unmatched"), (null,true,true,"unknown"),
            (null,false,true,"unmatched"), (true,null,false,"unknown"), (null,true,false,"matched"), (false,false,false,"unmatched") })
            Check(ComputerSession.Verification(before, after, change) == expected, "verification truth table");

        var original = mock.WorkerHandler!;
        var window = new { method = "window.wait", @params = new { titleContains = "mock" } };
        var wait = new { method = "element.wait", @params = new { selector = new { automationId = "save" } } };
        var press = new { method = "input.press", @params = new { key = "A" } };
        var invoke = new { method = "element.invoke", @params = new { elementId = "button" } };
        Task<JsonElement> Cancel(string operationId) => call("computer.control", new { computerId, operationId, action = "cancel" });
        Task<JsonElement> Run(string operationId, string observationId, object[] steps, int stepDelayMs = 0) =>
            call("computer.act", new { computerId, operationId, observationId, steps, stepDelayMs });
        async Task<string> Observe() => (await observe()).Id("observationId");
        static void Halt(JsonElement receipt, int index, string dispatch, string evidence)
        {
            var progress = receipt.GetProperty("result");
            Check(receipt.Text("dispatch") == dispatch && progress.Text("haltStepDispatch") == evidence &&
                progress.GetProperty("completedSteps").GetInt32() == index && progress.GetProperty("stepResults").GetArrayLength() == index &&
                progress.GetProperty("haltedAtStep").GetInt32() == index && progress.Field("inFlightStep") == null &&
                progress.GetProperty("notSentFromStep").GetInt32() == index + (evidence == "not_sent" ? 0 : 1), receipt.ToString());
        }

        int probes = 0, effects = 0, typed = 0;
        var acknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        mock.WorkerHandler = (method, args) =>
        {
            switch (method)
            {
                case "window.wait":
                    Check(args.Flag("requireForeground") && args.Text("_managedStep") != null, "W01 foreground default or token");
                    acknowledged.TrySetResult();
                    return new { windows = new[] { new { windowId = "fixture:window" } } };
                case "element.wait":
                    Check(args.Flag("_keepManagedObservation"), "U06 destructive wait");
                    return new { matched = true };
                case "element.check":
                    Check(args.GetProperty("selector").GetProperty("ancestor").Text("automationId") == "Settings", "lost ancestor");
                    probes++;
                    return new ElementCheckResult(true, true, 1, "ok");
                case "element.find":
                    return new ElementInfo { WindowId = "fixture:window", ElementId = "on", Bounds = new(1, 1, 1, 1), ToggleState = "on", Enabled = true };
                case "element.invoke":
                    effects++;
                    acknowledged.TrySetResult();
                    return new { dispatch = "dispatched" };
                case "input.press":
                    effects++;
                    throw new ApiException("worker_connection_lost", "fixture lost the write response");
                case "input.type":
                    if (args.GetProperty("expect").Field("focused") is { } focus)
                    {
                        Check(focus.Int("controlType") == 50004 && focus.Flag("editable"), "focus normalization");
                        if (focus.Text("automationId") != (typed == 0 ? "first" : "second"))
                            throw new ApiException("focus_changed", "Edit changed") { Dispatch = "not_sent" };
                        typed++;
                        return new { dispatch = "dispatched" };
                    }
                    var receiver = args.GetProperty("expect").GetProperty("receiver");
                    Check(receiver.Text("titleContains") == "mock" && receiver.GetProperty("processId").GetInt32() == 42, "merged receiver");
                    return new { dispatch = "dispatched" };
                default: return original(method, args);
            }
        };
        try
        {
            var guarded = new { method = "input.type", @params = new { text = "text" },
                expect = new { focused = new { automationId = "first", controlType = "eDiT", editable = true } } };
            var malformed = await Run("bad-focus", await Observe(), [guarded, new { guarded.method, guarded.@params,
                expect = new { focused = new { controlType = "Typo" } } }]);
            Check(malformed.Field("error")?.Text("code") == "invalid_request" && typed == 0, "late focus validation");
            var drift = await Run("focus-drift", await Observe(), [guarded, guarded]);
            Halt(drift, 1, "partial", "not_sent");
            Check(typed == 1 && drift.GetProperty("error").Text("code") == "focus_changed", "same-window drift");
            var blocked = await call("computer.act", new { computerId, operationId = "focus-blocked", observationId = await Observe(),
                guarded.method, guarded.@params, guarded.expect });
            Check(blocked.Text("dispatch") == "not_sent" && blocked.GetProperty("error").Text("code") == "focus_changed" && typed == 1,
                "single focus rejection");
            var selector = new { automationId = "AlreadyOn", ancestor = new { automationId = "Settings" } };
            var same = await call("computer.act", new { computerId, operationId = "unchanged", observationId = await Observe(),
                steps = new object[] { window, wait, invoke },
                after = new { mode = "tree", selector, check = new { toggleState = "on" }, requireChange = true } });
            Check(same.Flag("matchedBefore") && same.Flag("matchedAfter") && same.Text("verification") == "unmatched" &&
                probes == 1 && effects == 1, "U02/U04 " + same);
            var type = new { method = "input.type", @params = new { text = "x" }, expect = new { receiver = new { processId = 42 } } };
            var merge = await call("computer.act", new { computerId, operationId = "merge", observationId = await Observe(),
                expect = new { receiver = new { titleContains = "mock" } }, steps = new[] { type } });
            Check(merge.Text("dispatch") == "dispatched", "merge " + merge);
            var conflict = await call("computer.act", new { computerId, operationId = "conflict", observationId = await Observe(),
                expect = new { receiver = new { processId = 43 } }, steps = new[] { type } });
            Check(conflict.Field("error")?.Text("code") == "invalid_request", "receiver conflict");
            var invalid = await Run("invalid-batch", await Observe(), [invoke, new { method = "element.wait", @params = new { } }]);
            Check(invalid.Field("error")?.Text("code") == "invalid_request" && effects == 1, "late validation allowed earlier write");
            var transient = await call("computer.act", new { computerId, operationId = "transient", observationId = await Observe(),
                method = "element.invoke", @params = new { elementId = "button" },
                after = new { scope = "windows", wait = new { method = "window.wait", @params = new { titleContains = "gone", requireForeground = true } } } });
            Check(transient.Field("after")?.Field("waitResult") != null && transient.Field("matchedAfter")?.GetBoolean() == false &&
                transient.Text("verification") == "unmatched", "a transient wait hit was mistaken for a lasting result");
            Halt(await Run("lost", await Observe(), [window, press]), 1, "unknown", "unknown");
            Halt(await Run("lost-partial", await Observe(), [invoke, press]), 1, "partial", "unknown");

            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string observation = await Observe();
            mock.BeforeDispatchAsync = async r =>
            {
                if (r.Method != "session.status") return;
                start.TrySetResult();
                await release.Task.WaitAsync(ct);
            };
            var beforeFirst = Run("before-first", observation, [invoke]);
            await start.Task.WaitAsync(ct);
            mock.BeforeDispatchAsync = null;
            // Interrupt synchronously while the only VerifyAsync is still blocked.
            sessions.Interrupt(takeover: true);
            release.SetResult();
            Halt(await beforeFirst, 0, "not_sent", "not_sent");
            sessions.Interrupt(takeover: false);

            foreach (string op in new[] { "delay-write", "delay-read", "delay-takeover" })
            {
                int cancels = mock.Cancels;
                acknowledged = new(TaskCreationOptions.RunContinuationsAsynchronously);
                object[] steps = [op == "delay-read" ? window : invoke, press];
                var obs = await Observe();
                var running = Run(op, obs, steps, 2000);
                await acknowledged.Task.WaitAsync(ct);
                JsonElement live;
                do { live = await Run(op, obs, steps, 2000); }
                while (live.Field("result")?.GetProperty("completedSteps").GetInt32() != 1 && !running.IsCompleted);
                Check(live.Text("state") == "running" && live.GetProperty("result").Field("inFlightStep") == null, "B02 missing live prefix");
                if (op == "delay-takeover") sessions.Interrupt(takeover: true);
                else await Cancel(op);
                var receipt = await running;
                Halt(receipt, 1, op == "delay-read" ? "not_sent" : "partial", "not_sent");
                Check(cancels == mock.Cancels && JsonElement.DeepEquals(receipt, await Run(op, obs, steps, 2000)), "B05/B08 unscoped cancel or replay");
                if (op == "delay-takeover") sessions.Interrupt(takeover: false);
            }

            var pending = new { method = "window.wait", @params = new { titleContains = "pending" } };
            int waits = mock.Waits, stops = mock.Stops, initialCancels = mock.Cancels;
            var waiting = Run("pending-batch", await Observe(), [pending, invoke]);
            while (Volatile.Read(ref mock.Waits) == waits && !waiting.IsCompleted) await Task.Delay(5, ct);
            var liveReceipt = (await call("computer.status", new { computerId, operationId = "pending-batch" })).GetProperty("receipt");
            Check(liveReceipt.GetProperty("result").GetProperty("inFlightStep").GetInt32() == 0, "missing in-flight step");
            await Cancel("pending-batch");
            Halt(await waiting, 0, "not_sent", "not_sent");
            Check(mock.Cancels == initialCancels + 1 && mock.Stops == stops && probes == 1, "W02 duplicate cancel, stop or redundant probe");
            var clipped = new ComputerObservation.ActionPlan("window.wait", new() { ["timeoutSeconds"] = Json(90) });
            clipped.PrepareStep(Environment.TickCount64 + 5500);
            Check(clipped.Fields["timeoutSeconds"].GetInt32() == 5, "wait exceeded total budget");
            try { clipped.PrepareStep(Environment.TickCount64); throw new Exception("expired wait accepted"); }
            catch (TimeoutException) { }
            var expired = new ComputerObservation.ActionPlan("input.click", [], System.Diagnostics.Stopwatch.GetTimestamp() -
                121 * System.Diagnostics.Stopwatch.Frequency);
            try { expired.PrepareStep(Environment.TickCount64 + 5000); throw new Exception("W04 stale image accepted"); }
            catch (ApiException ex) when (ex.Code == "stale_observation") { }
            Console.WriteLine("PASS v2.1 receiver, condition evidence, wait, cancellation, takeover and uncertain delivery");
        }
        finally { mock.WorkerHandler = original; mock.BeforeDispatchAsync = null; }
    }
}
