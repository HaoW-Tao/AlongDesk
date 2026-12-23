using System.Diagnostics;
using System.Text.Json;
using static AlongDesk.ComputerProtocol;

namespace AlongDesk;

internal sealed partial class ComputerSession
{
    private readonly object _gate = new();
    private readonly uint _child;
    private readonly SessionIdentity? _login;
    private readonly string _instance;
    private readonly AlongDeskClient _client;
    private readonly string[] _paths;
    private readonly string _transport;
    private readonly string? _requestedIme;
    private readonly bool _explicitIme;
    private string? _previousIme, _activeIme;
    private bool _imeLocked;
    private string _guardStatus = "preserved", _restoration = "not_required";
    private string[] _features = [];
    private const int OperationSeconds = 125;
    private readonly string? _connection;
    private readonly ProcessIdentity? _peer;
    private readonly int _idle;
    private readonly Func<string, Task<bool>> _releaseForwarded;
    private readonly Action<ComputerSession> _retire;
    private long _lastActivity = Stopwatch.GetTimestamp();
    private string _state = "opening";
    private bool _takeover, _controlling, _lost, _checking, _held, _released;
    private bool _workerPaused;
    private JsonElement? _error, _input;
    private JsonElement? _transports, _capture;
    private string? _window, _active, _last;
    private string? _workerChannel;
    private string? _step;
    internal string Channel { get; } = Protocol.WorkerChannelPrefix + Guid.NewGuid().ToString("N");
    private ComputerObservation? _view;
    private CancellationTokenSource? _operation;
    private TaskCompletionSource? _drained;
    private Task<JsonElement>? _close;
    private readonly SemaphoreSlim _control = new(1, 1);
    private readonly Dictionary<string, string> _digests = [];
    private readonly Dictionary<string, JsonElement> _receipts = [];
    private readonly Queue<string> _completed = new();

    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal string OpenId { get; }
    internal string Hash { get; }
    internal string State { get { lock (_gate) return _state; } }
    internal bool Terminal => State is "closed" or "failed" or "lost";
    internal Task Opening { get; private set; } = Task.CompletedTask;

    internal ComputerSession(uint hostId, string instance, uint child, string worker, string[] paths, JsonElement p,
        string hash, ProcessIdentity? peer, Func<string, Task<bool>> releaseForwarded, Action<ComputerSession> retire, SessionIdentity? login)
    {
        _instance = instance;
        _child = child;
        _login = login;
        _paths = paths;
        _transport = p.Text("defaultTransport") ?? "sendInput";
        string? ime = p.Text("inputMethod");
        _explicitIme = ime != null;
        _requestedIme = string.Equals(ime, "preserve", StringComparison.OrdinalIgnoreCase) ? null : (ime ?? "plainLayout");
        _idle = p.Field("idleSeconds")?.GetInt32() ?? 900;
        _connection = p.Text("_connection");
        _peer = peer;
        _releaseForwarded = releaseForwarded;
        _retire = retire;
        OpenId = p.Id("openRequestId");
        Hash = hash;
        _client = new(hostId, worker, new WorkerStartOptions { AllowAnyExecutable = paths.Length == 0, DefaultTransport = _transport }, paths)
            { ManagedTarget = (Channel, instance, child, login?.Generation) };
    }

    internal bool OwnedBy(string? connection, int pid) =>
        _connection == connection && (_peer == null || _peer.ProcessId == pid && _peer.IsAlive());

    internal void Start() => Opening = Task.Run(StartAsync);

