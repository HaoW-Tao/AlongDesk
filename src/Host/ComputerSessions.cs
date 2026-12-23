using System.Diagnostics;
using System.Text.Json;
using static AlongDesk.ComputerProtocol;

namespace AlongDesk;

// One registered Worker per child, whether the owner uses the SDK, Bridge, MCP, or short CLI calls.
internal sealed class ComputerSessions(uint hostId, string instanceId, string workerPath, Func<string, Task<bool>> releaseForwarded, Action? onChanged = null,
    Func<SessionIdentity?>? currentLogin = null)
{
    private readonly object _gate = new();
    private readonly List<ComputerSession> _history = [];
    private ComputerSession? _current;
    private long _lastSweep;
    private bool _takeover, _shutdown;

    internal string? State { get { lock (_gate) return _current?.State; } }
    internal bool Accepts(string channel)
    {
        lock (_gate) return _current is { } current && current.Channel == channel && !current.Terminal &&
            current.State is not ("closing" or "stop_unconfirmed");
    }

    internal void WorkerChanged(RegisteredWorker worker)
    {
        ComputerSession? current;
        lock (_gate) current = _current;
        if (current?.Channel == worker.Channel)
        {
            current.WorkerChanged(worker);
            onChanged?.Invoke();
        }
    }

    internal void Tick()
    {
        ComputerSession? current;
        lock (_gate)
        {
            current = _current;
            if (_lastSweep == 0 || Stopwatch.GetElapsedTime(_lastSweep) > TimeSpan.FromMinutes(1))
            {
                _lastSweep = Stopwatch.GetTimestamp();
                _ = Task.Run(ComputerObservation.SweepExpired);
            }
        }
        current?.Tick();
    }

    internal string? Interrupt(bool? takeover = null, bool lost = false, bool shutdown = false)
    {
        ComputerSession? current;
        lock (_gate)
        {
            _shutdown |= shutdown;
            if (takeover.HasValue) _takeover = takeover.Value;
            current = _current;
        }
        string? step = current?.Interrupt(takeover, lost || shutdown);
        onChanged?.Invoke();
        return step;
    }

    internal Task<JsonElement>? CloseCurrent()
    {
        lock (_gate) return _current?.CloseAsync();
    }

    internal async Task<JsonElement> DispatchAsync(ApiRequest request, CancellationToken cancellation)
    {
        string method = request.Method;
        JsonElement p = request.Params;
        string? connection = p.Text("_connection");
        if (connection != null && (!Guid.TryParseExact(connection, "N", out _) || request.PeerProcessId <= 0))
            throw new ArgumentException("Invalid MCP connection.");
        if (method == "computer.status" && p.Field("probe") != null)
            return ComputerProbe.Run(p, host: true);
        string? computerId = p.Text("computerId"), openId = p.Text("openRequestId");
        if (method == "computer.status" && computerId == null && openId == null)
        {
            p.Only("_connection");
            var snapshot = await new PipeClient(hostId).CallAsync("session.status", new { }, cancellation);
            return Json(new { computerProtocol = ComputerProtocol.Version, computerFeatures = ComputerProtocol.AllFeatures, instanceId, ready = snapshot.Flag("ready"),
                connected = snapshot.Flag("connected"), sessionRoute = snapshot.Text("sessionRoute") ?? "rdp", hostDesktop = snapshot.Text("hostDesktop"),
                hostDesktopInteractive = snapshot.Flag("hostDesktopInteractive"), childSessionId = snapshot.Field("childSessionId"),
                occupied = State != null || snapshot.Field("worker")?.Field("worker") != null,
                takeoverActive = snapshot.Field("viewer")?.Flag("takeoverActive") == true,
                appliedRedirectClipboard = snapshot.Flag("appliedRedirectClipboard") });
        }
        ComputerSession session;
        lock (_gate)
        {
            if (method == "computer.open")
            {
                p.Only("route", "_generation", "_instance", "_child", "_connection", "openRequestId", "idleSeconds", "timeoutSeconds", "defaultTransport", "inputMethod", "allowedExecutables");
                string[] paths = ValidateOpen(p);
                if (_shutdown || p.Text("_instance") != instanceId || p.Field("_child")?.GetUInt32() is not uint child)
                    throw new ApiException("session_changed", "Host or child session changed.");
                var login = currentLogin?.Invoke();
                if (currentLogin != null && (login?.SessionId != child ||
                    p.Field("_generation") is { } generation && generation.GetGuid() != login.Generation))
                    throw SessionCoordinator.Changed();
                Protocol.RequireRoute(Protocol.Route(p), login?.Route);
                if (_takeover) throw new ApiException("busy", "User takeover is active.");
                string hash = Digest(p, "timeoutSeconds", "_connection");
                var existing = _history.Find(x => x.OpenId == openId);
                if (existing != null)
                {
                    if (!existing.OwnedBy(connection, request.PeerProcessId)) throw new ApiException("busy", "Another connection owns this request.");
                    if (existing.Hash != hash) throw new ApiException("operation_conflict", "openRequestId was already used with different settings.");
                    return existing.Snapshot();
                }
                if (_current != null) throw new ApiException("busy", "The child desktop is in use.");
                ProcessIdentity? peer = null;
                if (connection != null)
                {
                    using var process = Process.GetProcessById(request.PeerProcessId);
                    peer = new(process.Id, process.StartTime.ToUniversalTime().Ticks, hostId);
                    if (!peer.IsAlive()) throw new ApiException("session_changed", "MCP owner exited.");
                }
                session = new(hostId, instanceId, child, workerPath, paths, p, hash, peer, releaseForwarded, Retire, login);
                _history.Add(session);
                _current = session;
                session.Start();
            }
            else
            {
                if (method == "computer.close" && computerId == null && connection != null)
                {
                    p.Only("_connection");
                    if (_current == null || !_current.OwnedBy(connection, request.PeerProcessId))
                        return Json(new { owned = false });
                    session = _current;
                }
                else
                {
                    if (computerId == null && !(method == "computer.status" && openId != null))
                        throw new ArgumentException("computerId is required.");
                    session = _history.Find(x => (computerId == null || computerId == x.Id) && (openId == null || openId == x.OpenId))
                        ?? throw new ApiException("computer_unavailable", "Unknown or expired computerId/openRequestId. Check the current Host.");
                    if (!session.OwnedBy(connection, request.PeerProcessId) &&
                        !(method == "computer.status" && session.Terminal && openId != null))
                        throw new ApiException("computer_unavailable", "This connection does not own the task.");
                }
            }
        }
        if (method == "computer.open")
        {
            onChanged?.Invoke();
            _ = session.Opening.ContinueWith(_ => onChanged?.Invoke(), TaskScheduler.Default);
            await Task.WhenAny(session.Opening, Task.Delay(3500, cancellation));
            onChanged?.Invoke();
            return session.Snapshot();
        }
        return await session.DispatchAsync(method, p, cancellation);
    }

    private void Retire(ComputerSession session)
    {
        bool changed = false;
        lock (_gate)
        {
            if (_current == session)
            {
                _current = null;
                changed = true;
            }
            while (_history.Count > 16) _history.RemoveAt(0);
        }
        if (changed) onChanged?.Invoke();
    }
}
