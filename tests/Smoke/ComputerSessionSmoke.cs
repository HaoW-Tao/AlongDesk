using System.Diagnostics;
using System.Text.Json;
using AlongDesk;
using static AlongDesk.ComputerProtocol;

// Real PipeClient round trips and the coordinator's callbacks share one synthetic Host ID.
// Only the Worker is simulated. Its process fixture never opens a window or injects input.
internal static class ComputerSessionSmoke
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task RejectAsync(string code, Task<JsonElement> request)
    {
        try { await request; }
        catch (ApiException error) when (error.Code == code) { return; }
        throw new Exception($"Expected {code}.");
    }

    public static async Task RunAsync()
    {
        foreach (var route in SessionCoordinator.Routes) await RunAsync(route);
    }

    private static async Task RunAsync(string route)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(45));
        using MockHost mock = new() { Route = route };
        int releases = 0, stateNotifications = 0;
        bool allowRelease = true;
        string? releaseChannel = null;
        ComputerSessions sessions = new(mock.HostId, mock.InstanceId, Environment.ProcessPath!, channel =>
        {
            Check(channel.StartsWith(Protocol.WorkerChannelPrefix), "RDP cleanup used the wrong channel.");
            releases++;
            releaseChannel = channel;
            return Task.FromResult(allowRelease);
        }, () => Interlocked.Increment(ref stateNotifications), () => mock.Login);
        mock.ComputerEndpoint = sessions.DispatchAsync;
        const string window = "fixture:window";
        var bounds = new { x = 20, y = 30, width = 400, height = 240 };
        var description = new { windowId = window, processId = 42, title = "mock", dpi = 120, foreground = true,
            state = "normal", minimized = false, bounds, clientBounds = bounds };
        bool failNextRead = false;
        int writes = 0;
        var button = new ElementInfo { WindowId = window, ElementId = "button", Enabled = true, Name = "Save",
            ControlType = 50000, AutomationId = "save", SupportedPatterns = ["Invoke"], Bounds = new(30, 40, 70, 20) };
        mock.WorkerHandler = (method, p) =>
        {
            switch (method)
            {
                case "window.list": return new { windows = new[] { description }, truncated = false };
                case "window.select":
                    mock.SelectedWindowId = p.GetProperty("windowId").GetString();
                    return description;
                case "window.get":
                    if (failNextRead)
                    {
                        failNextRead = false;
                        throw new ApiException("focus_changed", "fixture dialog");
                    }
                    return description;
                case "element.list": return new ElementList(window, [button], false, null);
                case "element.find": return button;
                case "element.invoke":
                    Check(p.GetProperty("expect").Text("automationId") == "save", "Missing execution-time guard.");
                    writes++;
                    return new ElementActionResult("button", method, true, "observe_again");
                case "input.press": throw new ApiException("focus_changed", "fixture interrupted") { Dispatch = "partial" };
                default: throw new ApiException("unknown_method", method);
            }
        };
        Task server = mock.RunAsync();
        Task<JsonElement> Call(string method, object p) => new PipeClient(mock.HostId).CallAsync(method, p, limit.Token);
        Task<JsonElement> Open(string id, int idle = 900) => Call("computer.open",
            new { openRequestId = id, route, _generation = mock.Generation, idleSeconds = idle, _instance = mock.InstanceId, _child = mock.ChildId });
        try
        {
            Check(!(await Call("computer.status", new { })).Flag("occupied"), "Initial status started a Worker.");
            mock.ExistingWorker = true;
            var busy = await Open("occupied");
            Check(busy.Field("error")?.Text("code") == "busy" && mock.Launches == 0 && mock.Stops == 0,
                "Managed open tried to replace another owner.");
            mock.ExistingWorker = false;
            mock.RejectWorkerLaunch = true;
            var rejected = await Open("rejected");
            Check(rejected.Text("state") == "failed" && rejected.Field("error")?.Text("code") == "application_conflict" &&
                mock.Launches == 0 && mock.Stops == 0 && sessions.State == null,
                $"A rejected launch left ownership or attempted to stop a different Worker: {rejected}");
            mock.RejectWorkerLaunch = false;
            mock.OmitManagedHandshake = true;
            var legacy = await Open("legacy");
            Check(legacy.Field("error")?.Text("code") == "version_mismatch" && mock.Stops == 1,
                "Missing managed handshake must reject the Worker.");
            mock.OmitManagedHandshake = false;
            var opening = await Open("first");
            Check(opening.Text("sessionRoute") == route, "Wrong computer route");
            Check(opening.Text("state") == "ready" && mock.LastLaunchManaged && opening.Flag("viewerProtected"), $"Open failed: {opening}");
            Check(opening.Flag("inputReleased") && opening.Field("input")?.Field("held")?.GetArrayLength() == 0,
                "Initial status must reflect the live Worker handshake.");
            Check(opening.GetProperty("computerFeatures").Deserialize<string[]>()!.Contains("stepWait") &&
                opening.GetProperty("inputMethodGuard").Text("status") == "applied", "Missing negotiated features or IME status");
            var hostWorker = (await Call("worker.status", new { })).GetProperty("worker");
            var registration = hostWorker.Deserialize<RegisteredWorker>(Protocol.Json)!;
            Check(sessions.Accepts(registration.Channel) && !sessions.Accepts("other"), "Unexpected managed registration accepted.");
            sessions.WorkerChanged(registration with { Paused = true, InputReleased = true });
            Check(sessions.State == "paused", "Viewer pause missing.");
            sessions.WorkerChanged(registration with { Channel = "stale", Paused = false });
            Check(sessions.State == "paused", "Late registration changed the current task.");
            sessions.WorkerChanged(registration with { Paused = false, InputReleased = true });
            Check(sessions.State == "ready", "Viewer resume missing.");
            var computerId = opening.Id("computerId");
            Check((await Open("first")).Id("computerId") == computerId && mock.Launches == 2, "Duplicate open launched again.");
            await RejectAsync("operation_conflict", Open("first", 90));
            await RejectAsync("busy", Open("second"));
            await RejectAsync("computer_unavailable", Call("computer.status", new { computerId = "obsolete" }));
            Check((await Call("computer.status", new { openRequestId = "first" })).Text("computerId") == computerId,
                "Could not recover computerId through a new caller.");
            Check((await Call("computer.observe", new { computerId, scope = "windows" })).GetProperty("windows")[0].Id("windowId") == window,
                "Window discovery failed.");
            Task<JsonElement> Select(string op) => Call("computer.act",
                new { computerId, operationId = op, method = "window.select", @params = new { windowId = window } });
            Task<JsonElement> Observe() => Call("computer.observe", new { computerId, mode = "tree" });
            Check((await Select("choose")).Text("dispatch") == "dispatched", "Selection was not dispatched.");
            var observationId = (await Observe()).Id("observationId");
            var save = new { computerId, operationId = "save", observationId, method = "element.invoke",
                @params = new { elementId = "button" }, after = new { mode = "tree" } };
            failNextRead = true;
            var first = await Call("computer.act", save);
            Check(first.Text("dispatch") == "dispatched" && first.Field("after")?.Text("status") == "error" && writes == 1,
                $"Lost the acknowledged action after the dialog opened: {first}");
            var duplicate = await Call("computer.act", save);
            Check(JsonElement.DeepEquals(first, duplicate) && writes == 1, "Duplicate operation was reissued.");
            var saved = await Call("computer.status", new { computerId, operationId = "save" });
            Check(JsonElement.DeepEquals(saved.GetProperty("receipt"), first), "Receipt query lost the original outcome.");
            await RejectAsync("operation_conflict", Select("save"));
            var stale = await Call("computer.act", save with { operationId = "stale" });
            Check(stale.Text("dispatch") == "not_sent" && stale.Field("error")?.Text("code") == "stale_observation" && writes == 1,
                "Replayed a write with a stale observation.");
            var partial = await Call("computer.act", new { computerId, operationId = "partial", method = "input.press",
                observationId = (await Observe()).Id("observationId"), @params = new { key = "A" } });
            Check(partial.Text("dispatch") == "partial", $"Worker evidence lost through relay: {partial}");

            var batch = await Call("computer.act", new
            {
                computerId,
                operationId = "batch-ok",
                observationId = (await Observe()).Id("observationId"),
                stepDelayMs = 0,
                steps = new object[]
                {
                    new { method = "element.invoke", @params = new { elementId = "button" } },
                    new { method = "element.invoke", @params = new { elementId = "button" } }
                }
            });
            Check(batch.Text("dispatch") == "dispatched" && batch.GetProperty("result").GetProperty("completedSteps").GetInt32() == 2 && writes == 3,
                $"Compound steps failed: {batch}");
            writes = 1; // reset counter baseline for subsequent existing assertions
            var batchPartial = await Call("computer.act", new
            {
                computerId,
                operationId = "batch-partial",
                observationId = (await Observe()).Id("observationId"),
                stepDelayMs = 0,
                steps = new object[]
                {
                    new { method = "element.invoke", @params = new { elementId = "button" } },
                    new { method = "input.press", @params = new { key = "A" } }
                }
            });
            Check(batchPartial.Text("dispatch") == "partial" && batchPartial.GetProperty("result").GetProperty("completedSteps").GetInt32() == 1,
                $"Partial compound steps failed: {batchPartial}");
            writes = 1;

            // Let the independent control request reach the Worker before its delayed write.
            var queued = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var deliver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            mock.BeforeDispatchAsync = async request =>
            {
                if (request.Method == "message.send" && request.Params.Field("payload") is { } payload &&
                    payload.Text("method") == "element.invoke")
                {
                    queued.TrySetResult(payload.GetProperty("params").Id("_managedStep"));
                    await deliver.Task.WaitAsync(limit.Token);
                }
            };
            try
            {
                var delayed = Call("computer.act", save with { operationId = "delayed", observationId = (await Observe()).Id("observationId") });
                string step = await queued.Task.WaitAsync(limit.Token);
                int cancels = mock.Cancels;
                var cancel = Call("computer.control", new { computerId, operationId = "delayed", action = "cancel" });
                while (Volatile.Read(ref mock.Cancels) == cancels && !cancel.IsCompleted) await Task.Delay(10, limit.Token);
                Check(mock.LastCommand.GetProperty("params").Text("_managedStep") == step, "Control lost the original Worker step ID.");
                deliver.TrySetResult();
                await cancel;
                var receipt = await delayed;
                Check(receipt.Text("dispatch") == "not_sent" && receipt.Field("error")?.Text("code") == "operation_cancelled" && writes == 1,
                    $"A cancelled write was accepted after the cancellation: {receipt}");
            }
            finally
            {
                deliver.TrySetResult();
                mock.BeforeDispatchAsync = null;
            }

            var waiting = new { computerId, operationId = "wait", method = "window.select", @params = new { windowId = window },
                after = new { scope = "windows", wait = new { method = "window.wait", @params = new { titleContains = "pending" } } } };
            Task<JsonElement> inflight = Call("computer.act", waiting);
            while (Volatile.Read(ref mock.Waits) == 0 && !inflight.IsCompleted) await Task.Delay(10, limit.Token);
            Check(!inflight.IsCompleted, "Fixture did not enter post-action wait.");
            var duplicateRunning = await Call("computer.act", waiting);
            Check(duplicateRunning.Text("state") == "running" && mock.Waits == 1, "Duplicate active step was dispatched.");
            await RejectAsync("busy", Observe());
            await RejectAsync("operation_not_active", Call("computer.control", new { computerId, action = "cancel", operationId = "save" }));
            await Call("computer.control", new { computerId, action = "cancel", operationId = "wait" });
            var interrupted = await inflight;
            Check(interrupted.Text("dispatch") == "dispatched" && interrupted.Field("after")?.Text("status") == "error" &&
                mock.Cancels > 0, "Post-action cancellation lost the dispatch evidence.");

            var previous = (await Observe()).Id("observationId");
            sessions.Interrupt(takeover: true);
            Check(!(await Call("computer.status", new { computerId })).Flag("viewerProtected"), "Takeover did not release viewerProtected.");
            await RejectAsync("busy", Observe());
            await RejectAsync("busy", Call("computer.control", new { computerId, action = "resume" }));
            sessions.Interrupt(takeover: false);
            var staleAfterTakeover = await Call("computer.act", save with { observationId = previous, operationId = "manual" });
            Check(staleAfterTakeover.Text("dispatch") == "not_sent" && writes == 1, "Takeover did not invalidate the observation.");
            var paused = await Call("computer.control", new { computerId, action = "pause" });
            Check(paused.Text("state") == "paused" && paused.Flag("inputReleased") && !paused.Flag("viewerProtected"), "Pause did not release input or viewerProtected.");
            await RejectAsync("paused", Observe());
            await Call("computer.control", new { computerId, action = "resume" });
            Check((await Call("computer.status", new { computerId })).Flag("viewerProtected"), "Resume did not re-enable viewerProtected.");
            Check((await Select("resume")).Text("dispatch") == "dispatched", "Could not reselect after takeover.");

            // Disconnect the caller only after the Host has submitted a named operation. The Host
            // keeps its own response collector and the next caller must use the original receipt.
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var detached = save with { operationId = "detached", observationId = (await Observe()).Id("observationId") };
            mock.BeforeDispatchAsync = async request =>
            {
                if (request.Method == "message.send" && request.Params.Field("payload")?.Text("method") == "element.invoke")
                {
                    entered.TrySetResult();
                    await finish.Task.WaitAsync(limit.Token);
                }
            };
            try
            {
                using CancellationTokenSource abandon = new();
                var call = new PipeClient(mock.HostId).CallAsync("computer.act", detached, abandon.Token);
                await entered.Task.WaitAsync(limit.Token);
                abandon.Cancel();
                try { await call; throw new Exception("The fixture caller did not leave."); }
                catch (OperationCanceledException) { }
                Check((await Call("computer.act", detached)).Text("state") == "running", "Lost an in-flight step on disconnect.");
            }
            finally
            {
                finish.TrySetResult();
                mock.BeforeDispatchAsync = null;
            }
            JsonElement recovered;
            do
            {
                await Task.Delay(10, limit.Token);
                recovered = (await Call("computer.status", new { computerId, operationId = "detached" })).GetProperty("receipt");
            } while (recovered.Text("state") == "running");
            Check(recovered.Text("dispatch") == "dispatched" && writes == 2 &&
                JsonElement.DeepEquals(recovered, await Call("computer.act", detached)), "Detached step lost or replayed.");
            for (int i = 0; i < 17; i++) await Select($"evict-{i}");
            await RejectAsync("receipt_unavailable", Call("computer.act", detached));
            Check(writes == 2, "Evicting a receipt made the operation executable again.");

            await ComputerV21Smoke.RunAsync(mock, sessions, computerId, Call, Observe, limit.Token);
            var closed = await Call("computer.close", new { computerId });
            Check(closed.GetProperty("inputMethodGuard").Text("restoration") == "restored", "IME restoration not confirmed");
            Check(closed.Flag("stopped") && closed.Flag("inputReleased") && closed.Flag("applicationsPreserved") && !closed.Flag("viewerProtected") && releases == 1,
                $"Close unconfirmed: {closed}");
            Check(Volatile.Read(ref stateNotifications) >= 4, $"Expected state change notifications, got {Volatile.Read(ref stateNotifications)}.");
            await Call("computer.close", new { computerId });
            Check(releases == 1 && mock.Stops == 2, "Closing twice caused a duplicate cleanup.");
            var fresh = await Open("second");
            Check(fresh.Text("state") == "ready" && fresh.Text("computerId") != computerId, "Closed ownership persisted.");
            await RejectAsync("computer_unavailable", Select("retired"));
            var closeFresh = new { computerId = fresh.Id("computerId") };
            allowRelease = false;
            var failedClose = await Call("computer.close", closeFresh);
            var firstChannel = releaseChannel;
            Check(failedClose.Text("state") == "stop_unconfirmed" && !failedClose.Flag("inputReleased"),
                "A rejected RDP release was reported as successful.");
            Check((await Call("computer.close", closeFresh)).Text("state") == "stop_unconfirmed" &&
                releaseChannel == firstChannel && releases == 3, "Retry lost the original RDP binding.");
            allowRelease = true;
            Check((await Call("computer.close", closeFresh)).Flag("inputReleased") && releaseChannel == firstChannel &&
                releases == 4 && mock.Stops == 3, "RDP retry stopped the Worker twice or skipped confirmation.");
            var dropped = (await Open("lost-reply")).Id("computerId");
            await Call("computer.act", new { computerId = dropped, operationId = "choose", method = "window.select", @params = new { windowId = window } });
            var prior = await Call("computer.observe", new { computerId = dropped, mode = "tree" });
            mock.DisconnectAfterWrite = "element.invoke";
            int count = writes;
            var lostWrite = await Call("computer.act", new { computerId = dropped, operationId = "lost-write",
                observationId = prior.Id("observationId"), steps = new[] { new { method = "element.invoke", @params = new { elementId = "button" } } } });
            Check(writes == count + 1 && lostWrite.Text("dispatch") == "unknown" &&
                lostWrite.GetProperty("result").Text("haltStepDispatch") == "unknown", "B04 " + lostWrite);
            await Call("computer.close", new { computerId = dropped });
            var lost = await Open("unexpected-exit");
            mock.SimulateWorkerExit();
            var unconfirmed = await Call("computer.close", new { computerId = lost.Id("computerId") });
            Check(unconfirmed.Text("state") == "lost" && !unconfirmed.Flag("inputReleased"),
                "Unexpected exit was mistaken for an acknowledged release.");
            await McpLifetimeAsync(mock, limit.Token);

            await using AlongDeskClient sdk = new(mock.HostId, Environment.ProcessPath!,
                new WorkerStartOptions { AllowAnyExecutable = true });
            await sdk.StartWorkerAsync(limit.Token);
            Check(!mock.LastLaunchManaged && (await sdk.GetWorkerStatusAsync(limit.Token)).Result.Field("managedComputer") == null,
                "A normal SDK connection unexpectedly requested managed semantics.");
            await sdk.StopWorkerAsync();
        }
        finally
        {
            if (sessions.CloseCurrent() is { } close) await close;
            mock.Dispose();
            await server;
        }
    }

    private static async Task McpLifetimeAsync(MockHost mock, CancellationToken cancellation)
    {
        // The pipe uses a synthetic session ID. Bind the actual fixture process directly so that
        // ProcessIdentity still performs its real PID, start-time and Windows-session checks.
        ComputerSession? session = null;
        ProcessIdentity peer = ProcessIdentity.Current();
        ComputerSession Create(JsonElement p) => new(mock.HostId, mock.InstanceId, mock.ChildId, Environment.ProcessPath!, [],
            p, Digest(p), peer, _ => Task.FromResult(true), _ => { }, mock.Login);
        async Task<JsonElement> Gateway(uint hostId, string method, JsonElement p, string? connection, CancellationToken ct)
        {
            Check(hostId == mock.HostId && !string.IsNullOrEmpty(connection), "Missing MCP transport identity.");
            if (method == "computer.open")
            {
                var fields = p.EnumerateObject().ToDictionary(f => f.Name, f => f.Value);
                fields["_connection"] = Json(connection!);
                session = Create(Json(fields));
                session.Start();
                await session.Opening.WaitAsync(ct);
                return session.Snapshot();
            }
            Check(method == "computer.close" && session!.OwnedBy(connection, Environment.ProcessId),
                "MCP EOF lost its owner.");
            return await session!.CloseAsync();
        }
        await using (McpAgent agent = new(mock.HostId, "sendInput", [], Gateway))
        {
            await agent.InvokeAsync(McpTools.SelectToolset("agent").Single(t => t.Method == "computer.open"),
                Json(new { openRequestId = "mcp" }), cancellation);
            Check(session?.State == "ready" && !session.OwnedBy("foreign", Environment.ProcessId), "Incorrect MCP owner.");
        }
        Check(session?.State == "closed", "MCP EOF failed to release its Worker.");

        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--worker-fixture")
            { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            peer = new(process.Id, process.StartTime.ToUniversalTime().Ticks, (uint)process.SessionId);
            var orphan = Create(Json(new { openRequestId = "orphan", _connection = Guid.NewGuid().ToString("N") }));
            orphan.Start();
            await orphan.Opening.WaitAsync(cancellation);
            Check(orphan.State == "ready", "Orphan fixture failed to open.");
            process.Kill();
            await process.WaitForExitAsync(cancellation);
            orphan.Tick();
            while (!orphan.Terminal) await Task.Delay(10, cancellation);
            Check(orphan.State == "closed", "Failed to clean up a dead MCP peer.");
        }
        finally { if (!process.HasExited) process.Kill(); }
    }
}
