using System.IO.Pipes;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AlongDesk;

internal sealed class MockHost : IDisposable
{
    public uint HostId { get; } = (uint)Random.Shared.Next(1000000, 2000000);
    public uint ChildId => HostId + 1;
    public string InstanceId { get; set; } = Guid.NewGuid().ToString("N");
    public string Route { get; set; } = "rdp";
    public Guid Generation { get; set; } = Guid.NewGuid();
    public SessionIdentity Login => new(Route, ChildId, 1234, Generation);
    public bool Ready { get; set; } = true;
    public string? DirectPipe { get; set; }
    public int HostProbes, Launches, Inputs, Stops, Cancels, Waits;
    public bool BreakCapturePath;
    public string? DisconnectAfterWrite;
    public bool FailWorkerStartup;
    public Func<string, JsonElement, object>? WorkerHandler;
    public Func<ApiRequest, Task>? BeforeDispatchAsync;
    public Func<ApiRequest, CancellationToken, Task<JsonElement>>? ComputerEndpoint;
    public int ComputerVersion = ComputerProtocol.Version;
    public bool IsolatedDesktop, RequireAllowList;
    public bool ExistingWorker, OmitManagedHandshake, RejectWorkerLaunch;
    public bool LastLaunchManaged { get; private set; }
    public string? SelectedWindowId;
    public JsonElement LastCommand;
    private string? _channel;
    private JsonElement? _waiting;
    private ManagedSteps _steps = new();
    private readonly MessageRelay _messages = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly object _sync = new();
    private readonly List<string> _capturePaths = [];
    private bool _disposed;
    private bool _paused;
    private Process? _workerFixture;
    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aX1sAAAAASUVORK5CYII=");

