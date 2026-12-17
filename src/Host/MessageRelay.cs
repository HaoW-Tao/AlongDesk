using System.Text.Json;

namespace AlongDesk;

internal sealed record DesktopMessage(string Id, string Channel, uint FromSessionId, uint ToSessionId,
    DateTimeOffset CreatedAt, JsonElement Payload);

internal sealed class MessageRelay
{
    public const int Capacity = 256, ControlCapacity = 32, MaxWaitMs = 5000;
    private sealed record Pending(DesktopMessage Message, bool Control, DateTimeOffset Expires);
    private readonly List<Pending> _pending = [];
    private readonly object _sync = new();
    private TaskCompletionSource _changed = NewSignal();
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DesktopMessage Send(string channel, uint from, uint to, JsonElement payload, bool control = false)
    {
        ValidateChannel(channel);
        if (payload.GetRawText().Length > 16384)
            throw new ApiException("message_too_large", "消息正文最多 16384 个字符；大文件请传路径。");
        lock (_sync)
        {
            Prune();
            if (_pending.Count(p => p.Control == control) >= (control ? ControlCapacity : Capacity))
                throw new ApiException("queue_full", "Pending message capacity reached.");
            DateTimeOffset now = DateTimeOffset.UtcNow, expires = now.AddMinutes(2);
            if (channel.StartsWith(Protocol.WorkerChannelPrefix, StringComparison.Ordinal) && payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("method", out _) && payload.TryGetProperty("deadline", out JsonElement deadline) && deadline.ValueKind == JsonValueKind.String &&
                deadline.TryGetDateTimeOffset(out DateTimeOffset requested) && requested < expires) expires = requested;
            if (expires <= now) throw new ApiException("timeout", "Message already expired.");
            DesktopMessage message = new(Guid.NewGuid().ToString("N"), channel, from, to, now, payload.Clone());
            _pending.Add(new(message, control, expires));
            Pulse();
            return message;
        }
    }

    public DesktopMessage[] Receive(string channel, uint sessionId)
    {
        ValidateChannel(channel);
        lock (_sync) { Prune(); return Read(channel, sessionId); }
    }

    public async Task<object?> ReceiveAsync(string channel, uint sessionId, int waitMs, CancellationToken cancellation = default)
    {
        ValidateChannel(channel);
        if (waitMs is < 0 or > MaxWaitMs) throw new ArgumentException($"waitMs: 0..{MaxWaitMs}.");
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(waitMs);
        while (true)
        {
            Task changed;
            lock (_sync)
            {
                Prune();
                DesktopMessage[] messages = Read(channel, sessionId);
                if (messages.Length > 0 || waitMs == 0 || limit.IsCancellationRequested) return new { messages };
                changed = _changed.Task;
            }
            try { await changed.WaitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            { return new { messages = Array.Empty<DesktopMessage>() }; }
        }
    }

    public int Ack(string channel, uint sessionId, string[] ids)
    {
        ValidateChannel(channel);
        lock (_sync) return _pending.RemoveAll(p => p.Message.Channel == channel && p.Message.ToSessionId == sessionId &&
            ids.Contains(p.Message.Id, StringComparer.Ordinal));
    }

    public int Clear(string? workerChannel = null)
    {
        lock (_sync)
        {
            int count = _pending.RemoveAll(p => workerChannel is null || p.Message.Channel == workerChannel ||
                p.Message.Channel.StartsWith(workerChannel + "-", StringComparison.Ordinal));
            Pulse();
            return count;
        }
    }

    private DesktopMessage[] Read(string channel, uint sessionId) => _pending
        .Where(p => p.Message.Channel == channel && p.Message.ToSessionId == sessionId)
        .OrderByDescending(p => p.Control).Take(8).Select(p => p.Message).ToArray();
    private void Prune() => _pending.RemoveAll(p => p.Expires <= DateTimeOffset.UtcNow);
    private void Pulse() { TaskCompletionSource previous = _changed; _changed = NewSignal(); previous.TrySetResult(); }

    private static void ValidateChannel(string channel)
    {
        if (string.IsNullOrWhiteSpace(channel) || channel.Length > 80)
            throw new ArgumentException("channel 需要 1～80 个字符。");
    }
}
