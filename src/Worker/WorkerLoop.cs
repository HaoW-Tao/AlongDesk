using System.Text.Json;
using System.Diagnostics;

namespace AlongDesk;

internal sealed class WorkerLoop(WorkerOptions options)
{
    private readonly PipeClient _host = new(options.HostSessionId);
    private readonly string _workerId = options.Channel[Protocol.WorkerChannelPrefix.Length..];
    private long _lastHostCheckTick;
    private string? _route;
    private Guid? _generation;

    public async Task RunAsync()
    {
        using CancellationTokenSource lifetime = new();
        CancellationTokenSource active = new();
        await CheckHostAsync(lifetime.Token, allowCached: false);
        using DesktopActions actions = new(options) { SessionRoute = _route!, SessionGeneration = _generation };
        object captureSupport = WindowCapture.Support();
        SemaphoreSlim dispatchLock = new(1);
        Task? running = null;
        ManagedSteps? steps = options.ManagedComputer ? new() : null;
        Guid? activeWrite = null;
        bool paused = false;
        string? activeMethod = null;
        bool directExitRequested = false;

        object ManagedInfo(object value, bool status = false)
        {
            if (!options.ManagedComputer) return value;
            var json = JsonSerializer.SerializeToNode(value, Protocol.Json)!.AsObject();
            json["managedComputer"] = true;
            if (status)
            {
                json["selectedWindowId"] = actions.SelectedWindowId;
                json["computerFeatures"] = JsonSerializer.SerializeToNode(Capabilities.ComputerWorkerFeatures, Protocol.Json);
            }
            return json;
        }

        object Status() => ManagedInfo(new { workerId = _workerId, instanceId = options.InstanceId, sessionId = options.SessionId,
            workerVersion = Capabilities.AssemblyVersion, protocolVersion = Protocol.Version,
            state = paused ? running is { IsCompleted: false } ? "pausing" : actions.InputReleased ? "paused" : "release_failed"
                : running is { IsCompleted: false } ? "busy" : options.ManagedComputer && actions.InputReleaseFailed ? "release_failed" : "ready",
            paused = paused && running is not { IsCompleted: false } && actions.InputReleased,
            inputReleased = running is not { IsCompleted: false } && actions.InputReleased,
            activeMethod = running is { IsCompleted: false } ? activeMethod : null,
            allowAnyExecutable = options.AllowAnyExecutable,
            sessionRoute = _route, defaultTransport = options.DefaultTransport,
            directPipe = Protocol.WorkerPipeName(_workerId),
            methods = Capabilities.WorkerMethods, windowCapture = captureSupport,
            frameStream = actions.FrameStatus,
            recorder = actions.RecorderStatus,
            input = actions.InputStatus,
            inputTransports = new { sendInput = "keyboard_mouse_unicode", rdp = "keyboard_scan_code_absolute_mouse_vertical_wheel",
                buttons = new[] { "left", "right", "middle", "x1", "x2" }, relativeMove = true, horizontalWheel = true,
                extendedMouse = _route == "full" ? "seatSendInput" : "workerSendInput", effectiveRdp = _route == "full" ? "sendInput" : "rdp", batchReceipts = _route == "full" },
            limits = new { processRecords = ProcessTracker.Capacity, elementNodes = ElementReader.MaxNodes,
                elementDepth = ElementReader.MaxDepth, clipboardCharacters = TextClipboard.MaxCharacters },
            applicationsPreserved = true }, status: true);

        async Task PublishAsync(bool isPaused) => await CallAsync("worker.register", ManagedInfo(new
        {
            sessionGeneration = _generation, channel = options.Channel, process = ProcessIdentity.Current(), owner = options.Owner,
            paused = isPaused, inputReleased = actions.InputReleased,
            allowAnyExecutable = options.AllowAnyExecutable, directPipe = Protocol.WorkerPipeName(_workerId)
        }), lifetime.Token);

        async Task HandleCommandAsync(JsonElement command, Func<ApiResponse, Task> sendReply, bool allowCachedHostCheck)
        {
            string? id = command.TryGetProperty("id", out JsonElement idValue) ? idValue.GetString() : null;
            if (!Guid.TryParseExact(id, "N", out _)) return;
            string? method = null;
            Stopwatch elapsed = Stopwatch.StartNew();
            DispatchEvidence? dispatch = options.ManagedComputer ? new() : null;
            ApiResponse Failure(Exception error)
            {
                ApiResponse failure = Protocol.Failure(id!, error);
                return dispatch is null ? failure :
                    failure with { Error = failure.Error! with { Dispatch = dispatch.State } };
            }
            async Task Reply(ApiResponse response)
            {
                DiagnosticLog.Worker.Write("execute", id, method, elapsed.Elapsed.TotalMilliseconds, response.Error?.Code);
                try { await sendReply(response); }
                catch (Exception error)
                {
                    DiagnosticLog.Worker.Write("reply", id, method, elapsed.Elapsed.TotalMilliseconds, Protocol.ErrorCode(error));
                }
            }
            await dispatchLock.WaitAsync(lifetime.Token);
            bool releasedLock = false;
            try
            {
                if (command.GetProperty("workerId").GetString() != _workerId ||
                    command.GetProperty("instanceId").GetString() != options.InstanceId ||
                    command.GetProperty("sessionId").GetUInt32() != options.SessionId)
                    throw new ApiException("session_changed", "Worker identity changed.");
                DateTimeOffset deadline = command.GetProperty("deadline").GetDateTimeOffset();
                TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero || remaining > TimeSpan.FromSeconds(120))
                    throw new ApiException("timeout", "Command expired or deadline exceeds 120 seconds.");
                method = command.GetProperty("method").GetString()!;
                DiagnosticLog.Worker.Write("dispatch", id, method);
                Guid? step = steps?.Receive(method, command.GetProperty("params"), running is { IsCompleted: false } ? activeWrite : null);
                if (method == "worker.cancel")
                {
                    active.Cancel();
                    if (running is not null)
                    {
                        try { await running.WaitAsync(TimeSpan.FromMilliseconds(Math.Min(3000, remaining.TotalMilliseconds))); }
                        catch (TimeoutException) { throw new ApiException("pause_unconfirmed", "Operation has not stopped. Query worker.status."); }
                        catch (Exception error) when (running.IsCompleted)
                        { DiagnosticLog.Worker.Write("execute", errorCode: Protocol.ErrorCode(error)); }
                        running = null;
                    }
                    if (!paused)
                    {
                        active.Dispose();
                        active = new();
                    }
                    if (options.ManagedComputer) actions.ForgetObservation();
                    if (!await actions.ReleaseInputAsync())
                        throw new ApiException("input_release_unconfirmed", "Input release failed after cancellation.");
                    await PublishAsync(paused);
                    await Reply(new ApiResponse(id!, true, new { cancelled = true, paused, inputReleased = true }, null));
                    return;
                }
                if (method is "worker.pause" or "worker.stop")
                {
                    paused = true;
                    active.Cancel();
                    if (running is not null)
                    {
                        try { await running.WaitAsync(TimeSpan.FromMilliseconds(Math.Min(5000, remaining.TotalMilliseconds))); }
                        catch (TimeoutException) { throw new ApiException("pause_unconfirmed", "Operation has not stopped. Do not take control yet; query worker.status."); }
                        catch (Exception error) when (running.IsCompleted)
                        { DiagnosticLog.Worker.Write("execute", errorCode: Protocol.ErrorCode(error)); }
                    }
                    actions.Invalidate();
                    if (!await actions.ReleaseInputAsync())
                        throw new ApiException("input_release_unconfirmed", "Input release failed. Do not take control yet; pause again to retry release.");
                    if (method == "worker.stop")
                    {
                        await Reply(new ApiResponse(id!, true, new { stopped = true, inputReleased = true }, null));
                        directExitRequested = true;
                        lifetime.Cancel();
                        return;
                    }
                    await PublishAsync(true);
                    await Reply(new ApiResponse(id!, true, Status(), null));
                    return;
                }
                if (method == "worker.resume")
                {
                    if (running is { IsCompleted: false }) throw new ApiException("busy", "Wait until pause is confirmed.");
                    if (!actions.InputReleased) throw new ApiException("input_release_unconfirmed", "Pause must confirm input release first.");
                    if (paused)
                    {
                        actions.Invalidate();
                        active.Dispose();
                        active = new();
                        paused = false;
                    }
                    await PublishAsync(false);
                    await Reply(new ApiResponse(id!, true, Status(), null));
                    return;
                }
                if (method == "worker.status")
                {
                    await Reply(new ApiResponse(id!, true, Status(), null));
                    return;
                }
                if (paused) throw new ApiException("worker_paused", "Worker is paused. Resume explicitly and select/capture the window again.");
                if (actions.InputReleaseFailed) throw new ApiException("input_release_unconfirmed", "Pause the worker to release pending input.");
                if (running is { IsCompleted: false }) throw new ApiException("busy", "Another command is still running.");
                if (running is not null) await running;
                activeMethod = method;
                activeWrite = step;
                CancellationToken activeToken = active.Token;
                JsonElement parameters = command.GetProperty("params").Clone();
                if (step.HasValue)
                    parameters = JsonSerializer.SerializeToElement(parameters.EnumerateObject()
                        .Where(x => x.Name != "_managedStep").ToDictionary(x => x.Name, x => x.Value), Protocol.Json);
                TaskCompletionSource commandFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
                running = commandFinished.Task;
                _ = Task.Run(async () =>
                {
                    ApiResponse response;
                    try
                    {
                        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(activeToken, lifetime.Token);
                        TimeSpan executionTime = deadline - DateTimeOffset.UtcNow;
                        if (executionTime <= TimeSpan.Zero) throw new ApiException("timeout", "Command expired before execution.");
                        operation.CancelAfter(executionTime);
                        // Named steps were verified by the owning Host. The inbox loop checks liveness
                        // independently, and pause/cancel are serialized above with step admission.
                        if (!step.HasValue)
                            await CheckHostAsync(operation.Token, allowCachedHostCheck && !options.ManagedComputer, method);
                        if (options.ManagedComputer && !options.Owner.IsAlive())
                            throw new ApiException("session_changed", "The Worker owner is no longer active.");
                        object result = await actions.ExecuteAsync(method, parameters, operation.Token, dispatch);
                        if (actions.InputReleaseFailed) throw new ApiException("input_release_unconfirmed", "Action ended but input release was not confirmed.");
                        response = new(id!, true, result, null);
                    }
                    catch (OperationCanceledException) when (activeToken.IsCancellationRequested)
                    {
                        await actions.ReleaseOnErrorAsync(method);
                        response = Failure(new ApiException("operation_cancelled", "Worker paused or stopped; partial effects may remain. Do not replay automatically."));
                    }
                    catch (Exception error)
                    {
                        Volatile.Write(ref _lastHostCheckTick, 0);
                        await actions.ReleaseOnErrorAsync(method);
                        response = Failure(error);
                    }
                    commandFinished.TrySetResult();
                    await Reply(response);
                });
                dispatchLock.Release();
                releasedLock = true;
            }
            catch (Exception error)
            { await Reply(Failure(error)); }
            finally
            {
                if (!releasedLock) dispatchLock.Release();
            }
        }

