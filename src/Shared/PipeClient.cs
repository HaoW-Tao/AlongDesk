using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AlongDesk;

internal sealed class PipeClient(uint hostSessionId)
{
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(800);
    // This is UTF-8 IPC, not HTML. Preserve Chinese text instead of expanding each character to six bytes.
    private static readonly JsonSerializerOptions TransportJson = new(Protocol.Json) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken cancellation, string? requestId = null)
    {
        string id = requestId ?? Guid.NewGuid().ToString("N");
        string line = JsonSerializer.Serialize(new { id, method, @params = parameters }, TransportJson);
        if (line.Length > Protocol.MaxLineCharacters) throw new ArgumentException("请求过大。");
        using NamedPipeClientStream pipe = new(".", Protocol.PipeName(hostSessionId), PipeDirection.InOut,
            PipeOptions.Asynchronous);
        using (CancellationTokenSource connectLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
        {
            connectLimit.CancelAfter(ConnectTimeout);
            try { await pipe.ConnectAsync(connectLimit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new ApiException("host_not_running",
                    $"未连接到会话 {hostSessionId} 的 AlongDesk 宿主，请确认 AlongDesk.exe 已在相同账户下启动（或调用 alongdeskctl host.start）。");
            }
            catch (UnauthorizedAccessException)
            {
                throw new ApiException("access_denied",
                    $"无权连接会话 {hostSessionId} 的 AlongDesk 宿主管道，请确认宿主与客户端属于同一 Windows 账户。");
            }
        }
        VerifyServerOwner(pipe);
        using StreamReader reader = new(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        using StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(line.AsMemory(), cancellation).ConfigureAwait(false);
        bool launch = method == "process.launch";
        using CancellationTokenSource exchange = new(TimeSpan.FromSeconds(Protocol.LaunchRpcTimeoutSeconds + 5));
        using CancellationTokenSource finished = new();
        Task? cancelNotice = launch ? NotifyCancellationAsync(writer, cancellation, finished.Token, exchange.Token) : null;
        string responseLine;
        try
        {
            int maximum = method.StartsWith("computer.", StringComparison.Ordinal) ? 4 * 1024 * 1024 : Protocol.MaxLineCharacters;
            responseLine = await Protocol.ReadLineAsync(reader, launch ? exchange.Token : cancellation, maximum).ConfigureAwait(false);
        }
        catch (IOException error) when (error is EndOfStreamException || (error.HResult & 0xffff) is 109 or 232 or 233)
        {
            throw new ApiException("host_not_running", "Host closed the control pipe.");
        }
        finally
        {
            finished.Cancel();
            if (cancelNotice is not null) await cancelNotice.ConfigureAwait(false);
        }
        using JsonDocument response = JsonDocument.Parse(responseLine);
        JsonElement root = response.RootElement;
        if (root.GetProperty("id").GetString() != id) throw new IOException("响应编号与请求不一致。");
        if (!root.GetProperty("ok").GetBoolean())
        {
            JsonElement error = root.GetProperty("error");
            if (error.GetProperty("code").GetString() == "operation_cancelled" && cancellation.IsCancellationRequested)
                throw new OperationCanceledException(cancellation);
            throw ApiException.Read(error);
        }
        return root.GetProperty("result").Clone();
    }

    private static void VerifyServerOwner(NamedPipeClientStream pipe)
    {
        IdentityReference? remoteOwner = PipesAclExtensions.GetAccessControl(pipe).GetOwner(typeof(SecurityIdentifier));
        if (remoteOwner is not SecurityIdentifier remoteSid) return;
        using WindowsIdentity current = WindowsIdentity.GetCurrent();
        if (remoteSid == current.User || remoteSid == current.Owner ||
            remoteSid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
            remoteSid.IsWellKnown(WellKnownSidType.LocalSystemSid))
            return;
        throw new ApiException("access_denied", "服务端命名管道不属于当前登录用户或本机管理员。");
    }

    private static async Task NotifyCancellationAsync(StreamWriter writer, CancellationToken caller, CancellationToken finished, CancellationToken exchange)
    {
        using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(caller, finished);
        try { await Task.Delay(Timeout.Infinite, wait.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (wait.IsCancellationRequested) { }
        if (!caller.IsCancellationRequested || finished.IsCancellationRequested) return;
        try { await writer.WriteLineAsync("cancel".AsMemory(), exchange).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    public async Task<JsonElement> WaitReadyAsync(JsonElement parameters, CancellationToken cancellation)
    {
        string? instance = parameters.TryGetProperty("instanceId", out JsonElement expectedInstance) ? expectedInstance.GetString() : null;
        uint? child = parameters.TryGetProperty("sessionId", out JsonElement expectedChild) ? expectedChild.GetUInt32() : null;
        while (true)
        {
            JsonElement state = await CallAsync("session.status", new { }, cancellation).ConfigureAwait(false);
            string currentInstance = state.GetProperty("instanceId").GetString()!;
            instance ??= currentInstance;
            uint? currentChild = state.GetProperty("childSessionId").ValueKind == JsonValueKind.Number
                ? state.GetProperty("childSessionId").GetUInt32() : null;
            if (instance != currentInstance || (child.HasValue && currentChild != child))
                throw new ApiException("session_changed", "等待期间宿主或子会话已改变，请重新读取状态。");
            child ??= currentChild;
            if (state.GetProperty("recoveryError").ValueKind == JsonValueKind.String)
                throw new ApiException("recovery_required", state.GetProperty("recoveryError").GetString()!)
                {
                    DiagnosticCode = state.TryGetProperty("recoveryCode", out var code) ? code.GetString() : null,
                    DiagnosticStage = "recovery"
                };
            if (state.GetProperty("ready").GetBoolean()) return state;
            if (state.GetProperty("state").GetString() == "error")
            {
                var failure = state.TryGetProperty("connectionFailure", out var detail) && detail.ValueKind == JsonValueKind.Object;
                throw new ApiException("operation_failed", state.GetProperty("lastError").GetString() ?? "连接失败。")
                {
                    DiagnosticCode = failure && detail.TryGetProperty("code", out var code) ? code.GetString() : null,
                    DiagnosticStage = failure && detail.TryGetProperty("stage", out var stage) ? stage.GetString() : null
                };
            }
            await Task.Delay(250, cancellation).ConfigureAwait(false);
        }
    }
}
