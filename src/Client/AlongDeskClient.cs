using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlongDesk;

/// <summary>Owns one Worker in an already connected AlongDesk child session.</summary>
public sealed class AlongDeskClient : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly uint _hostSessionId;
    private readonly PipeClient _host;
    private readonly WorkerClient _worker;
    private readonly SemaphoreSlim _lifecycle = new(1);
    private WorkerBinding? _binding;
    private volatile bool _disposing, _disposed;

    public AlongDeskClient(uint hostSessionId, string workerExecutable, params string[] allowedExecutables)
        : this(hostSessionId, workerExecutable, null, allowedExecutables) { }

    public AlongDeskClient(uint hostSessionId, string workerExecutable, WorkerStartOptions? options, params string[] allowedExecutables)
    {
        _hostSessionId = hostSessionId;
        _host = new(hostSessionId);
        _worker = new(hostSessionId, Path.GetFullPath(workerExecutable), allowedExecutables.Select(Path.GetFullPath).ToArray(), options);
    }

    public WorkerBinding? Worker => _binding;
    internal (string Channel, string Instance, uint Child, Guid? Generation) ManagedTarget { init => _worker.ManagedTarget = value; }
    internal bool ReleaseConfirmed => _worker.ReleaseConfirmed;

    public async Task<JsonElement> CallHostAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed || _disposing, this);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(method switch
        {
            "session.connect" or "session.logoff" or "session.disconnect" or "recording.start" or
                "recording.sources" or "recording.stop" => 185,
            "process.wait" => 100,
            "process.launch" => Protocol.LaunchRpcTimeoutSeconds,
            _ => 30
        }));
        return await _host.CallAsync(method, Serialize(parameters ?? new { }), limit.Token).ConfigureAwait(false);
    }

    public async Task<SessionStatus> GetSessionAsync(CancellationToken cancellationToken = default) =>
        Decode<SessionStatus>(await CallHostAsync("session.status", cancellationToken: cancellationToken).ConfigureAwait(false));

    public async Task<SessionStatus> ConnectAsync(string? route = null, CancellationToken cancellationToken = default) =>
        Decode<SessionStatus>(await CallHostAsync("session.connect", new { route }, cancellationToken).ConfigureAwait(false));

    public async Task<SessionStatus> ConnectFullAsync(string fullAudioMode, CancellationToken cancellationToken = default) =>
        Decode<SessionStatus>(await CallHostAsync("session.connect", new { route = "full", fullAudioMode }, cancellationToken).ConfigureAwait(false));

    public async Task<SessionStatus> StartHostAsync(string? route = null, bool connect = false, bool waitReady = false,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed || _disposing, this);
        var result = await InteractiveDesktopLauncher.EnsureHostAsync(_hostSessionId,
            Serialize(new { route, connect, waitReady }), cancellationToken).ConfigureAwait(false);
        return Decode<SessionStatus>(Serialize(result).GetProperty("session"));
    }

    public async Task<WorkerBinding> StartWorkerAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SessionStatus session = await GetSessionAsync(cancellationToken).ConfigureAwait(false);
            ObjectDisposedException.ThrowIf(_disposed || _disposing, this);
            if (!session.Ready || session.ChildSessionId is null) throw new ApiException("not_ready", "Connect AlongDesk and wait for ready first.");
            object started = await _worker.StartAsync(Serialize(new { session.InstanceId, session.SessionGeneration, sessionId = session.ChildSessionId.Value }), cancellationToken).ConfigureAwait(false);
            if (_disposing)
            {
                await _worker.StopOwnedAsync().ConfigureAwait(false);
                throw new ObjectDisposedException(nameof(AlongDeskClient));
            }
            return _binding = Decode<WorkerBinding>(Serialize(started));
        }
        finally { _lifecycle.Release(); }
    }

    public async Task<WorkerResult> CallWorkerAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed || _disposing, this);
        if (method == "worker.stop")
        {
            await StopWorkerAsync().ConfigureAwait(false);
            return new(Serialize(new { stopped = true, applicationsPreserved = true }), null);
        }
        WorkerBinding binding = _binding ?? throw new ApiException("worker_stopped", "StartWorkerAsync must complete first.");
        JsonElement json = Serialize(parameters ?? new { });
        Dictionary<string, JsonElement> fields = json.Deserialize<Dictionary<string, JsonElement>>(Json)
            ?? throw new ArgumentException("parameters must be an object.");
        fields["desktopId"] = Serialize(binding.DesktopId);
        return await _worker.CallAsync(method, Serialize(fields), cancellationToken).ConfigureAwait(false);
    }

    public async Task StopWorkerAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            // Also handles a failed startup whose handshake never produced a public binding.
            await _worker.StopOwnedAsync().ConfigureAwait(false);
            _binding = null;
        }
        finally { _lifecycle.Release(); }
    }

    public Task<WorkerResult> PauseWorkerAsync(CancellationToken cancellationToken = default) => CallWorkerAsync("worker.pause", cancellationToken: cancellationToken);
    public Task<WorkerResult> ResumeWorkerAsync(CancellationToken cancellationToken = default) => CallWorkerAsync("worker.resume", cancellationToken: cancellationToken);
    public Task<WorkerResult> CancelWorkerOperationAsync(CancellationToken cancellationToken = default) => CallWorkerAsync("worker.cancel", cancellationToken: cancellationToken);
    public Task<WorkerResult> GetWorkerStatusAsync(CancellationToken cancellationToken = default) => CallWorkerAsync("worker.status", cancellationToken: cancellationToken);

    public Task<JsonElement> GetViewerAsync(CancellationToken cancellationToken = default) =>
        CallHostAsync("viewer.get", cancellationToken: cancellationToken);
    public Task<JsonElement> GetRecordingSourcesAsync(CancellationToken cancellationToken = default) =>
        CallHostAsync("recording.sources", cancellationToken: cancellationToken);
    public Task<JsonElement> StartRecordingAsync(string target = "desktop", int fps = 60, int maxHeight = 0,
        bool captureCursor = true, string? outputDirectory = null, string? note = null, CancellationToken cancellationToken = default) =>
        CallHostAsync("recording.start", new { target, fps, maxHeight, captureCursor, outputDirectory, note }, cancellationToken);
    public Task<JsonElement> GetRecordingStatusAsync(CancellationToken cancellationToken = default) =>
        CallHostAsync("recording.status", cancellationToken: cancellationToken);
    public Task<JsonElement> StopRecordingAsync(CancellationToken cancellationToken = default) =>
        CallHostAsync("recording.stop", cancellationToken: cancellationToken);
    public Task<JsonElement> SetRelativeMouseAsync(bool enabled, CancellationToken cancellationToken = default) =>
        SetViewerAsync(new { relativeMouse = enabled }, cancellationToken);
    public Task<JsonElement> SetViewerAsync(object parameters, CancellationToken cancellationToken = default) =>
        CallHostAsync("viewer.set", parameters, cancellationToken);
    public Task<JsonElement> ListInputMethodsAsync(uint sessionId, CancellationToken cancellationToken = default) =>
        CallHostAsync("inputMethod.list", new { sessionId }, cancellationToken);
    public Task<JsonElement> SetInputMethodAsync(uint sessionId, string id, bool locked = true, string scope = "session", CancellationToken cancellationToken = default) =>
        CallHostAsync("inputMethod.set", new { sessionId, id, locked, scope }, cancellationToken);

    public Task<WorkerResult> StartFrameStreamAsync(string source = "client", int maxFps = 30, CancellationToken cancellationToken = default) =>
        CallWorkerAsync("frame.start", new { source, maxFps }, cancellationToken);
    public Task<WorkerResult> GetFrameStreamStatusAsync(CancellationToken cancellationToken = default) =>
        CallWorkerAsync("frame.status", cancellationToken: cancellationToken);
    public Task<WorkerResult> StopFrameStreamAsync(CancellationToken cancellationToken = default) =>
        CallWorkerAsync("frame.stop", cancellationToken: cancellationToken);
    public Task<WorkerResult> SetFlightRecorderAsync(bool enabled, int? capacity = null, CancellationToken cancellationToken = default) =>
        CallWorkerAsync("recorder.set", new { enabled, capacity }, cancellationToken);
    public Task<WorkerResult> ExportFlightRecorderAsync(string outputPath, bool overwrite = false, CancellationToken cancellationToken = default) =>
        CallWorkerAsync("recorder.export", new { outputPath, overwrite }, cancellationToken);
    public Task<WorkerResult> GetAudioStatusAsync(CancellationToken cancellationToken = default) =>
        CallWorkerAsync("audio.status", cancellationToken: cancellationToken);
    public Task<WorkerResult> SampleAudioAsync(int durationMs = 250, bool includeWavBase64 = false, CancellationToken cancellationToken = default) =>
        CallWorkerAsync("audio.sample", new { durationMs, includeWavBase64 }, cancellationToken);

    public Task<ProcessInfo> LaunchProcessAsync(ProcessLaunchRequest request, CancellationToken cancellationToken = default) =>
        TypedAsync<ProcessInfo>("process.launch", request, cancellationToken);
    public Task<ProcessInfo> GetProcessAsync(string processToken, CancellationToken cancellationToken = default) =>
        TypedAsync<ProcessInfo>("process.get", new { processToken }, cancellationToken);
    public Task<ProcessInfo> WaitForProcessAsync(string processToken, int timeoutSeconds = 15, CancellationToken cancellationToken = default) =>
        TypedAsync<ProcessInfo>("process.wait", new { processToken, timeoutSeconds }, cancellationToken);
    public Task<WindowList> ListWindowsAsync(int? processId = null, string? titleContains = null, int maxResults = 32, CancellationToken cancellationToken = default) =>
        TypedAsync<WindowList>("window.list", new { processId, titleContains, maxResults }, cancellationToken);
    public Task<WindowList> WaitForWindowAsync(int processId, int timeoutSeconds = 15, CancellationToken cancellationToken = default) =>
        TypedAsync<WindowList>("window.wait", new { processId, timeoutSeconds }, cancellationToken);
    public Task<WindowList> WaitForWindowAsync(string titleContains, int timeoutSeconds = 15, CancellationToken cancellationToken = default) =>
        TypedAsync<WindowList>("window.wait", new { titleContains, timeoutSeconds }, cancellationToken);
    public Task<WindowInfo> SelectWindowAsync(string windowId, CancellationToken cancellationToken = default) =>
        TypedAsync<WindowInfo>("window.select", new { windowId }, cancellationToken);
    public Task<ElementList> ListElementsAsync(int maxNodes = 16, int maxDepth = 4, CancellationToken cancellationToken = default) =>
        TypedAsync<ElementList>("element.list", new { maxNodes, maxDepth }, cancellationToken);
    public Task<ElementInfo> GetElementAsync(string elementId, CancellationToken cancellationToken = default) =>
        TypedAsync<ElementInfo>("element.get", new { elementId }, cancellationToken);
    public Task<ElementInfo> FindElementAsync(ElementSelector selector, int maxNodes = 256, int maxDepth = 12, CancellationToken cancellationToken = default) =>
        TypedAsync<ElementInfo>("element.find", new { selector, maxNodes, maxDepth }, cancellationToken);
    public Task<ElementInfo> WaitForElementAsync(ElementSelector selector, int timeoutSeconds = 15, int maxNodes = 256, int maxDepth = 12, CancellationToken cancellationToken = default) =>
        TypedAsync<ElementInfo>("element.wait", new { selector, timeoutSeconds, maxNodes, maxDepth }, cancellationToken);
    public Task<ElementActionResult> InvokeElementAsync(string elementId, CancellationToken cancellationToken = default) =>
        TypedAsync<ElementActionResult>("element.invoke", new { elementId }, cancellationToken);
    public Task<ElementActionResult> SetElementValueAsync(string elementId, string value, CancellationToken cancellationToken = default) =>
        TypedAsync<ElementActionResult>("element.setValue", new { elementId, value }, cancellationToken);
    public Task<ElementActionResult> ToggleElementAsync(string elementId, CancellationToken cancellationToken = default) =>
        TypedAsync<ElementActionResult>("element.toggle", new { elementId }, cancellationToken);
    public Task<ElementActionResult> SelectElementAsync(string elementId, CancellationToken cancellationToken = default) =>
        TypedAsync<ElementActionResult>("element.select", new { elementId }, cancellationToken);

    public Task<WorkerResult> KeyDownAsync(string captureId, KeyInput key, bool repeat = false, CancellationToken cancellationToken = default) =>
        KeyAsync("input.keyDown", key, new { captureId, repeat }, cancellationToken);
    public Task<WorkerResult> KeyDownAsync(KeyInput key, bool repeat = false, CancellationToken cancellationToken = default) =>
        KeyAsync("input.keyDown", key, new { repeat }, cancellationToken);
    public Task<WorkerResult> KeyUpAsync(KeyInput key, CancellationToken cancellationToken = default) =>
        KeyAsync("input.keyUp", key, new { }, cancellationToken);
    public Task<WorkerResult> PressAsync(string captureId, KeyInput key, int durationMs = 0, int repeatCount = 1, int intervalMs = 50, CancellationToken cancellationToken = default) =>
        KeyAsync("input.press", key, new { captureId, durationMs, repeatCount, intervalMs }, cancellationToken);
    public Task<WorkerResult> PressAsync(KeyInput key, int durationMs = 0, int repeatCount = 1, int intervalMs = 50, CancellationToken cancellationToken = default) =>
        KeyAsync("input.press", key, new { durationMs, repeatCount, intervalMs }, cancellationToken);
    public Task<WorkerResult> TypeAsync(string captureId, string text, int intervalMs = 0, CancellationToken cancellationToken = default) =>
        CallWorkerAsync("input.type", new { captureId, text, intervalMs }, cancellationToken);
    public Task<WorkerResult> TypeAsync(string text, int intervalMs = 0, CancellationToken cancellationToken = default) =>
        CallWorkerAsync("input.type", new { text, intervalMs }, cancellationToken);
    public Task<WorkerResult> ClickAsync(string captureId, int x, int y, string button = "left", int count = 1, int durationMs = 0, string transport = "sendInput", CancellationToken cancellationToken = default) =>
        CallWorkerAsync("input.click", new { captureId, x, y, button, count, durationMs, transport }, cancellationToken);
    public Task<WorkerResult> MouseDownAsync(string captureId, int x, int y, string button = "left", string transport = "sendInput", CancellationToken cancellationToken = default) =>
        CallWorkerAsync("input.mouseDown", new { captureId, x, y, button, transport }, cancellationToken);
    public Task<WorkerResult> MouseUpAsync(string button = "left", CancellationToken cancellationToken = default) =>
        CallWorkerAsync("input.mouseUp", new { button }, cancellationToken);
    public Task<WorkerResult> MoveAsync(string captureId, InputPoint[] path, int durationMs = 0, string transport = "sendInput", CancellationToken cancellationToken = default) =>
        CallWorkerAsync("input.move", new { captureId, path, durationMs, transport }, cancellationToken);
    public Task<WorkerResult> MoveRelativeAsync(string captureId, int dx, int dy, int durationMs = 0, CancellationToken cancellationToken = default) =>
        CallWorkerAsync("input.move", new { captureId, mode = "relative", dx, dy, durationMs }, cancellationToken);
    public Task<WorkerResult> MoveRelativeAsync(string captureId, int dx, int dy, string transport, int durationMs = 0, CancellationToken cancellationToken = default) =>
        CallWorkerAsync("input.move", new { captureId, mode = "relative", dx, dy, durationMs, transport }, cancellationToken);
    public Task<WorkerResult> DragAsync(string captureId, int x, int y, InputPoint[] path, int durationMs = 500, string button = "left", string transport = "sendInput", CancellationToken cancellationToken = default) =>
        CallWorkerAsync("input.drag", new { captureId, x, y, path, durationMs, button, transport }, cancellationToken);
    public Task<WorkerResult> ScrollAsync(string captureId, int x, int y, int delta, bool horizontal = false, int count = 1, int intervalMs = 50, string transport = "sendInput", CancellationToken cancellationToken = default) =>
        CallWorkerAsync("input.scroll", new { captureId, x, y, delta, horizontal, count, intervalMs, transport }, cancellationToken);

    private Task<WorkerResult> KeyAsync(string method, KeyInput key, object parameters, CancellationToken cancellation)
    {
        var fields = Serialize(key).Deserialize<Dictionary<string, JsonElement>>(Json)!;
        foreach (var field in Serialize(parameters).EnumerateObject()) fields[field.Name] = field.Value;
        return CallWorkerAsync(method, fields, cancellation);
    }

    private async Task<T> TypedAsync<T>(string method, object parameters, CancellationToken cancellation) =>
        Decode<T>((await CallWorkerAsync(method, parameters, cancellation).ConfigureAwait(false)).Result);
    private static JsonElement Serialize(object value) => JsonSerializer.SerializeToElement(value, Json);
    private static T Decode<T>(JsonElement value) => value.Deserialize<T>(Json) ?? throw new IOException("Missing response result.");

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposing = true;
        await StopWorkerAsync().ConfigureAwait(false);
        _disposed = true;
    }
}
