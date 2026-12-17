using System.Text.Json;

namespace AlongDesk;

internal sealed record HostEvent(long Sequence, DateTimeOffset Time, string Type, object Data);

// The UI publishes; readers wait outside the UI thread. The signal is replaced under the same lock as the queue.
internal sealed class EventBuffer(string instanceId)
{
    public const int Capacity = 128, PageSize = 32, MaxWaitMs = 25000;
    private readonly object _gate = new();
    private readonly Queue<HostEvent> _events = new();
    private TaskCompletionSource _changed = NewSignal();
    public long Latest { get { lock (_gate) return _latest; } }
    private long _latest;
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Add(string type, object data)
    {
        lock (_gate)
        {
            _events.Enqueue(new(++_latest, DateTimeOffset.UtcNow, type, data));
            while (_events.Count > Capacity) _events.Dequeue();
            TaskCompletionSource previous = _changed;
            _changed = NewSignal();
            previous.TrySetResult();
        }
    }

    public async Task<object?> ReadAsync(JsonElement p)
    {
        long after = p.TryGetProperty("after", out JsonElement cursor) ? cursor.GetInt64() : 0;
        int waitMs = p.TryGetProperty("waitMs", out JsonElement wait) ? wait.GetInt32() : 0;
        if (after < 0 || waitMs is < 0 or > MaxWaitMs) throw new ArgumentException("after >= 0; waitMs: 0..25000.");
        if (p.TryGetProperty("instanceId", out JsonElement instance) && instance.GetString() != instanceId)
            throw new ApiException("session_changed", "Host instance changed. Restart the event cursor.");
        Task signal;
        lock (_gate)
        {
            if (after > _latest) throw new ApiException("invalid_cursor", "Event cursor is ahead of this host.");
            signal = after == _latest ? _changed.Task : Task.CompletedTask;
        }
        bool timedOut = false;
        if (waitMs > 0)
        {
            try { await signal.WaitAsync(TimeSpan.FromMilliseconds(waitMs)).ConfigureAwait(false); }
            catch (TimeoutException) { timedOut = true; }
        }
        lock (_gate)
        {
            HostEvent[] events = _events.Where(item => item.Sequence > after).Take(PageSize).ToArray();
            return new { instanceId, events, next = events.Length > 0 ? events[^1].Sequence : after,
                latest = _latest, truncated = _events.Count > 0 && after < _events.Peek().Sequence - 1,
                timedOut = timedOut && events.Length == 0 };
        }
    }
}
