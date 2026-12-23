using System.Text.Json;
using static AlongDesk.NativeDesktop;

namespace AlongDesk;

internal sealed record InputKey(ushort VirtualKey, ushort ScanCode, bool Extended, bool ScanMode)
{
    public string Id => $"key:{ScanCode}:{Extended}";
    public Input Event(bool up) => ScanMode ? ScanKey(ScanCode, up, Extended) : Key(VirtualKey, up, Extended);
}

// One instance belongs to one Worker. The sender is also used by the non-interactive tests.
internal sealed class InputSession(Func<Input[], string, bool, CancellationToken, Task> send,
    Func<Input[], string, bool, CancellationToken, Task>? cleanup = null, Action? beforeSend = null,
    Func<DispatchEvidence?>? evidence = null)
{
    private sealed record Held(string Id, Input Down, Input Up, string Transport, int VirtualKey)
    {
        public long? Deadline { get; set; }
        public DateTimeOffset? ReleaseAt { get; set; }
    }
    private readonly List<Held> _held = [];
    private readonly object _gate = new();
    // Only managed workers have a second sender (expiry). Never hold the snapshot lock across I/O.
    private readonly SemaphoreSlim? _sender = cleanup is null ? null : new(1, 1);
    private readonly SemaphoreSlim? _changed = cleanup is null ? null : new(0, 1);
    private int _expiryVersion;
    public int ExpiryVersion => Volatile.Read(ref _expiryVersion);
    private volatile bool _releaseFailed;
    public bool Released { get { lock (_gate) return _held.Count == 0; } }
    public bool ReleaseFailed => _releaseFailed;
    public object Snapshot()
    {
        lock (_gate)
        {
            if (_sender is not null)
                return new { held = _held.Select(h => new { id = h.Id, transport = h.Transport, releaseAt = h.ReleaseAt }).ToArray(),
                    releaseFailed = _releaseFailed, expiryVersion = _expiryVersion };
            return new { held = _held.Select(h => new { id = h.Id, transport = h.Transport }).ToArray(), releaseFailed = _releaseFailed };
        }
    }
    public bool Owns(string id) { lock (_gate) return _held.Any(h => h.Id == id); }
    public string? TransportFor(string id) { lock (_gate) return _held.FirstOrDefault(h => h.Id == id)?.Transport; }
    public string KeyIdForRelease(InputKey key, bool raw)
    {
        lock (_gate)
        {
            // A keyboard layout change between down/up must not change the release scan code.
            if (!raw)
            {
                Held? original = _held.FirstOrDefault(h => h.VirtualKey == key.VirtualKey &&
                    h.Id.StartsWith("key:", StringComparison.Ordinal) && ((h.Down.Data.Keyboard.Flags & 1) != 0) == key.Extended);
                if (original is not null) return original.Id;
            }
            return key.Id;
        }
    }
    public bool OwnsVirtualKey(int key)
    {
        lock (_gate) return _held.Any(h => h.VirtualKey == key ||
            key == 16 && h.VirtualKey is 160 or 161 || key == 17 && h.VirtualKey is 162 or 163 ||
            key == 18 && h.VirtualKey is 164 or 165);
    }

    public static string Transport(JsonElement p, string defaultTransport = "sendInput")
    {
        string value = p.TryGetProperty("transport", out var transport) ? transport.GetString()! : defaultTransport;
        if (value is not ("sendInput" or "rdp")) throw new ArgumentException("transport must be sendInput or rdp.");
        return value;
    }

    public static InputKey Resolve(JsonElement p, string? name = null)
    {
        IntPtr layout = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _));
        bool raw = p.TryGetProperty("scanCode", out var scanValue);
        if (raw && (name is not null || p.TryGetProperty("key", out _))) throw new ArgumentException("Use key or scanCode, not both.");
        if (raw)
        {
            int scan = scanValue.GetInt32();
            if (scan is < 1 or > 127) throw new ArgumentException("scanCode must be a set-1 make code 1..127; use extended:true for E0.");
            bool extended = p.TryGetProperty("extended", out var ext) && ext.GetBoolean();
            ushort vk = (ushort)MapVirtualKeyEx((uint)(scan | (extended ? 0xE000 : 0)), 3, layout);
            if (vk == 0) throw new ArgumentException("scanCode has no virtual-key mapping for the target keyboard layout.");
            return new(vk, (ushort)scan, extended, true);
        }
        if (p.TryGetProperty("extended", out _)) throw new ArgumentException("extended is only used with scanCode.");
        string mode = p.TryGetProperty("mode", out var modeValue) ? modeValue.GetString()! : "virtualKey";
        if (mode is not ("virtualKey" or "scanCode")) throw new ArgumentException("mode must be virtualKey or scanCode.");
        KeySpec key = KeyNames.Parse(name ?? p.GetProperty("key").GetString()!);
        ushort code = key.Code switch { 16 => 160, 17 => 162, 18 => 164, _ => key.Code };
        uint mapped = MapVirtualKeyEx(code, 4, layout);
        if (mapped == 0) throw new ArgumentException("Key has no scan code in the target keyboard layout.");
        return new(code, (ushort)(mapped & 255), key.Extended || (mapped & 0xFF00) == 0xE000, mode == "scanCode");
    }

    public static (uint Down, uint Up, int VirtualKey, uint Data) Button(string button) => button switch
    {
        "left" => (2u, 4u, 1, 0u), "right" => (8u, 16u, 2, 0u), "middle" => (32u, 64u, 4, 0u),
        "x1" => (128u, 256u, 5, 1u), "x2" => (128u, 256u, 6, 2u),
        _ => throw new ArgumentException("button must be left, right, middle, x1 or x2.")
    };

    public Task KeyDownAsync(InputKey key, string transport, bool repeat, CancellationToken cancellation, int? holdMs = null)
    {
        // RDP is a scan-code transport. Resolve it now, not again on release after a layout change.
        InputKey emitted = transport == "rdp" ? key with { ScanMode = true } : key;
        return DownAsync(new(key.Id, emitted.Event(false), emitted.Event(true), transport, key.VirtualKey), repeat, cancellation, holdMs);
    }
    public Task MouseDownAsync(string button, string transport, CancellationToken cancellation, int? holdMs = null)
    {
        var flags = Button(button);
        return DownAsync(new("mouse:" + button, Mouse(flags.Down, flags.Data), Mouse(flags.Up, flags.Data), transport, flags.VirtualKey), false, cancellation, holdMs);
    }
    private async Task DownAsync(Held input, bool repeat, CancellationToken cancellation, int? holdMs)
    {
        cancellation.ThrowIfCancellationRequested();
        if (_sender is not null) await _sender.WaitAsync(cancellation);
        try
        {
            beforeSend?.Invoke();
            cancellation.ThrowIfCancellationRequested();
            Held? previous;
            lock (_gate) previous = _held.FirstOrDefault(h => h.Id == input.Id);
            if (previous is not null)
            {
                if (!repeat) throw new ApiException("input_already_held", "This Worker already holds the key/button.");
                if (previous.Transport != input.Transport) throw new ApiException("input_transport_conflict", "Release the held key before changing transport.");
                await send([previous.Down], previous.Transport, true, cancellation);
                return;
            }
            if (repeat) throw new ApiException("input_not_held", "Repeat requires a key already held by this Worker.");
            // Keep an up event even if a transport response is lost after insertion.
            lock (_gate)
            {
                if (holdMs is int duration) Arm(input, duration);
                _held.Add(input);
            }
            var dispatch = evidence?.Invoke();
            uint previousCount = dispatch?.Accepted ?? 0;
            try { await send([input.Down], input.Transport, false, cancellation); }
            catch when (dispatch?.DefinitelyRejected(previousCount) == true)
            {
                // A cancelled preflight or a zero-count SendInput must not generate a stray up.
                lock (_gate) _held.Remove(input);
                throw;
            }
        }
        finally { _sender?.Release(); }
    }
    public async Task<bool> UpAsync(string id, bool explicitRelease = false, bool expiredOnly = false)
    {
        if (_sender is not null) await _sender.WaitAsync();
        try
        {
            Held? input;
            lock (_gate)
            {
                input = _held.FirstOrDefault(h => h.Id == id);
                if (input is null) return false; // Never release somebody else's key.
                if (expiredOnly)
                {
                    if (input.Deadline is not long due || due > Environment.TickCount64) return false;
                    Interlocked.Increment(ref _expiryVersion);
                }
                input.Deadline = null;
            }
            var release = explicitRelease ? send : cleanup ?? send;
            await release([input.Up], input.Transport, false, CancellationToken.None);
            lock (_gate) _held.Remove(input);
            return true;
        }
        catch { _releaseFailed = true; throw; }
        finally { _sender?.Release(); }
    }
    public async Task<bool> ReleaseAllAsync()
    {
        string[] ids;
        lock (_gate) ids = _held.Select(h => h.Id).Reverse().ToArray();
        foreach (string id in ids) { try { await UpAsync(id); } catch { } }
        _releaseFailed = !Released;
        return Released;
    }

    public async Task SendAsync(Input[] events, string transport, CancellationToken cancellation)
    {
        if (_sender is not null) await _sender.WaitAsync(cancellation);
        try
        {
            beforeSend?.Invoke();
            await send(events, transport, false, cancellation);
        }
        finally { _sender?.Release(); }
    }

    private void Arm(Held input, int duration)
    {
        if (_changed is null || duration is < 1 or > 120000) throw new ArgumentException("holdMs must be 1..120000 on a managed Worker.");
        input.Deadline = Environment.TickCount64 + duration;
        input.ReleaseAt = DateTimeOffset.UtcNow.AddMilliseconds(duration);
        if (_changed.CurrentCount == 0) _changed.Release();
    }

    public void Renew(string id, int duration)
    {
        lock (_gate)
        {
            Held? input = _held.FirstOrDefault(h => h.Id == id);
            if (input?.Deadline is not long due || due <= Environment.TickCount64)
                throw new ApiException("input_not_held", "The hold expired or this Worker does not own it.");
            Arm(input, duration);
        }
    }

    public void CheckExpiry(int version)
    {
        lock (_gate)
            if (version != _expiryVersion || _held.Any(h => h.Deadline <= Environment.TickCount64))
                throw new ApiException("input_expired", "A held input expired. Observe the target again.");
    }

    public async Task MonitorAsync(CancellationToken cancellation)
    {
        if (_changed is null) return;
        while (!cancellation.IsCancellationRequested)
        {
            string? id;
            int delay;
            lock (_gate)
            {
                Held? next = _held.Where(h => h.Deadline.HasValue).MinBy(h => h.Deadline);
                id = next?.Id;
                delay = next?.Deadline is long due ? (int)Math.Max(0, due - Environment.TickCount64) : Timeout.Infinite;
            }
            if (delay != 0)
            {
                try { await _changed.WaitAsync(delay, cancellation); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
                continue;
            }
            // UpAsync revalidates the lease after waiting for the sender. A failed up stays
            // recorded for pause/stop to retry, without creating a busy retry loop.
            try { await UpAsync(id!, expiredOnly: true); }
            catch (Exception) when (_releaseFailed) { }
        }
    }
}