    private async Task StartAsync()
    {
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(95));
            await VerifyAsync(timeout.Token, starting: true);
            WorkerBinding worker = await _client.StartWorkerAsync(timeout.Token);
            _workerChannel = worker.DesktopId;
            if (worker.InstanceId != _instance || worker.SessionId != _child)
                throw new ApiException("session_changed", "Child changed during startup.");
            await VerifyAsync(timeout.Token);
            JsonElement confirmed = (await _client.GetWorkerStatusAsync(timeout.Token)).Result;
            if (!confirmed.Flag("managedComputer"))
                throw new ApiException("version_mismatch", "Worker did not confirm the managed protocol.");
            await ApplyInputMethodGuardAsync(timeout.Token);
            lock (_gate)
            {
                if (_state != "opening") return;
                _features = EffectiveFeatures(confirmed.Field("computerFeatures")?.Deserialize<string[]>());
                _transports = confirmed.Field("inputTransports");
                _capture = confirmed.Field("windowCapture");
                _input = confirmed.Field("input");
                _released = confirmed.Flag("inputReleased");
                _workerPaused = confirmed.Flag("paused");
                _view = new(Id, ReadAsync, worker.DirectPipe is not null);
                _state = _workerPaused ? "paused" : "ready";
                Touch();
            }
        }
        catch (Exception ex)
        {
            bool clean = true;
            try { await _client.StopWorkerAsync(); }
            catch { clean = false; }
            lock (_gate)
            {
                _error = Error(ex);
                if (_state == "closing") return;
                _state = clean ? "failed" : "stop_unconfirmed";
            }
            if (clean) _retire(this);
        }
    }

    private void Touch() => _lastActivity = Stopwatch.GetTimestamp();
    private static JsonElement Error(Exception ex) => Json(new { code = Protocol.ErrorCode(ex), message = ex.GetBaseException().Message });
    private bool Reclaimable => _state == "ready" && !_held && !_takeover && !_controlling && _operation == null;
    internal JsonElement Snapshot(string? operationId = null)
    {
        lock (_gate)
        {
            JsonElement? receipt = null;
            string? key = operationId ?? _last;
            if (key != null && _receipts.TryGetValue(key, out var found)) receipt = found;
            else if (operationId != null) throw new ApiException("receipt_unavailable", "No retained receipt. Inspect current state before deciding what to do.");
            return Json(new
            {
                computerId = Id, openRequestId = OpenId, state = _state, instanceId = _instance, childSessionId = _child, sessionRoute = _login?.Route ?? "rdp",
                computerProtocol = ComputerProtocol.Version, computerFeatures = _features,
                inputMethodGuard = new { requested = _requestedIme ?? "preserve", previous = _previousIme,
                    effective = _activeIme, locked = _imeLocked, status = _guardStatus, restoration = _restoration },
                allowedExecutables = _paths, allowAnyExecutable = _paths.Length == 0,
                defaultTransport = _transport, inputMethod = _activeIme, viewerProtected = !_takeover && _state is not ("paused" or "closed" or "failed" or "lost"),
                selectedWindowId = _window, input = _input, takeoverActive = _takeover,
                inputTransports = _transports, windowCapture = _capture,
                currentOperationId = _active, latestObservationId = _view?.LatestId, receipt, error = _error,
                stopped = _state == "closed", inputReleased = _released, applicationsPreserved = true, idleSeconds = _idle,
                expiresAt = Reclaimable ? (DateTimeOffset?)DateTimeOffset.UtcNow.AddSeconds(_idle).Subtract(Stopwatch.GetElapsedTime(_lastActivity)) : null
            });
        }
    }

    private async Task VerifyAsync(CancellationToken ct, bool starting = false, bool allowTakeover = false)
    {
        var s = await _client.CallHostAsync("session.status", cancellationToken: ct);
        if (_login != null && (_login.Route != (s.Text("sessionRoute") ?? "rdp") ||
                _login.Generation != s.Field("sessionGeneration")?.GetGuid()) ||
            !s.Flag("ready") || !s.Flag("connected") || s.Text("instanceId") != _instance ||
            s.Field("childSessionId")?.GetUInt32() != _child || !s.Flag("hostDesktopInteractive") ||
            !string.Equals(s.Text("hostDesktop"), "Default", StringComparison.OrdinalIgnoreCase))
            throw new ApiException("session_changed", "Check the child session and Host instance.");
        if (!allowTakeover && s.Field("viewer")?.Flag("takeoverActive") == true)
            throw new ApiException("busy", "User takeover is active.");
        var registered = s.Field("worker")?.Field("worker");
        if (starting)
        {
            if (registered != null) throw new ApiException("busy", "A Worker is already registered.");
            return;
        }
        if (_client.Worker is not { } binding || registered?.Text("channel") != binding.DesktopId ||
            registered?.Field("process")?.Field("processId")?.GetInt32() != binding.WorkerProcessId ||
            registered?.Field("owner")?.Field("processId")?.GetInt32() != Environment.ProcessId)
            throw new ApiException("session_changed", "The registered Worker changed.");
    }

    internal void Tick()
    {
        lock (_gate)
        {
            if (_state == "closing" || Terminal) return;
            if (_peer != null && !_peer.IsAlive() || Reclaimable && Stopwatch.GetElapsedTime(_lastActivity).TotalSeconds >= _idle)
            {
                _ = CloseAsync();
                return;
            }
            if (_checking || _state is not ("ready" or "paused") || _operation != null || _controlling) return;
            _checking = true;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
                await VerifyAsync(timeout.Token, allowTakeover: true);
                if (_held) await RefreshAsync(timeout.Token);
            }
            catch (ApiException ex) when (ex.Code is "session_changed" or "worker_stopped") { Interrupt(null, true); }
            catch (Exception) { /* A temporary pipe failure is not proof of exit. */ }
            finally { lock (_gate) _checking = false; }
        });
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        if (!await _control.WaitAsync(0, ct)) return;
        try
        {
            lock (_gate) if (_state is not ("ready" or "paused" or "running") || _controlling) return;
            var status = (await _client.GetWorkerStatusAsync(ct)).Result;
            lock (_gate)
            {
                if (_state is not ("ready" or "paused" or "running") || _controlling) return;
                _input = status.Field("input");
                _window = status.Text("selectedWindowId");
                _held = _input?.Field("held")?.GetArrayLength() > 0;
                _released = status.Flag("inputReleased");
                if (_operation == null && status.Text("state") is "paused" or "ready")
                {
                    if (_state != status.Text("state")) _view?.Invalidate();
                    _state = status.Text("state")!;
                    _workerPaused = _state == "paused";
                }
            }
        }
        finally { _control.Release(); }
    }

    internal void WorkerChanged(RegisteredWorker worker)
    {
        lock (_gate)
        {
            if (_state is not ("ready" or "paused" or "running")) return;
            if (worker.Paused != _workerPaused)
            {
                _workerPaused = worker.Paused;
                _view?.Invalidate();
                _window = null;
                if (_operation == null) _state = worker.Paused ? "paused" : "ready";
                Touch();
            }
            if (worker.InputReleased) { _held = false; _released = true; _input = null; }
        }
    }

    internal string? Interrupt(bool? takeover = null, bool lost = false)
    {
        lock (_gate)
        {
            if (Terminal) return null;
            if (takeover.HasValue) _takeover = takeover.Value;
            _view?.Invalidate();
            _operation?.Cancel();
            _lost |= lost;
            if (lost) _ = CloseAsync();
            return _step;
        }
    }

    internal async Task<JsonElement> DispatchAsync(string method, JsonElement p, CancellationToken cancellation)
    {
        switch (method)
        {
            case "computer.status":
                p.Only("computerId", "openRequestId", "operationId", "_connection");
                if (State is "ready" or "paused")
                {
                    try { await RefreshAsync(cancellation); }
                    catch (ApiException ex) when (ex.Code is "worker_stopped" or "session_changed") { Interrupt(null, true); }
                    catch (ApiException ex) when (ex.Code == "busy") { }
                }
                return Snapshot(p.Text("operationId"));
            case "computer.control": return await ControlAsync(p);
            case "computer.close":
                p.Only("computerId", "_connection");
                return await CloseAsync();
            case "computer.observe": case "computer.act": break;
            default: throw new ArgumentException("Unknown computer method.");
        }

        string? op = method == "computer.act" ? p.Id("operationId") : null;
        string hash = Digest(p, "_connection");
        CancellationTokenSource work;
        lock (_gate)
        {
            if (op != null && _digests.TryGetValue(op, out string? previous))
            {
                if (previous != hash) throw new ApiException("operation_conflict", "This operationId already describes a different action.");
                return _receipts.TryGetValue(op, out var receipt) ? receipt :
                    throw new ApiException("receipt_unavailable", "Receipt expired. This operation will not be replayed.");
            }
            if (_takeover || _controlling || _operation != null || _state != "ready")
                throw new ApiException(_state == "paused" ? "paused" : _state is "ready" or "opening" or "running" ? "busy" : "computer_unavailable",
                    $"Task is {_state}. Check computer.status.");
            cancellation.ThrowIfCancellationRequested();
            work = op == null ? CancellationTokenSource.CreateLinkedTokenSource(cancellation) : new();
            work.CancelAfter(TimeSpan.FromSeconds(OperationSeconds));
            _operation = work;
            _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _state = "running";
            _active = op;
            if (op != null)
            {
                _last = op;
                _digests[op] = hash;
                _receipts[op] = Json(new { computerId = Id, operationId = op, state = "running", dispatch = "not_sent" });
            }
        }
        try
        {
            if (op != null) return await ActAsync(op, p, work.Token, cancellation);
            await VerifyAsync(work.Token);
            var result = await _view!.ObserveAsync(p, work.Token);
            work.Token.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            lock (_gate)
            {
                if (work.IsCancellationRequested) _view?.Invalidate();
                work.Dispose();
                _operation = null;
                _active = null;
                _step = null;
                _drained!.TrySetResult();
                _drained = null;
                if (_state == "running") _state = _workerPaused ? "paused" : "ready";
                Touch();
            }
        }
    }

    private async Task<JsonElement> ControlAsync(JsonElement p)
    {
        p.Only("computerId", "action", "operationId", "_connection");
        string action = p.Id("action");
        string? step;
        Task? drain;
        if (action is not ("cancel" or "pause" or "resume")) throw new ArgumentException("Unknown control.");
        lock (_gate)
        {
            if (_controlling || _state is not ("ready" or "paused" or "running") || action == "resume" && (_takeover || _operation != null))
                throw new ApiException("busy", "Task is not available for this control.");
            if (action == "cancel" && p.Id("operationId") != _active)
                throw new ApiException("operation_not_active", "Cancellation only applies to the active operation.");
            _controlling = true;
            // A held key needs release even between steps. Never send an unscoped cancel.
            step = _step ?? (action == "cancel" && _held ? Guid.NewGuid().ToString("N") : null);
            drain = _drained?.Task;
            _view?.Invalidate();
            _operation?.Cancel();
        }
        await _control.WaitAsync();
        try
        {
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(12));
            if (action == "cancel" && step == null)
            {
                if (drain != null) await drain.WaitAsync(limit.Token);
                return Snapshot();
            }
            await VerifyAsync(limit.Token, allowTakeover: action != "resume");
            lock (_gate) if (action == "resume" && _takeover || _state == "closing") throw new ApiException("busy", "User takeover or close in progress.");
            var status = (await _client.CallWorkerAsync("worker." + action,
                step == null ? null : new { _managedStep = step }, limit.Token)).Result;
            if (drain != null) await drain.WaitAsync(limit.Token);
            lock (_gate)
            {
                if (_state != "closing" && action != "cancel")
                {
                    _workerPaused = action == "pause";
                    _state = _workerPaused ? "paused" : "ready";
                }
                _held = false;
                _released = status.Flag("inputReleased");
                _input = status.Field("input");
                if (action != "cancel") _window = null;
                Touch();
                return Snapshot();
            }
        }
        finally { lock (_gate) _controlling = false; _control.Release(); }
    }

    internal Task<JsonElement> CloseAsync()
    {
        lock (_gate)
        {
            if (Terminal) return Task.FromResult(Snapshot());
            if (_close is { IsCompleted: false }) return _close;
            _state = "closing";
            _view?.Invalidate();
            _operation?.Cancel();
            return _close = Task.Run(StopAsync);
        }
    }

    private async Task<JsonElement> StopAsync()
    {
        await Opening;
        await _control.WaitAsync();
        bool retire = false;
        try
        {
            await _client.StopWorkerAsync();
            Task? drained;
            lock (_gate) drained = _drained?.Task;
            if (drained != null) await drained.WaitAsync(TimeSpan.FromSeconds(12));
            // Keep the original binding across retries, even once the SDK drops its stopped Worker.
            bool released = _workerChannel == null || _client.ReleaseConfirmed;
            bool forwardedReleased = _workerChannel == null || await _releaseForwarded(_workerChannel);
            await RestoreInputMethodGuardAsync();
            lock (_gate)
            {
                _view?.Dispose();
                _view = null;
                _held = false;
                _released = released && forwardedReleased;
                _window = null;
                _input = null;
                _state = !forwardedReleased ? "stop_unconfirmed" : !released || _lost ? "lost" : "closed";
                _error = _released ? null : Error(new ApiException("stop_unconfirmed", "Worker exited without input release confirmation."));
                retire = Terminal;
            }
        }
        catch (Exception ex) { lock (_gate) { _state = "stop_unconfirmed"; _error = Error(ex); } }
        finally { _control.Release(); }
        if (retire) _retire(this);
        return Snapshot();
    }

    private async Task ApplyInputMethodGuardAsync(CancellationToken ct)
    {
        if (_requestedIme == null) return;
        try
        {
            var before = await _client.CallHostAsync("inputMethod.list", new { sessionGeneration = _login?.Generation, sessionId = _child }, ct);
            _previousIme = before.Text("activeId");
            bool alreadyLocked = before.Flag("locked");
            if (alreadyLocked && !_explicitIme)
            {
                _guardStatus = "inherited";
                _imeLocked = true;
                _activeIme = before.Text("selectedId") ?? before.Text("activeId");
                return;
            }
            var applied = await _client.CallHostAsync("inputMethod.set",
                new { sessionGeneration = _login?.Generation, sessionId = _child, id = _requestedIme, locked = true, scope = "worker" }, ct);
            _activeIme = applied.Text("selectedId") ?? applied.Text("activeId");
            _imeLocked = applied.Flag("locked");
            _guardStatus = _imeLocked ? "applied" : "degraded";
            if (!alreadyLocked && _previousIme != null) _restoration = "pending";
        }
        catch (ApiException ex) when (!_explicitIme && ex.Code is "unknown_method" or "unexpected_mutation" or "input_method_unavailable" or "input_method_unconfirmed")
        {
            _guardStatus = "degraded";
        }
    }

    private async Task RestoreInputMethodGuardAsync()
    {
        if (_restoration != "pending") return;
        if (_takeover) { _restoration = "preserved"; return; }
        try
        {
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(8));
            var restored = await _client.CallHostAsync("inputMethod.set",
                new { sessionGeneration = _login?.Generation, sessionId = _child, id = _previousIme, locked = false }, limit.Token);
            _activeIme = restored.Text("activeId");
            _imeLocked = restored.Flag("locked");
            _restoration = !_imeLocked && _activeIme == _previousIme ? "restored" : "restore_failed";
        }
        catch { _restoration = "restore_failed"; }
    }
}
