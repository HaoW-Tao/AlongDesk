using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace AlongDesk;

internal sealed class PipeApiServer(string name, Func<ApiRequest, uint, CancellationToken, Task<object?>> dispatch,
    DiagnosticLog log) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();

    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _pending = 1; // one reference for the accept loop
    public CancellationToken Stopping => _stop.Token;
    internal static ApiException StoppingError() => new("host_stopping", "Host is shutting down.");

    public Task StopAsync()
    {
        _stop.Cancel();
        return _drained.Task;
    }

    private void Complete()
    {
        if (Interlocked.Decrement(ref _pending) == 0) _drained.TrySetResult();
    }

    public async Task RunAsync()
    {
        try { await ListenAsync().ConfigureAwait(false); }
        finally { Complete(); }
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreateSameUserPipe(name);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                Interlocked.Increment(ref _pending);
                _ = ServeAndReleaseAsync(pipe);
                pipe = null; // Each connection owns one request and is disposed by ServeAsync.
            }
            catch (OperationCanceledException) { break; }
            catch (Exception error)
            {
                log.Write("accept", errorCode: Protocol.ErrorCode(error));
                try { await Task.Delay(250, _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            finally { pipe?.Dispose(); }
        }
    }

    private async Task ServeAndReleaseAsync(NamedPipeServerStream pipe)
    {
        try { await ServeAsync(pipe).ConfigureAwait(false); }
        finally { Complete(); }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        using (pipe)
        using (CancellationTokenSource limit = new())
        using (CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(limit.Token))
        using (CancellationTokenSource watching = CancellationTokenSource.CreateLinkedTokenSource(limit.Token))
        {
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            string id = "";
            string correlation = Guid.NewGuid().ToString("N"), stage = "read";
            string? method = null;
            Stopwatch elapsed = Stopwatch.StartNew();
            Task? disconnect = null;
            try
            {
                using StreamReader reader = new(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                using StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                ApiResponse response;
                try
                {
                    string line;
                    using (var reading = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, Stopping))
                        line = await Protocol.ReadLineAsync(reader, reading.Token).ConfigureAwait(false);
                    ApiRequest request = JsonSerializer.Deserialize<ApiRequest>(line, Protocol.Json)
                        ?? throw new ArgumentException("请求为空。");
                    id = request.Id;
                    if (Guid.TryParse(id, out Guid parsedId)) correlation = parsedId.ToString("N");
                    method = request.Method;
                    if (method == "process.wait") limit.CancelAfter(TimeSpan.FromSeconds(100));
                    if (method == "viewer.benchmark") limit.CancelAfter(TimeSpan.FromSeconds(75));
                    if (method is "computer.act" or "computer.observe" or "computer.close") limit.CancelAfter(TimeSpan.FromSeconds(135));
                    if (method is "session.connect" or "session.logoff" or "session.disconnect" or
                        "recording.start" or "recording.sources" or "recording.stop") limit.CancelAfter(TimeSpan.FromSeconds(180));
                    if (method == "process.launch")
                        limit.CancelAfter(TimeSpan.FromSeconds(Protocol.LaunchRpcTimeoutSeconds));
                    stage = "validate";
                    if (string.IsNullOrWhiteSpace(id) || id.Length > 128 || string.IsNullOrWhiteSpace(request.Method) ||
                        request.Params.ValueKind != JsonValueKind.Object)
                        throw new ArgumentException("请求需要 id、method 和对象类型的 params。");
                    if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint callerSessionId))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (method is "input.forward" or "worker.register" or "worker.unregister" ||
                        method.StartsWith("computer.", StringComparison.Ordinal) ||
                        method == "session.status" && request.Params.TryGetProperty("previewChannel", out _))
                    {
                        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid))
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                        request = request with { PeerProcessId = checked((int)pid) };
                    }
                    stage = "dispatch";
                    log.Write(stage, correlation, method);
                    if (Stopping.IsCancellationRequested) throw StoppingError();
                    using var stopping = Stopping.Register(operation.Cancel);
                    disconnect = WatchCancellationAsync(reader, operation, watching.Token);
                    object? result = await dispatch(request, callerSessionId, operation.Token).WaitAsync(limit.Token).ConfigureAwait(false);
                    response = new(id, true, result, null);
                }
                catch (OperationCanceledException) when (Stopping.IsCancellationRequested)
                { response = Protocol.Failure(id, StoppingError()); }
                catch (OperationCanceledException) when (operation.IsCancellationRequested && !limit.IsCancellationRequested)
                { response = Protocol.Failure(id, new ApiException("operation_cancelled", "Request cancelled before completion.")); }
                catch (Exception error) { response = Protocol.Failure(id, error); }
                if (id.Length == 0 && Stopping.IsCancellationRequested) return;
                log.Write(stage, correlation, method, elapsed.Elapsed.TotalMilliseconds, response.Error?.Code);
                stage = "reply";
                await writer.WriteLineAsync(JsonSerializer.Serialize(response, Protocol.Json).AsMemory(), limit.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
            { log.Write(stage, correlation, method, elapsed.Elapsed.TotalMilliseconds, Protocol.ErrorCode(error)); }
            finally
            {
                watching.Cancel();
                if (disconnect is not null) await disconnect.ConfigureAwait(false);
            }
        }
    }

    private static async Task WatchCancellationAsync(StreamReader reader, CancellationTokenSource operation, CancellationToken watching)
    {
        try
        {
            // One request per connection. A second line requests cancellation; EOF also cancels.
            await reader.ReadAsync(new char[1], watching).ConfigureAwait(false);
            operation.Cancel();
        }
        catch (OperationCanceledException) when (watching.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { operation.Cancel(); }
    }

    public void Dispose() => _stop.Cancel();

    internal static NamedPipeServerStream CreateSameUserPipe(string pipeName)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        PipeSecurity security = new();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        if (identity.Owner is not null && identity.Owner != identity.User)
            security.AddAccessRule(new PipeAccessRule(identity.Owner, PipeAccessRights.FullControl, AccessControlType.Allow));
        // Explicit user SID ACL lets non-elevated tools (e.g. toolboxes under UAC) talk to the elevated Host of the same user.
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 16,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint clientSessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);
}

internal static class UiDispatch
{
    public static async Task<object?> PostAsync(Action<Action> post, Func<object?> execute,
        CancellationToken stopping, CancellationToken cancellation)
    {
        var result = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int claimed = 0;
        void Stop()
        {
            if (Interlocked.Exchange(ref claimed, 1) == 0)
                result.TrySetException(PipeApiServer.StoppingError());
        }
        using var registration = stopping.Register(Stop);
        try
        {
            if (!stopping.IsCancellationRequested) post(() =>
            {
                if (Interlocked.Exchange(ref claimed, 1) != 0) return;
                if (stopping.IsCancellationRequested) result.TrySetException(PipeApiServer.StoppingError());
                else if (cancellation.IsCancellationRequested) result.TrySetCanceled(cancellation);
                else
                {
                    try { result.TrySetResult(execute()); }
                    catch (Exception e) { result.TrySetException(e); }
                }
            });
        }
        catch (InvalidOperationException) { Stop(); }
        object? value = await result.Task.ConfigureAwait(false);
        // Committed operations own their completion even when shutdown cancels their caller.
        return value is Task<object?> pending ? await pending.ConfigureAwait(false) : value;
    }
}
