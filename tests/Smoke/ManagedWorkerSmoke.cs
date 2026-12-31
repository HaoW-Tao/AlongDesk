using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using AlongDesk;
using static AlongDesk.NativeDesktop;

// No desktop, focus or input API is used. Both transports terminate in the in-memory sender.
internal static class ManagedWorkerSmoke
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (ApiException error) when (error.Code == code) { return; }
        throw new Exception($"Expected {code}.");
    }

    public static async Task RunAsync()
    {
        await DirectCancellationAsync();
        var steps = new ManagedSteps();
        Guid step = Guid.NewGuid();
        var tagged = JsonSerializer.SerializeToElement(new { _managedStep = step.ToString("N") });
        var next = JsonSerializer.SerializeToElement(new { _managedStep = Guid.NewGuid().ToString("N") });
        steps.Receive("worker.cancel", tagged, null);
        Reject("operation_cancelled", () => steps.Receive("input.type", tagged, null));
        Check(steps.Receive("input.type", next, null) != null, "A cancellation blocked a distinct step.");
        steps.Receive("worker.pause", next, null);
        steps.Receive("worker.resume", JsonSerializer.SerializeToElement(new { }), null);
        Reject("operation_cancelled", () => steps.Receive("window.select", next, null));
        Reject("operation_not_active", () => steps.Receive("worker.cancel", tagged, Guid.NewGuid()));
        static JsonElement State(string channel, bool takeover) => JsonSerializer.SerializeToElement(new
        {
            viewer = new { takeoverActive = takeover }, worker = new { worker = new { channel } }
        });
        ManagedWorker.CheckRegistration(State("mine", false), "mine", "input.type");
        Reject("session_changed", () => ManagedWorker.CheckRegistration(State("other", false), "mine", "input.type"));
        Reject("worker_paused", () => ManagedWorker.CheckRegistration(State("mine", true), "mine", "window.select"));
        ManagedWorker.CheckRegistration(State("other", true), "mine", "input.keyUp");
        ManagedWorker.CheckRegistration(State("mine", true), "mine", "input.mouseUp");
        GuiThreadInfo editor = new() { Active = 10, Focus = 11, Flags = 1 };
        var captured = editor with { Capture = 12 };
        Check(ManagedWorker.CapturedComboList(10, 12, captured, 10) &&
            !ManagedWorker.CapturedComboList(10, 13, captured, 10) &&
            !ManagedWorker.CapturedComboList(10, 12, captured, 14) &&
            !ManagedWorker.CapturedComboList(10, 12, captured with { Active = 13 }, 10),
            "Unowned combo lists require the exact capture and focused dialog.");
        Check(ManagedWorker.CanContinueDrag(10, captured, 10) &&
            !ManagedWorker.CanContinueDrag(10, editor, 10) &&
            !ManagedWorker.CanContinueDrag(10, captured, 12) &&
            !ManagedWorker.CanContinueDrag(10, captured with { MenuOwner = 10 }, 10),
            "A drag hint is tolerated only while the original window has capture.");
        DispatchEvidence evidence = new();
        Check(evidence.State == "not_sent", "A rejected precondition must not imply dispatch.");
        evidence.Begin();
        Check(evidence.State == "unknown", "Do not claim a lost response was a rejection.");
        evidence.Acknowledge(0);
        Check(evidence.State == "not_sent", "A zero-length native insertion is known.");
        evidence.Begin();
        evidence.Acknowledge(1);
        Check(evidence.State == "partial", "A failed second segment must preserve accepted input.");
        evidence.Begin();
        Check(evidence.State == "unknown", "A lost later response must not imply a known partial result.");
        evidence.Complete();
        Check(evidence.State == "dispatched", "A completed command stays dispatched if later observation fails.");

        bool Toggle(object expected, string current) => ManagedWorker.CheckExpected(JsonSerializer.SerializeToElement(expected),
            "element.toggle", null, name => name == "name" ? "A" : current);
        Check(!Toggle(new { toggleState = "off" }, "off"), "Matching old state should allow the action.");
        Check(Toggle(new { toggleState = "off" }, "on"), "Do not toggle an already-satisfied binary state.");
        Reject("precondition_failed", () => Toggle(new { toggleState = "off", name = "B" }, "on"));
        Reject("precondition_failed", () => Toggle(new { toggleState = "off" }, "indeterminate"));
        Reject("precondition_failed", () => Toggle(new { toggleState = "invalid" }, "on"));
        Check(ManagedWorker.CheckExpected(JsonSerializer.SerializeToElement(new { value = "old" }),
            "element.setValue", "new", _ => "new"), "A matching desired value can skip an obsolete write.");

        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(8));
        ConcurrentQueue<(Input Event, string Transport)> sent = new();
        Task Send(Input[] events, string transport, bool repeat, CancellationToken cancellation)
        {
            foreach (Input item in events) sent.Enqueue((item, transport));
            return Task.CompletedTask;
        }
        InputKey key = new(65, 30, false, false);
        DispatchEvidence down = new();
        bool lost = false;
        InputSession inserting = new((events, transport, repeat, cancellation) =>
        {
            down.Begin();
            if (!lost) down.Acknowledge(0);
            throw new IOException("fixture send failure");
        }, Send, evidence: () => down);
        try { await inserting.KeyDownAsync(key, "sendInput", false, limit.Token, 3000); }
        catch (IOException) { }
        Check(inserting.Released && sent.IsEmpty, "A rejected native down must not leave a synthetic up pending.");
        lost = true;
        try { await inserting.KeyDownAsync(key, "rdp", false, limit.Token, 3000); }
        catch (IOException) { }
        Check(!inserting.Released && await inserting.ReleaseAllAsync() && sent.Count == 1 && sent.Last().Transport == "rdp",
            "A lost transport response must preserve the up event for cleanup.");
        sent.Clear();
        InputSession legacy = new(Send);
        await legacy.KeyDownAsync(key, "sendInput", false, limit.Token);
        Check(!JsonSerializer.SerializeToElement(legacy.Snapshot()).GetProperty("held")[0].TryGetProperty("releaseAt", out _),
            "Legacy snapshots must retain their shape.");
        Check(await legacy.ReleaseAllAsync(), "Legacy cleanup.");
        sent.Clear();

        TaskCompletionSource releasing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool block = false, fail = false;
        async Task Cleanup(Input[] events, string transport, bool repeat, CancellationToken cancellation)
        {
            releasing.TrySetResult();
            await finish.Task.WaitAsync(limit.Token);
            if (fail) throw new IOException("fixture lost the release acknowledgment");
            await Send(events, transport, repeat, cancellation);
        }
        InputSession managed = new(Send, Cleanup, () =>
        {
            if (block) throw new ApiException("focus_changed", "fixture");
        });
        Task monitor = managed.MonitorAsync(limit.Token);
        try
        {
            await managed.KeyDownAsync(key, "rdp", false, limit.Token, 120000);
            await managed.MouseDownAsync("left", "sendInput", limit.Token, 120000);
            DateTimeOffset Deadline() => JsonSerializer.SerializeToElement(managed.Snapshot())
                .GetProperty("held")[0].GetProperty("releaseAt").GetDateTimeOffset();
            DateTimeOffset original = Deadline();
            Check(original == Deadline(), "Status queries must not renew a hold.");
            int version = managed.ExpiryVersion;
            managed.Renew(key.Id, 40);
            Check(Deadline() < original && sent.Count == 2, "Renewal must not send a second down event.");
            await releasing.Task.WaitAsync(limit.Token);
            Reject("input_not_held", () => managed.Renew(key.Id, 5000));
            Reject("input_expired", () => managed.CheckExpiry(version));
            Task<bool> concurrentUp = managed.UpAsync(key.Id, explicitRelease: true);
            finish.SetResult();
            Check(!await concurrentUp.WaitAsync(limit.Token), "A concurrent explicit release must not double-send.");
            Check(sent.Count == 3 && sent.Last().Transport == "rdp" && (sent.Last().Event.Data.Keyboard.Flags & 2) != 0,
                "Expiry must use the original key and transport.");
            Check(managed.Owns("mouse:left") && !managed.Released, "Expiry must leave later leases alone.");

            fail = true;
            managed.Renew("mouse:left", 30);
            while (!managed.ReleaseFailed) await Task.Delay(10, limit.Token);
            Check(!managed.Released && managed.Owns("mouse:left"), "Do not discard an unconfirmed release.");
            fail = false;
            Check(await managed.ReleaseAllAsync() && !managed.ReleaseFailed, "Pause should retry pending releases.");
            Check(sent.Count == 4 && sent.Last().Event.Data.Mouse.Flags == 4, "Mouse cleanup must release only the held button.");

            block = true;
            try { await managed.KeyDownAsync(key, "rdp", false, limit.Token, 1000); throw new Exception("Missed guard."); }
            catch (ApiException error) when (error.Code == "focus_changed") { }
            Check(managed.Released && sent.Count == 4, "Preflight rejection must not generate a stray key-up.");
        }
        finally
        {
            finish.TrySetResult();
            limit.Cancel();
            await monitor;
        }
    }

    private static async Task DirectCancellationAsync()
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(15));
        string pipe = Protocol.WorkerPipeName(Guid.NewGuid().ToString("N"));
        using MockHost mock = new() { DirectPipe = pipe };
        Task host = mock.RunAsync();
        static TaskCompletionSource<Func<Task>> Deferred() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = Deferred();
        var status = Deferred();
        var wait = Deferred();
        var invalid = Deferred();
        int cancels = 0, statuses = 0, lists = 0, waits = 0, clicks = 0;
        using WorkerPipeServer server = new(pipe, (uint)Process.GetCurrentProcess().SessionId, async (cmd, reply, _) =>
        {
            var id = cmd.GetProperty("id").GetString()!;
            Task Result(object value) => reply(new(id, true, value, null));
            switch (cmd.GetProperty("method").GetString())
            {
                case "window.capture":
                    await reply(Protocol.Failure(id, new ApiException("focus_changed", "capture interrupted")
                    {
                        Details = JsonSerializer.SerializeToElement(new { stage = "capture_after", anchorFocused = true,
                            target = new { hwnd = "10", pid = 42 }, foreground = new { hwnd = "0", pid = 0 } })
                    }));
                    break;
                case "input.type": input.SetResult(() => Result(new { inserted = true })); break;
                case "worker.status":
                    if (Interlocked.Increment(ref statuses) == 1)
                        status.SetResult(() => Result(new { stale = true, data = new string('x', 72000) }));
                    else await Result(new { stale = false });
                    break;
                case "window.wait":
                    if (Interlocked.Increment(ref waits) == 1)
                        wait.SetResult(() => reply(Protocol.Failure(id, new ApiException("operation_cancelled", "fixture"))));
                    else invalid.SetResult(() => reply(new("wrong-id", true, new { }, null)));
                    break;
                case "window.list": Interlocked.Increment(ref lists); await Result(new { fresh = true }); break;
                case "input.click": Interlocked.Increment(ref clicks); await Result(new { }); break;
                case "worker.cancel": Interlocked.Increment(ref cancels); await Result(new { cancelled = true }); break;
                case "worker.stop": await Result(new { stopped = true }); mock.SimulateWorkerExit(); break;
            }
        }, (_, _) => { });
        Task listening = server.RunAsync();
        WorkerClient client = new(mock.HostId, Environment.ProcessPath!, [Environment.ProcessPath!]);
        async Task CancelAsync(Task task, CancellationTokenSource token)
        {
            token.Cancel();
            try { await task.WaitAsync(limit.Token); throw new Exception("Expected caller cancellation."); }
            catch (OperationCanceledException) when (!limit.IsCancellationRequested) { }
        }
        try
        {
            var ready = JsonSerializer.SerializeToElement(await client.StartAsync(JsonSerializer.SerializeToElement(
                new { instanceId = mock.InstanceId, sessionId = mock.ChildId }), limit.Token));
            var p = JsonSerializer.SerializeToElement(new { desktopId = ready.GetProperty("desktopId").GetString() });
            Task<WorkerResult> Call(string method, CancellationTokenSource? token = null) =>
                client.CallAsync(method, p, token?.Token ?? limit.Token);

            try { await Call("window.capture"); throw new Exception("Missed focus change."); }
            catch (ApiException ex) when (ex.Code == "focus_changed")
            {
                JsonElement details = JsonSerializer.SerializeToElement(Protocol.Failure("bridge", ex), Protocol.Json)
                    .GetProperty("error").GetProperty("details");
                Check(details.GetProperty("stage").GetString() == "capture_after" && details.GetProperty("anchorFocused").GetBoolean()
                    && details.GetProperty("target").GetProperty("pid").GetInt32() == 42
                    && details.GetProperty("foreground").GetProperty("hwnd").GetString() == "0", "Lost focus details in transit.");
            }

            var typing = Call("input.type");
            var finishTyping = await input.Task.WaitAsync(limit.Token);
            using CancellationTokenSource cancelStatus = new();
            var abandoned = Call("worker.status", cancelStatus);
            var finishStatus = await status.Task.WaitAsync(limit.Token);
            await CancelAsync(abandoned, cancelStatus);
            var freshStatus = Call("worker.status");
            Check(cancels == 0 && !typing.IsCompleted, "Cancelling status interfered with an active action.");
            await finishStatus();
            Check(!(await freshStatus).Result.GetProperty("stale").GetBoolean(), "Returned the abandoned status.");
            await finishTyping();
            Check((await typing).Result.GetProperty("inserted").GetBoolean(), "Action pipe lost its own response.");

            using CancellationTokenSource cancelWait = new();
            var waiting = Call("window.wait", cancelWait);
            var finishWait = await wait.Task.WaitAsync(limit.Token);
            await CancelAsync(waiting, cancelWait);
            using CancellationTokenSource queued = new();
            await CancelAsync(Call("window.list", queued), queued);
            var list = Call("window.list");
            await Call("worker.status");
            Check(!list.IsCompleted && cancels == 1 && lists == 0, "A second write overtook an abandoned action.");
            await finishWait();
            Check((await list).Result.GetProperty("fresh").GetBoolean() && lists == 1, "A late action reply reached the next caller.");

            using CancellationTokenSource cancelInvalid = new();
            var broken = Call("window.wait", cancelInvalid);
            var mismatch = await invalid.Task.WaitAsync(limit.Token);
            await CancelAsync(broken, cancelInvalid);
            await mismatch();
            try { await Call("input.click"); throw new Exception("A mismatched late response was ignored."); }
            catch (IOException) { Check(clicks == 0, "Input sent despite lost synchronization."); }
        }
        finally
        {
            await client.StopBestEffortAsync();
            server.Dispose();
            mock.Dispose();
            await Task.WhenAll(listening, host);
        }
    }
}