        using WorkerPipeServer directServer = new(Protocol.WorkerPipeName(_workerId), options.HostSessionId,
            (cmd, reply, _) => HandleCommandAsync(cmd, reply, allowCachedHostCheck: true),
            (stage, err) => DiagnosticLog.Worker.Write(stage, errorCode: Protocol.ErrorCode(err)));
        Task directLoop = directServer.RunAsync();

        await PublishAsync(false);
        await SendAsync(options.Channel, ManagedInfo(new { kind = "ready", workerId = _workerId,
            sessionId = options.SessionId, instanceId = options.InstanceId, processId = Environment.ProcessId,
            processStartedAt = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks,
            directPipe = directServer.PipeName }), lifetime.Token);

        Task monitor = options.ManagedComputer ? actions.MonitorInputAsync(lifetime.Token) : Task.CompletedTask;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                if (!options.Owner.IsAlive()) return;
                await CheckHostAsync(lifetime.Token, allowCached: false);
                JsonElement inbox = await CallAsync("message.receive", new { channel = options.Channel, waitMs = 1000 }, lifetime.Token);
                foreach (JsonElement envelope in inbox.GetProperty("messages").EnumerateArray())
                {
                    JsonElement command = envelope.GetProperty("payload").Clone();
                    await CallAsync("message.ack", new { channel = options.Channel,
                        ids = new[] { envelope.GetProperty("id").GetString()! } }, lifetime.Token);
                    if (envelope.GetProperty("fromSessionId").GetUInt32() != options.HostSessionId) continue;
                    string? id = command.TryGetProperty("id", out JsonElement idValue) ? idValue.GetString() : null;
                    string? method = command.TryGetProperty("method", out JsonElement mVal) ? mVal.GetString() : null;
                    if (!Guid.TryParseExact(id, "N", out _)) continue;
                    string reply = options.Channel + "-" + id;
                    await HandleCommandAsync(command, response =>
                        SendAsync(reply, response, CancellationToken.None, control: method is "worker.pause" or "worker.stop" or "worker.resume" or "worker.status" or "worker.cancel"),
                        allowCachedHostCheck: false);
                    if (directExitRequested) return;
                }
            }
        }
        catch (OperationCanceledException) when (directExitRequested) { }
        finally
        {
            if (options.ManagedComputer) lifetime.Cancel();
            directServer.Dispose();
            try { await directLoop; } catch { }
            active.Cancel();
            if (running is not null)
            {
                try { await running; }
                catch (Exception error) { DiagnosticLog.Worker.Write("shutdown", errorCode: Protocol.ErrorCode(error)); }
            }
            await monitor;
            await actions.ReleaseInputAsync();
            active.Dispose();
            try { await CallAsync("worker.unregister", new { channel = options.Channel, clear = !options.Owner.IsAlive() }, default); }
            catch (Exception error) { DiagnosticLog.Worker.Write("shutdown", errorCode: Protocol.ErrorCode(error)); }
        }
    }

    private async Task CheckHostAsync(CancellationToken cancellation, bool allowCached, string? method = null)
    {
        if (allowCached && Environment.TickCount64 - Volatile.Read(ref _lastHostCheckTick) < 1000) return;
        JsonElement state = await CallAsync("session.status", new { }, cancellation);
        string route = state.TryGetProperty("sessionRoute", out var r) ? r.GetString()! : "rdp";
        Guid? generation = state.TryGetProperty("sessionGeneration", out var g) && g.ValueKind == JsonValueKind.String ? g.GetGuid() : null;
        if (_route != null && (_route != route || generation != _generation) ||
            state.GetProperty("instanceId").GetString() != options.InstanceId ||
            state.GetProperty("childSessionId").ValueKind != JsonValueKind.Number ||
            state.GetProperty("childSessionId").GetUInt32() != options.SessionId)
            throw new ApiException("session_changed", "宿主或子会话已变化，执行器已停止。");
        if (!state.GetProperty("ready").GetBoolean())
            throw new ApiException("not_ready", "连接未就绪或已断开，执行器已停止。");
        _route ??= route;
        _generation ??= generation;
        if (options.ManagedComputer && method != null) ManagedWorker.CheckRegistration(state, options.Channel, method);
        Volatile.Write(ref _lastHostCheckTick, Environment.TickCount64);
    }

    private Task<JsonElement> SendAsync(string channel, object payload, CancellationToken cancellation, bool control = false) =>
        CallAsync("message.send", new { to = "main", channel, payload, control }, cancellation);

    private async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken cancellation)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        return await _host.CallAsync(method, parameters, limit.Token);
    }
}
