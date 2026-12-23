using System.Text.Json;

namespace AlongDesk;

internal sealed record RegisteredWorker(string Channel, ProcessIdentity Process, ProcessIdentity Owner,
    bool Paused, bool InputReleased, bool AllowAnyExecutable = false, string? DirectPipe = null);

internal sealed class WorkerRegistration(MessageRelay relay, uint parentSessionId, string instanceId)
{
    private RegisteredWorker? _current;
    public RegisteredWorker? Current => _current is { } worker && worker.Process.IsAlive() ? worker : null;

    public object Register(JsonElement p, uint childSessionId)
    {
        RegisteredWorker worker = p.Deserialize<RegisteredWorker>(Protocol.Json) ?? throw new ArgumentException("Worker registration required.");
        if (worker.Process.SessionId != childSessionId || worker.Owner.SessionId != parentSessionId ||
            !worker.Process.IsAlive() || !worker.Owner.IsAlive() ||
            !worker.Channel.StartsWith(Protocol.WorkerChannelPrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(worker.Channel[Protocol.WorkerChannelPrefix.Length..], "N", out _))
            throw new ApiException("session_changed", "Worker or owner identity changed.");
        if (Current is { } existing && (existing.Channel != worker.Channel || existing.Process != worker.Process || existing.Owner != worker.Owner))
            throw new ApiException("busy", "A worker is already running in this child session.");
        if (_current is { } previous && previous.Channel != worker.Channel) relay.Clear(previous.Channel);
        _current = worker;
        return new { registered = true };
    }

    public void Remove(string channel, bool clear)
    {
        if (_current?.Channel != channel) return;
        _current = null;
        if (clear) relay.Clear(channel);
    }

    public void Clear() { if (_current is { } worker) relay.Clear(worker.Channel); _current = null; }

    public object Snapshot() => Current is { } worker
        ? new { state = worker.Paused ? "paused" : "running", worker = (object?)worker, ownerAlive = worker.Owner.IsAlive() }
        : new { state = "stopped", worker = (object?)null, ownerAlive = false };

    public async Task<object?> ControlAsync(string method, CancellationToken cancellation, string? managedStep = null)
    {
        RegisteredWorker? worker = Current;
        if (worker is null)
        {
            if (method is "worker.status" or "worker.stop") return Snapshot();
            throw new ApiException("worker_stopped", "No worker is running.");
        }
        string id = Guid.NewGuid().ToString("N"), reply = worker.Channel + "-" + id;
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        object parameters = managedStep != null && method is ("worker.cancel" or "worker.pause")
            ? new { _managedStep = managedStep } : new { };
        relay.Send(worker.Channel, parentSessionId, worker.Process.SessionId, JsonSerializer.SerializeToElement(new
        {
            id, workerId = worker.Channel[Protocol.WorkerChannelPrefix.Length..], instanceId,
            sessionId = worker.Process.SessionId, method, @params = parameters, deadline = DateTimeOffset.UtcNow.AddSeconds(8)
        }, Protocol.Json), control: true);
        while (true)
        {
            JsonElement inbox = JsonSerializer.SerializeToElement(await relay.ReceiveAsync(reply, parentSessionId, 1000, limit.Token), Protocol.Json);
            foreach (JsonElement envelope in inbox.GetProperty("messages").EnumerateArray())
            {
                relay.Ack(reply, parentSessionId, [envelope.GetProperty("id").GetString()!]);
                JsonElement response = envelope.GetProperty("payload");
                if (!response.GetProperty("ok").GetBoolean())
                    throw new ApiException(response.GetProperty("error").GetProperty("code").GetString()!, response.GetProperty("error").GetProperty("message").GetString()!);
                if (method == "worker.stop")
                    while (worker.Process.IsAlive()) await Task.Delay(50, limit.Token).ConfigureAwait(false);
                return response.GetProperty("result").Clone();
            }
            if (!worker.Process.IsAlive())
            {
                if (method == "worker.stop") return new { stopped = true, state = "stopped" };
                throw new ApiException("worker_stopped", "Worker exited.");
            }
        }
    }
}
