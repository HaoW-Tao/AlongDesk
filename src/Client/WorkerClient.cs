using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AlongDesk;

public sealed record WorkerResult(JsonElement Result, byte[]? Image);

public sealed record WorkerStartOptions
{
    public bool AllowAnyExecutable { get; init; }
    public string DefaultTransport { get; init; } = "sendInput";
    public string? InputMethod { get; init; }
    public bool LockInputMethod { get; init; } = true;
    public bool EnableFlightRecorder { get; init; }
    public int? FlightRecorderCapacity { get; init; }
}

internal sealed class WorkerClient(uint hostSessionId, string workerExecutable, string[] allowedExecutables,
    WorkerStartOptions? startOptions = null)
{
    private static readonly JsonSerializerOptions TransportJson = new(Protocol.Json)
        { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed class DirectPipeConnection : IDisposable
    {
        private readonly Lane _actions;
        private readonly Lane _controls;

        private DirectPipeConnection(NamedPipeClientStream actionPipe, NamedPipeClientStream controlPipe)
        {
            _actions = new(actionPipe);
            _controls = new(controlPipe);
        }

        public static async Task<DirectPipeConnection> ConnectAsync(string pipeName, CancellationToken cancellation)
        {
            NamedPipeClientStream action = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            NamedPipeClientStream control = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                limit.CancelAfter(TimeSpan.FromSeconds(3));
                await action.ConnectAsync(limit.Token).ConfigureAwait(false);
                await control.ConnectAsync(limit.Token).ConfigureAwait(false);
                return new DirectPipeConnection(action, control);
            }
            catch
            {
                action.Dispose();
                control.Dispose();
                throw;
            }
        }

        public Task<JsonElement> SendAsync(bool control, string payloadLine, CancellationToken cancellation,
            string? id = null, Action? sent = null)
        {
            id ??= JsonSerializer.Deserialize<JsonElement>(payloadLine).GetProperty("id").GetString()!;
            return (control ? _controls : _actions).SendAsync(id, payloadLine, cancellation, sent);
        }

        // Callers may abandon a wait. The lane still owns the complete JSON line, including any
        // bytes StreamReader already consumed. Only its matching reply unlocks the next write.
        private sealed class Lane(NamedPipeClientStream pipe) : IDisposable
        {
            private readonly StreamReader _reader = new(pipe, new UTF8Encoding(false), false, 8192, leaveOpen: true);
            private readonly StreamWriter _writer = new(pipe, new UTF8Encoding(false), 16384, leaveOpen: true) { AutoFlush = true };
            private readonly SemaphoreSlim _available = new(1, 1);
            private Exception? _failure;

            public async Task<JsonElement> SendAsync(string id, string line, CancellationToken cancellation, Action? sent)
            {
                await _available.WaitAsync(cancellation).ConfigureAwait(false);
                if (cancellation.IsCancellationRequested || _failure is not null)
                {
                    _available.Release();
                    cancellation.ThrowIfCancellationRequested();
                    throw new IOException("Worker pipe lost synchronization.", _failure);
                }
                try
                {
                    // Complete an initiated write before worker.cancel can overtake it on the other pipe.
                    using CancellationTokenSource write = new(TimeSpan.FromSeconds(3));
                    await _writer.WriteLineAsync(line.AsMemory(), write.Token).ConfigureAwait(false);
                    sent?.Invoke();
                }
                catch (Exception error)
                {
                    _failure = error;
                    _available.Release();
                    throw new IOException("Could not write the full Worker request.", error);
                }
                JsonElement response = await ReadReplyAsync(id).WaitAsync(cancellation).ConfigureAwait(false);
                return response.ValueKind != JsonValueKind.Undefined ? response :
                    throw new IOException("Could not verify the Worker reply.", _failure);
            }

            private async Task<JsonElement> ReadReplyAsync(string id)
            {
                try
                {
                    // The Worker accepts deadlines of at most 120 seconds. Bound abandoned reads too.
                    using CancellationTokenSource read = new(TimeSpan.FromSeconds(125));
                    string line = await Protocol.ReadLineAsync(_reader, read.Token, Protocol.MaxDirectPipeCharacters).ConfigureAwait(false);
                    JsonElement result = JsonSerializer.Deserialize<JsonElement>(line);
                    if (result.GetProperty("id").GetString() != id) throw new IOException("Worker reply ID mismatch.");
                    return result;
                }
                catch (Exception error)
                {
                    _failure = error;
                    return default; // also observed if the original caller already cancelled
                }
                finally { _available.Release(); }
            }

            public void Dispose()
            {
                pipe.Dispose();
                try { _writer.Dispose(); } catch (Exception error) when (error is IOException or InvalidOperationException) { }
                _reader.Dispose();
            }
        }

        public void Dispose()
        {
            _actions.Dispose();
            _controls.Dispose();
        }
    }

    private sealed record Connection(string DesktopId, string InstanceId, uint SessionId)
    {
        internal Guid? SessionGeneration { get; set; }
        public string WorkerId => DesktopId[Protocol.WorkerChannelPrefix.Length..];
        public int? WorkerProcessId { get; set; }
        public long? WorkerStartedAt { get; set; }
        public string? DirectPipeName { get; set; }
        public DirectPipeConnection? Direct { get; set; }
    }
    private readonly PipeClient _host = new(hostSessionId);
    private readonly SemaphoreSlim _actions = new(1);
    private readonly SemaphoreSlim _stops = new(1);
    private readonly SemaphoreSlim _controls = new(1);
    private readonly ConcurrentDictionary<string, byte> _replyChannels = new();
    private volatile Connection? _connection;
    private volatile bool _stopping;
    internal (string Channel, string Instance, uint Child, Guid? Generation)? ManagedTarget { get; set; }
    private bool ManagedComputer => ManagedTarget != null;
    internal bool ReleaseConfirmed { get; private set; }

    public Task<JsonElement> StatusAsync(CancellationToken cancellation) => HostCallAsync("session.status", new { }, cancellation);

    public async Task<object> StartAsync(JsonElement p, CancellationToken cancellation)
    {
        if (!await _actions.WaitAsync(0, cancellation)) throw new ApiException("busy", "另一条桌面命令正在执行。");
        try
        {
            if (_connection is { } previous && HasExited(previous))
            {
                previous.Direct?.Dispose();
                _connection = null;
                _stopping = false;
            }
            if (_connection is not null) throw new ApiException("busy", "此客户端已有执行器，请先使用其 desktopId 操作或停止。");
            bool allowAny = startOptions?.AllowAnyExecutable ?? false;
            if (allowedExecutables.Length == 0 && !allowAny)
                throw new ApiException("app_not_allowed", "请为客户端指定至少一个允许操作的 EXE 路径，或启用 AllowAnyExecutable。");
            if (!File.Exists(workerExecutable)) throw new FileNotFoundException("找不到 alongdesk-worker.exe，请指定底座执行器路径。", workerExecutable);
            Connection connection = new(ManagedTarget?.Channel ?? Protocol.WorkerChannelPrefix + Guid.NewGuid().ToString("N"),
                p.GetProperty("instanceId").GetString()!, p.GetProperty("sessionId").GetUInt32())
                { SessionGeneration = p.TryGetProperty("sessionGeneration", out var gen) ? gen.GetGuid() : null };
            if (ManagedTarget is { } target)
            {
                if (connection.InstanceId != target.Instance || connection.SessionId != target.Child ||
                    target.Generation.HasValue && target.Generation != connection.SessionGeneration)
                    throw new ApiException("session_changed", "Host or child changed before launch.");
                if ((File.GetAttributes(workerExecutable) & FileAttributes.ReparsePoint) != 0)
                    throw new ApiException("invalid_request", "Use the bundled Worker executable.");
            }
            await RequireHostAsync(connection, cancellation);
            JsonElement worker = await HostCallAsync("worker.status", new { }, cancellation);
            if (worker.TryGetProperty("worker", out JsonElement registered) && registered.ValueKind == JsonValueKind.Object)
            {
                if (ManagedComputer) throw new ApiException("busy", "A worker is already registered. No takeover attempted.");
                if (worker.GetProperty("ownerAlive").GetBoolean()) throw new ApiException("busy", "A worker is already owned by another client. Stop it from AlongDesk before taking over.");
                await HostCallAsync("worker.stop", new { }, cancellation);
            }
            if (!string.IsNullOrWhiteSpace(startOptions?.InputMethod))
            {
                await _host.CallAsync("inputMethod.set", new
                {
                    sessionId = connection.SessionId, connection.SessionGeneration,
                    id = startOptions.InputMethod,
                    locked = startOptions.LockInputMethod,
                    scope = "worker"
                }, cancellation);
            }
            ProcessIdentity owner = ProcessIdentity.Current();
            string arguments = $"--host-session {hostSessionId} --session {connection.SessionId} --instance {CommandLine.Quote(connection.InstanceId)} --channel {connection.DesktopId} --owner-process {owner.ProcessId} --owner-started {owner.StartedAt}";
            if (allowAny) arguments += " --allow-any-exe";
            if (ManagedComputer) arguments += " --managed-computer";
            if (!string.IsNullOrWhiteSpace(startOptions?.DefaultTransport) && startOptions.DefaultTransport != "sendInput")
                arguments += " --default-transport " + CommandLine.Quote(startOptions.DefaultTransport);
            if (startOptions?.EnableFlightRecorder == true) arguments += " --flight-recorder";
            if (startOptions?.FlightRecorderCapacity is { } cap) arguments += $" --flight-recorder-capacity {cap}";
            foreach (string path in allowedExecutables) arguments += " --allow-exe " + CommandLine.Quote(path);
            _connection = connection;
            try
            {
                JsonElement launched = await HostCallAsync("process.launch", new { sessionId = connection.SessionId, connection.SessionGeneration,
                    executable = workerExecutable, arguments, workingDirectory = Path.GetDirectoryName(workerExecutable), elevated = true }, cancellation);
                connection.WorkerProcessId = launched.GetProperty("processId").GetInt32();
                connection.WorkerStartedAt = launched.GetProperty("processStartedAt").GetInt64();
                using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                startup.CancelAfter(TimeSpan.FromSeconds(20));
                JsonElement ready = await ReceiveAsync(connection.DesktopId, startup.Token);
                if (ready.GetProperty("kind").GetString() != "ready" ||
                    ready.GetProperty("workerId").GetString() != connection.WorkerId ||
                    ready.GetProperty("instanceId").GetString() != connection.InstanceId ||
                    ready.GetProperty("sessionId").GetUInt32() != connection.SessionId)
                    throw new ApiException("session_changed", "执行器握手身份不匹配。");
                if (ManagedComputer && (!ready.TryGetProperty("managedComputer", out var managed) || !managed.GetBoolean() ||
                    ready.GetProperty("processId").GetInt32() != connection.WorkerProcessId ||
                    ready.GetProperty("processStartedAt").GetInt64() != connection.WorkerStartedAt))
                    throw new ApiException("version_mismatch", "Expected the bundled managed Worker.");
                connection.WorkerProcessId = ready.GetProperty("processId").GetInt32();
                connection.WorkerStartedAt = ready.GetProperty("processStartedAt").GetInt64();
                if (ready.TryGetProperty("directPipe", out JsonElement dp) && dp.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(dp.GetString()))
                {
                    connection.DirectPipeName = dp.GetString();
                    connection.Direct = await DirectPipeConnection.ConnectAsync(connection.DirectPipeName!, startup.Token);
                }
                return new { desktopId = connection.DesktopId, connection.SessionId, connection.InstanceId,
                    workerProcessId = ready.GetProperty("processId").GetInt32(), directPipe = connection.DirectPipeName };
            }
            catch (ApiException error) when (ManagedComputer && connection.WorkerProcessId == null &&
                error.Code is "application_conflict" or "app_not_allowed" or "invalid_request" or "access_denied" or "wrong_session"
                    or "not_ready" or "busy" or "host_not_running" or "process_limit" or "message_too_large")
            {
                // No worker was launched. There is no channel to stop on a rejected request.
                _connection = null;
                throw;
            }
            catch
            {
                await StopBestEffortAsync();
                throw;
            }
        }
        finally { _actions.Release(); }
    }

    public async Task<WorkerResult> CallAsync(string method, JsonElement p, CancellationToken cancellation)
    {
        Connection connection = RequireConnection(p);
        bool control = method is "worker.pause" or "worker.resume" or "worker.status" or "worker.cancel";
        SemaphoreSlim gate = control ? _controls : _actions;
        if (_stopping || !await gate.WaitAsync(0, cancellation)) throw new ApiException("busy", "另一条桌面命令正在执行或执行器正在停止。");
        string? reply = null;
        bool sent = false;
        try
        {
            if (_stopping || _connection != connection) throw new ApiException("session_changed", "执行器已停止。");
            int seconds = method is "window.wait" or "process.wait" or "element.wait"
                ? (p.TryGetProperty("timeoutSeconds", out JsonElement wait) ? Math.Clamp(wait.GetInt32(), 1, 90) : 15) + 10
                : method == "process.launch" ? Protocol.LaunchRpcTimeoutSeconds + 5 : 30;
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(TimeSpan.FromSeconds(seconds));

            string id = Guid.NewGuid().ToString("N");
            JsonElement response;
            if (connection.Direct is { } direct)
            {
                object effectiveParams = p;
                if (method == "window.capture")
                {
                    Dictionary<string, JsonElement> capFields = p.Deserialize<Dictionary<string, JsonElement>>(TransportJson) ?? [];
                    if (!capFields.ContainsKey("returnImageBase64"))
                        capFields["returnImageBase64"] = JsonSerializer.SerializeToElement(true, TransportJson);
                    effectiveParams = capFields;
                }
                string commandLine = JsonSerializer.Serialize(new
                {
                    id, workerId = connection.WorkerId, instanceId = connection.InstanceId,
                    sessionId = connection.SessionId, method, @params = effectiveParams,
                    deadline = DateTimeOffset.UtcNow.AddSeconds(seconds)
                }, TransportJson);
                response = await direct.SendAsync(control, commandLine, limit.Token, id, () => sent = true).ConfigureAwait(false);
            }
            else
            {
                if (!ManagedComputer || !p.TryGetProperty("_managedStep", out _))
                    await RequireHostAsync(connection, cancellation);
                reply = connection.DesktopId + "-" + id;
                _replyChannels.TryAdd(reply, 0);
                await SendCommandAsync(connection, id, method, p, seconds, limit.Token);
                response = await ReceiveAsync(reply, limit.Token);
            }

            if (response.GetProperty("id").GetString() != id) throw new IOException("执行器响应编号不匹配。");
            if (!response.GetProperty("ok").GetBoolean())
            {
                JsonElement error = response.GetProperty("error");
                throw new ApiException(error.GetProperty("code").GetString()!, error.GetProperty("message").GetString()!)
                    { Dispatch = error.TryGetProperty("dispatch", out var evidence) ? evidence.GetString() : null };
            }
            JsonElement result = response.GetProperty("result").Clone();
            byte[]? image = null;
            if (method == "window.capture")
            {
                if (result.TryGetProperty("imageBase64", out JsonElement b64) && b64.ValueKind == JsonValueKind.String)
                {
                    image = Convert.FromBase64String(b64.GetString()!);
                    Dictionary<string, JsonElement> cleaned = result.Deserialize<Dictionary<string, JsonElement>>(TransportJson)!;
                    cleaned.Remove("imageBase64");
                    result = JsonSerializer.SerializeToElement(cleaned, TransportJson);
                }
                else
                {
                    string expected = CapturePath(connection.DesktopId);
                    if (!string.Equals(result.GetProperty("path").GetString(), expected, StringComparison.OrdinalIgnoreCase))
                        throw new ApiException("invalid_capture", "截图路径不属于当前执行器。");
                    if (new FileInfo(expected).Length > 24 * 1024 * 1024)
                        throw new ApiException("capture_too_large", "PNG 超过 24 MB，请缩小目标窗口。");
                    image = await File.ReadAllBytesAsync(expected, limit.Token);
                }
            }
            return new(result, image);
        }
        catch (OperationCanceledException) when (method == "worker.status" ||
            connection.Direct is not null && !sent && cancellation.IsCancellationRequested)
        {
            // Status has no action to cancel. A request queued behind a late reply hasn't run either.
            throw;
        }
        // The managed coordinator owns cancellation of named reads on the control lane.
        catch (OperationCanceledException) when (ManagedComputer && IsReadOnlyMethod(method) && p.TryGetProperty("_managedStep", out _))
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested && IsReadOnlyMethod(method))
        {
            if (!await TryCancelOperationAsync(connection, reply))
                await StopBestEffortAsync();
            throw;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException)
        {
            // Stop the worker on uncertain transport completion; never replay an input request.
            await StopBestEffortAsync();
            throw;
        }
        finally
        {
            if (reply is not null) _replyChannels.TryRemove(reply, out _);
            gate.Release();
        }
    }

    public async Task<object> StopAsync(JsonElement p)
    {
        Connection connection = RequireConnection(p);
        await StopConnectionAsync(connection);
        return new { stopped = true, desktopId = connection.DesktopId, applicationsPreserved = true };
    }

    public async Task StopBestEffortAsync()
    {
        try { await StopOwnedAsync(); }
        catch (Exception error) { Console.Error.WriteLine($"执行器停止未确认：{error.Message}"); }
    }

    public async Task StopOwnedAsync()
    {
        if (_connection is { } connection) await StopConnectionAsync(connection);
    }

    private async Task StopConnectionAsync(Connection connection)
    {
        await _stops.WaitAsync();
        _stopping = true;
        try
        {
            if (_connection != connection) return;
            if (ManagedComputer && connection.WorkerProcessId == null)
            {
                // A committed launch may have lost its reply. The Host no longer accepts a late
                // registration after this opening attempt was retired. Reconcile this channel only.
                var snapshot = await HostCallAsync("worker.status", new { }, CancellationToken.None);
                if (!snapshot.TryGetProperty("worker", out var worker) || worker.ValueKind != JsonValueKind.Object ||
                    worker.GetProperty("channel").GetString() != connection.DesktopId)
                {
                    _connection = null;
                    return;
                }
                var process = worker.GetProperty("process");
                connection.WorkerProcessId = process.GetProperty("processId").GetInt32();
                connection.WorkerStartedAt = process.GetProperty("startedAt").GetInt64();
            }
            if (HasExited(connection))
            {
                connection.Direct?.Dispose();
                _connection = null;
                return;
            }
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(8));
            string id = Guid.NewGuid().ToString("N");
            JsonElement response;
            if (connection.Direct is { } direct)
            {
                string commandLine = JsonSerializer.Serialize(new
                {
                    id, workerId = connection.WorkerId, instanceId = connection.InstanceId,
                    sessionId = connection.SessionId, method = "worker.stop", @params = new { },
                    deadline = DateTimeOffset.UtcNow.AddSeconds(8)
                }, TransportJson);
                response = await direct.SendAsync(control: true, commandLine, limit.Token).ConfigureAwait(false);
            }
            else
            {
                string reply = connection.DesktopId + "-" + id;
                await SendCommandAsync(connection, id, "worker.stop", new { }, 8, limit.Token);
                response = await ReceiveAsync(reply, limit.Token);
            }
            if (response.GetProperty("id").GetString() != id || !response.GetProperty("ok").GetBoolean() ||
                !response.GetProperty("result").GetProperty("stopped").GetBoolean())
                throw new ApiException("stop_unconfirmed", "执行器没有确认停止。");
            ReleaseConfirmed = response.GetProperty("result").TryGetProperty("inputReleased", out var released) && released.ValueKind == JsonValueKind.True;
            connection.Direct?.Dispose();
            while (!HasExited(connection)) await Task.Delay(50, limit.Token);
            _connection = null;
            if (connection.Direct is null)
            {
                try
                {
                    foreach (string channel in _replyChannels.Keys.Append(connection.DesktopId))
                        await DrainAsync(channel, limit.Token);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException or ApiException)
                { Console.Error.WriteLine($"执行器已确认停止，部分待收消息未清理：{error.Message}"); }
            }
        }
        finally
        {
            if (_connection is null) connection.Direct?.Dispose();
            _stopping = _connection is not null;
            _stops.Release();
        }
    }

    private static bool HasExited(Connection connection)
    {
        if (connection.WorkerProcessId is not int pid || connection.WorkerStartedAt is not long startedAt) return false;
        try
        {
            using Process process = Process.GetProcessById(pid);
            return process.HasExited || process.StartTime.ToUniversalTime().Ticks != startedAt;
        }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private string CapturePath(string desktopId)
    {
        if (_connection?.DesktopId != desktopId) throw new ApiException("session_changed", "截图所属执行器已停止。");
        return Path.Combine(Protocol.LocalData,
            "AlongDesk", "captures", desktopId, "capture.png");
    }

    private Connection RequireConnection(JsonElement p)
    {
        if (_connection is not { } connection || p.GetProperty("desktopId").GetString() != connection.DesktopId)
            throw new ApiException("session_changed", "desktopId 已失效，请读取宿主状态并重新启动执行器。");
        return connection;
    }

    private async Task RequireHostAsync(Connection connection, CancellationToken cancellation)
    {
        JsonElement state = await StatusAsync(cancellation);
        Guid? generation = state.TryGetProperty("sessionGeneration", out var gen) && gen.ValueKind == JsonValueKind.String
            ? gen.GetGuid() : null;
        if (connection.SessionGeneration.HasValue && connection.SessionGeneration != generation)
            throw new ApiException("session_changed", "Managed login changed.");
        connection.SessionGeneration ??= generation;
        if (state.GetProperty("hostSessionId").GetUInt32() != hostSessionId ||
            state.GetProperty("instanceId").GetString() != connection.InstanceId ||
            state.GetProperty("childSessionId").ValueKind != JsonValueKind.Number ||
            state.GetProperty("childSessionId").GetUInt32() != connection.SessionId || connection.SessionId == hostSessionId)
            throw new ApiException("session_changed", "宿主或子会话编号已变化，请重新读取状态。");
        if (!state.GetProperty("ready").GetBoolean()) throw new ApiException("not_ready", "请先连接宿主并等待 ready；此工具不自动创建或重连会话。");
    }

    private static bool IsReadOnlyMethod(string method) => method is "worker.status" or
        "window.list" or "window.get" or "window.wait" or "window.capture" or
        "frame.status" or "recorder.status" or "audio.status" or "audio.sample" or
        "element.list" or "element.get" or "element.find" or "element.wait" or "element.check" or
        "process.get" or "process.wait" or "clipboard.get";

    private async Task<bool> TryCancelOperationAsync(Connection connection, string? abandonedReply)
    {
        if (_stopping || _connection != connection || HasExited(connection)) return false;
        try
        {
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(4));
            string id = Guid.NewGuid().ToString("N");
            if (connection.Direct is { } direct)
            {
                string commandLine = JsonSerializer.Serialize(new
                {
                    id, workerId = connection.WorkerId, instanceId = connection.InstanceId,
                    sessionId = connection.SessionId, method = "worker.cancel", @params = new { },
                    deadline = DateTimeOffset.UtcNow.AddSeconds(4)
                }, TransportJson);
                JsonElement response = await direct.SendAsync(control: true, commandLine, limit.Token).ConfigureAwait(false);
                return response.GetProperty("id").GetString() == id && response.GetProperty("ok").GetBoolean();
            }
            string cancelReply = connection.DesktopId + "-" + id;
            await SendCommandAsync(connection, id, "worker.cancel", new { }, 4, limit.Token);
            JsonElement relayResponse = await ReceiveAsync(cancelReply, limit.Token);
            if (abandonedReply is not null) await DrainAsync(abandonedReply, limit.Token);
            return relayResponse.GetProperty("id").GetString() == id && relayResponse.GetProperty("ok").GetBoolean();
        }
        catch { return false; }
    }

    private Task<JsonElement> SendCommandAsync(Connection connection, string id, string method, object parameters,
        int timeout, CancellationToken cancellation) => HostCallAsync("message.send", new { to = "child",
            control = method is "worker.pause" or "worker.resume" or "worker.status" or "worker.stop" or "worker.cancel",
            channel = connection.DesktopId, payload = new { id, workerId = connection.WorkerId,
                instanceId = connection.InstanceId, sessionId = connection.SessionId, method, @params = parameters,
                deadline = DateTimeOffset.UtcNow.AddSeconds(timeout) } }, cancellation);

    private async Task<JsonElement> ReceiveAsync(string channel, CancellationToken cancellation)
    {
        while (true)
        {
            if (_connection is null) throw new ApiException("worker_stopped", "执行器已停止。");
            JsonElement result = await HostCallAsync("message.receive", new { channel, waitMs = 1000 }, cancellation);
            foreach (JsonElement message in result.GetProperty("messages").EnumerateArray())
            {
                await HostCallAsync("message.ack", new { channel, ids = new[] { message.GetProperty("id").GetString()! } }, cancellation);
                if (_connection is { } connection && message.GetProperty("fromSessionId").GetUInt32() == connection.SessionId)
                    return message.GetProperty("payload").Clone();
            }
            if (_connection is { } current && HasExited(current)) throw new ApiException("worker_stopped", "Worker exited before replying.");
        }
    }

    private async Task DrainAsync(string channel, CancellationToken cancellation)
    {
        JsonElement result = await HostCallAsync("message.receive", new { channel }, cancellation);
        string[] ids = result.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("id").GetString()!).ToArray();
        if (ids.Length > 0) await HostCallAsync("message.ack", new { channel, ids }, cancellation);
    }

    private async Task<JsonElement> HostCallAsync(string method, object parameters, CancellationToken cancellation)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(method == "process.launch" ? Protocol.LaunchRpcTimeoutSeconds : method == "worker.stop" ? 10 : 5));
        return await _host.CallAsync(method, parameters, limit.Token);
    }
}