    public async Task RunAsync()
    {
        List<Task> pending = [];
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe = new(Protocol.PipeName(HostId), PipeDirection.InOut, 16,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(_stop.Token);
                Task serve = ServeAsync(pipe);
                pending.RemoveAll(task => task.IsCompletedSuccessfully);
                pending.Add(serve);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException) { pipe.Dispose(); }
        }
        await Task.WhenAll(pending);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            try
            {
                using StreamReader reader = new(pipe, new UTF8Encoding(false), false, 4096, true);
                using StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
                ApiRequest request = JsonSerializer.Deserialize<ApiRequest>(await Protocol.ReadLineAsync(reader, _stop.Token), Protocol.Json)!;
                if (request.Method == "computer.status" && request.Params.TryGetProperty("probe", out var probe) && probe.ValueEquals("host_image"))
                    Interlocked.Increment(ref HostProbes);
                if (BeforeDispatchAsync is not null) await BeforeDispatchAsync(request);
                ApiResponse response;
                try
                {
                    if (ComputerEndpoint != null && request.Method.StartsWith("computer.", StringComparison.Ordinal))
                    {
                        JsonElement value = await ComputerEndpoint(request with { PeerProcessId = Environment.ProcessId }, _stop.Token);
                        response = new(request.Id, true, value, null);
                    }
                    else lock (_sync) response = new(request.Id, true, Dispatch(request), null);
                }
                catch (Exception error) { response = Protocol.Failure(request.Id, error); }
                if (DisconnectAfterWrite != null && request.Method == "message.send" &&
                    request.Params.GetProperty("payload").GetProperty("method").GetString() == DisconnectAfterWrite)
                {
                    DisconnectAfterWrite = null;
                    return;
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(response, Protocol.Json));
            }
            catch (Exception error) when (error is OperationCanceledException or IOException) { }
        }
    }

    private object Dispatch(ApiRequest request)
    {
        JsonElement p = request.Params;
        switch (request.Method)
        {
            case "computer.status" when p.TryGetProperty("probe", out var probe) && probe.ValueEquals("host_image"):
                return ComputerProbe.Run(p, host: true);
            case "host.capabilities" when ComputerEndpoint != null:
                return new { sessionRoutes = SessionCoordinator.Routes, fullSession = SessionCoordinator.FullCapabilities(true, true), computerProtocol = ComputerVersion, allowUnrestrictedWorker = !RequireAllowList,
                    session = Dispatch(request with { Method = "session.status" }) };
            case "worker.status" when ComputerEndpoint != null: return WorkerStatus();
            case "inputMethod.list":
                return new { sessionId = ChildId, activeId = "0804:mock", selectedId = (string?)null, foregroundLayout = "08040804", locked = false, methods = Array.Empty<object>() };
            case "inputMethod.set":
                string? imeId = p.TryGetProperty("id", out var idProp) ? idProp.GetString() : "layout:04090409";
                bool imeLocked = !p.TryGetProperty("locked", out var lockProp) || lockProp.GetBoolean();
                return new { sessionId = ChildId, activeId = imeId == "plainLayout" ? "layout:04090409" : imeId, selectedId = imeLocked ? "layout:04090409" : null, foregroundLayout = "04090409", locked = imeLocked, methods = Array.Empty<object>() };
            case "session.connect":
            case "viewer.show":
                if (Ready) Protocol.RequireRoute(Protocol.Route(p), Route);
                Route = Protocol.Route(p) ?? Route;
                Ready |= request.Method == "session.connect";
                goto case "session.status";
            case "session.status" when ComputerEndpoint != null:
                return new { hostSessionId = HostId, childSessionId = ChildId, sessionRoute = Route, sessionGeneration = Generation, instanceId = InstanceId,
                    state = Ready ? "ready" : "disconnected", ready = Ready, connected = Ready, hostDesktopInteractive = !IsolatedDesktop, hostDesktop = IsolatedDesktop ? "other" : "Default",
                    worker = WorkerStatus(), viewer = new { takeoverActive = false } };
            case "worker.status": return new { state = "stopped", worker = (object?)null, ownerAlive = false };
            case "recording.sources" or "recording.status" or "recording.start" or "recording.stop":
                return new { method = request.Method, options = p };
            case "session.status": return new { hostSessionId = HostId, childSessionId = ChildId, sessionRoute = Route, sessionGeneration = Generation,
                instanceId = InstanceId, ready = Ready, state = Ready ? "ready" : "disconnected", recoveryError = (string?)null, lastError = (string?)null };
            case "process.launch":
                if (RejectWorkerLaunch) throw new ApiException("application_conflict", "Fixture rejected the launch before creating a process.");
                Launches++;
                _steps = new();
                _paused = false;
                string arguments = p.GetProperty("arguments").GetString()!;
                LastLaunchManaged = arguments.Split(' ').Contains("--managed-computer");
                _channel = arguments.Split("--channel ")[1].Split(' ')[0];
                _workerFixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--worker-fixture")
                    { UseShellExecute = false, CreateNoWindow = true })!;
                int fixtureId = _workerFixture.Id;
                long fixtureStarted = _workerFixture.StartTime.ToUniversalTime().Ticks;
                if (FailWorkerStartup) StopFixture();
                else if (ComputerEndpoint != null && LastLaunchManaged && !OmitManagedHandshake)
                    Send(_channel, new { kind = "ready", workerId = _channel[Protocol.WorkerChannelPrefix.Length..], instanceId = InstanceId,
                        sessionId = ChildId, processId = fixtureId, processStartedAt = fixtureStarted, directPipe = DirectPipe,
                        managedComputer = true });
                else Send(_channel, new { kind = "ready", workerId = _channel[Protocol.WorkerChannelPrefix.Length..], instanceId = InstanceId, sessionId = ChildId,
                    processId = fixtureId, processStartedAt = fixtureStarted, directPipe = DirectPipe });
                return new { accepted = true, processId = fixtureId, processStartedAt = fixtureStarted };
            case "message.receive": return new { messages = _messages.Receive(p.GetProperty("channel").GetString()!, HostId) };
            case "message.ack": return new { acknowledged = _messages.Ack(p.GetProperty("channel").GetString()!, HostId,
                p.GetProperty("ids").EnumerateArray().Select(id => id.GetString()!).ToArray()) };
            case "message.send":
                JsonElement command = p.GetProperty("payload").Clone();
                LastCommand = command;
                if (command.GetProperty("params").ValueKind != JsonValueKind.Object)
                    throw new ApiException("invalid_request", "Worker params must be an object.");
                if (command.GetRawText().Length > 16384) throw new ApiException("message_too_large", "mock uses the real message limit");
                string id = command.GetProperty("id").GetString()!;
                string reply = p.GetProperty("channel").GetString()! + "-" + id;
                if (ComputerEndpoint != null && LastLaunchManaged)
                {
                    try { _steps.Receive(command.GetProperty("method").GetString()!, command.GetProperty("params"), null); }
                    catch (ApiException error)
                    {
                        Send(reply, new ApiResponse(id, false, null, new ApiError(error.Code, error.Message) { Dispatch = "not_sent" }));
                        return new { accepted = true };
                    }
                }
                if (_paused && command.GetProperty("method").GetString() is not ("worker.status" or "worker.resume" or "worker.pause" or "worker.cancel" or "worker.stop"))
                {
                    Send(reply, Protocol.Failure(id, new ApiException("worker_paused", "Paused")));
                    return new { accepted = true };
                }
                if (WorkerHandler is not null && !(ComputerEndpoint != null && command.GetProperty("method").GetString() == "window.wait" &&
                    command.GetProperty("params").TryGetProperty("titleContains", out var title) && title.GetString() == "pending") &&
                    command.GetProperty("method").GetString() is not ("worker.status" or "worker.resume" or "worker.pause" or "worker.cancel" or "worker.stop" or "window.capture"))
                {
                    try { Send(reply, new ApiResponse(id, true, WorkerHandler(command.GetProperty("method").GetString()!, command.GetProperty("params")), null)); }
                    catch (Exception error)
                    {
                        ApiResponse failure = Protocol.Failure(id, error);
                        if (ComputerEndpoint != null && error is ApiException { Dispatch: not null } api)
                            failure = failure with { Error = failure.Error! with { Dispatch = api.Dispatch } };
                        Send(reply, failure);
                    }
                    return new { accepted = true };
                }
                switch (command.GetProperty("method").GetString())
                {
                    case "worker.pause":
                        _paused = true;
                        SelectedWindowId = null;
                        if (_waiting is { } interrupted)
                        {
                            string pendingId = interrupted.GetProperty("id").GetString()!;
                            Send(_channel + "-" + pendingId, Protocol.Failure(pendingId, new ApiException("operation_cancelled", "Paused")));
                            _waiting = null;
                        }
                        Send(reply, new ApiResponse(id, true, new { paused = true, inputReleased = true }, null));
                        break;
                    case "worker.resume":
                        _paused = false;
                        Send(reply, new ApiResponse(id, true, new { paused = false }, null));
                        break;
                    case "worker.status":
                        if (ComputerEndpoint != null && LastLaunchManaged)
                        {
                            Send(reply, new ApiResponse(id, true, new { managedComputer = true, computerFeatures = ComputerProtocol.SharedFeatures, paused = _paused,
                                state = _paused ? "paused" : _waiting != null ? "busy" : "ready",
                                inputReleased = true, input = new { held = Array.Empty<object>() },
                                selectedWindowId = SelectedWindowId }, null));
                            break;
                        }
                        Send(reply, new ApiResponse(id, true, new { paused = _paused, busy = _waiting is not null }, null));
                        break;
                    case "worker.cancel":
                        Cancels++;
                        if (_waiting is { } cancelledWait)
                        {
                            string cancelledId = cancelledWait.GetProperty("id").GetString()!;
                            Send(_channel + "-" + cancelledId, Protocol.Failure(cancelledId, new ApiException("operation_cancelled", "Cancelled")));
                            _waiting = null;
                        }
                        Send(reply, new ApiResponse(id, true, new { cancelled = true, paused = _paused, inputReleased = true }, null));
                        break;
                    case "input.drag":
                        if (command.GetProperty("params").TryGetProperty("durationMs", out JsonElement dur) && dur.GetInt32() >= 4000)
                        {
                            _waiting = command;
                            Waits++;
                            break;
                        }
                        Send(reply, new ApiResponse(id, true, new { inserted = true }, null));
                        break;
                    case "window.wait": _waiting = command; Waits++; break;
                    case "worker.stop":
                        Stops++;
                        StopFixture();
                        if (_waiting is { } waiting)
                        {
                            string waitingId = waiting.GetProperty("id").GetString()!;
                            Send(_channel + "-" + waitingId, Protocol.Failure(waitingId, new OperationCanceledException()));
                            _waiting = null;
                        }
                        Send(reply, new ApiResponse(id, true, ComputerEndpoint != null && LastLaunchManaged ?
                            new { stopped = true, inputReleased = true } : new { stopped = true }, null));
                        break;
                    case "input.click":
                        Inputs++;
                        Send(reply, Protocol.Failure(id, new ApiException("focus_changed", "simulated")));
                        break;
                    case "window.capture":
                        string path = Path.Combine(Protocol.LocalData,
                            "AlongDesk", "captures", _channel!, "capture.png");
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        File.WriteAllBytes(path, Png);
                        _capturePaths.Add(path);
                        if (ComputerEndpoint != null && LastLaunchManaged && WorkerHandler != null)
                        {
                            Send(reply, new ApiResponse(id, true, new { path, window = WorkerHandler("window.get", default),
                                source = "screen", captureId = "test-capture", windowId = SelectedWindowId, width = 1, height = 1,
                                imageOrigin = new { x = 0, y = 0 }, capturedAt = DateTimeOffset.UtcNow,
                                surfaces = new[] { new { windowId = SelectedWindowId, x = 0, y = 0, width = 1, height = 1, inputAllowed = true } } }, null));
                            break;
                        }
                        Send(reply, new ApiResponse(id, true, new { path = BreakCapturePath ? "C:\\Windows\\win.ini" : path,
                            captureId = "test-capture", width = 1, height = 1 }, null));
                        break;
                    default: Send(reply, new ApiResponse(id, true, new { windows = Array.Empty<object>() }, null)); break;
                }
                return new { accepted = true };
            default: throw new ApiException("unexpected_mutation", request.Method);
        }
    }

    private object WorkerStatus()
    {
        object? worker = ExistingWorker ? new { channel = "old-worker" } :
            _workerFixture is { HasExited: false } running ? new
            {
                channel = _channel,
                process = new { processId = running.Id, startedAt = running.StartTime.ToUniversalTime().Ticks, sessionId = ChildId },
                owner = ProcessIdentity.Current()
            } : null;
        return new { worker, ownerAlive = worker != null, state = worker == null ? "stopped" : "ready" };
    }

    private void Send(string channel, object payload) =>
        _messages.Send(channel, ChildId, HostId, JsonSerializer.SerializeToElement(payload, Protocol.Json));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopFixture();
        _stop.Cancel();
        string[] paths;
        lock (_sync) paths = [.. _capturePaths.Distinct()];
        foreach (string path in paths)
        {
            if (File.Exists(path)) File.Delete(path);
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
    }
    public void SimulateWorkerExit() => StopFixture();
    private void StopFixture()
    {
        if (_workerFixture is null) return;
        if (!_workerFixture.HasExited) { _workerFixture.Kill(); _workerFixture.WaitForExit(2000); }
        _workerFixture.Dispose();
        _workerFixture = null;
    }
}
