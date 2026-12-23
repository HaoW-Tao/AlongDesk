using System.Diagnostics;
using System.Text.Json;

namespace AlongDesk;

internal sealed class ProcessTracker : IDisposable
{
    public const int Capacity = 128;
    private sealed record Entry(string Token, int Id, long StartedAt, Task<int> Exit, Action? VerifyLogin);
    private readonly Dictionary<string, Entry> _entries = new();
    private readonly object _sync = new();
    private readonly CancellationTokenSource _stop = new();

    public void EnsureCapacity()
    {
        lock (_sync)
        {
            if (_entries.Count < Capacity) return;
            Entry? expired = _entries.Values.FirstOrDefault(entry => entry.Exit.IsCompleted);
            if (expired is null) throw new ApiException("process_limit", "128 tracked processes are still running.");
            _entries.Remove(expired.Token);
        }
    }

    public object Launch(ProcessStartInfo start, uint sessionId)
    {
        EnsureCapacity();
        Process process = Process.Start(start) ?? throw new InvalidOperationException("No process was created.");
        try { return Track(process, sessionId); }
        catch { process.Dispose(); throw; }
    }

    public object Track(Process process, uint sessionId, Action? verifyLogin = null)
    {
        _ = process.Handle;
        int id = process.Id;
        long startedAt = process.StartTime.ToUniversalTime().Ticks;
        return Add(new(Guid.NewGuid().ToString("N"), id, startedAt, WatchAsync(process), verifyLogin), sessionId);
    }

    public object TrackExited(int processId, long startedAt, int exitCode, uint sessionId, Action? verifyLogin = null) =>
        Add(new(Guid.NewGuid().ToString("N"), processId, startedAt, Task.FromResult(exitCode), verifyLogin), sessionId);

    private object Add(Entry entry, uint sessionId)
    {
        lock (_sync) { EnsureCapacity(); _entries.Add(entry.Token, entry); }
        return new { processToken = entry.Token, processId = entry.Id, processStartedAt = entry.StartedAt,
            sessionId, accepted = true, state = entry.Exit.IsCompletedSuccessfully ? "exited" : "running",
            exitCode = entry.Exit.IsCompletedSuccessfully ? entry.Exit.Result : (int?)null, applicationReady = false };
    }

    private async Task<int> WatchAsync(Process process)
    {
        using (process)
        {
            await process.WaitForExitAsync(_stop.Token).ConfigureAwait(false);
            return process.ExitCode;
        }
    }

    public async Task<object> GetAsync(JsonElement p, bool wait, CancellationToken cancellation)
    {
        string token = p.GetProperty("processToken").GetString() ?? "";
        Entry? entry;
        lock (_sync) _entries.TryGetValue(token, out entry);
        if (entry is null) return new { processToken = token, state = "unknown", reason = "not_tracked_or_evicted", timedOut = false };
        entry.VerifyLogin?.Invoke();
        bool timedOut = false;
        if (wait)
        {
            int seconds = p.TryGetProperty("timeoutSeconds", out JsonElement timeout) ? timeout.GetInt32() : 15;
            if (seconds is < 1 or > 90) throw new ArgumentException("timeoutSeconds: 1..90.");
            try { await entry.Exit.WaitAsync(TimeSpan.FromSeconds(seconds), cancellation).ConfigureAwait(false); }
            catch (TimeoutException) { timedOut = true; }
            entry.VerifyLogin?.Invoke();
        }
        bool exited = entry.Exit.IsCompletedSuccessfully;
        return new { processToken = token, processId = entry.Id, processStartedAt = entry.StartedAt,
            state = exited ? "exited" : entry.Exit.IsCompleted ? "unknown" : "running",
            exitCode = exited ? entry.Exit.Result : (int?)null, timedOut = timedOut && !exited, applicationResult = "unknown" };
    }

    public static void ApplyEnvironment(ProcessStartInfo start, JsonElement p)
    {
        if (!p.TryGetProperty("environment", out JsonElement environment)) return;
        if (environment.ValueKind != JsonValueKind.Object) throw new ArgumentException("environment must be an object.");
        foreach (JsonProperty pair in environment.EnumerateObject())
        {
            string? value = pair.Value.ValueKind == JsonValueKind.Null ? null : pair.Value.GetString();
            if (pair.Name.Length == 0 || pair.Name.IndexOfAny(['=', '\0']) >= 0 || value?.Contains('\0') == true)
                throw new ArgumentException("Environment names must be nonempty and contain no '=' or NUL; values cannot contain NUL.");
            if (value is null) start.Environment.Remove(pair.Name);
            else start.Environment[pair.Name] = value;
        }
    }

    public void Dispose() { _stop.Cancel(); lock (_sync) _entries.Clear(); }
}
