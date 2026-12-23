using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace AlongDesk;

internal sealed class ProcessLaunchService : IDisposable
{
    private readonly SemaphoreSlim _launchGate = new(1);
    private readonly ProcessTracker _processes = new();

    public async Task<object?> LaunchAsync(SessionTarget target, LaunchRequest request, bool elevated, bool allowExistingInstance, CancellationToken cancellation)
    {
        int launchBudget = request.CaptureOutput ? Math.Max(Protocol.LaunchTimeoutSeconds, request.WaitSeconds + 35) : Protocol.LaunchTimeoutSeconds;
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(launchBudget));
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        await _launchGate.WaitAsync(limit.Token).ConfigureAwait(false);
        try
        {
            _processes.EnsureCapacity();
            if (!allowExistingInstance && ChildSessionApplications.OtherSessions(request.Executable, request.SessionId).Length > 0)
                throw new ApiException("application_conflict", "This executable is already running on another desktop. Close it there, or pass allowExistingInstance:true if it supports multiple instances.");
            string name = "AlongDesk-Launch-" + Guid.NewGuid().ToString("N");
            using NamedPipeServerStream pipe = CreatePipe(name);
            string helper = InteractiveDesktopLauncher.ResolveCompanionExecutable(
                "alongdesk-worker.exe", "Worker", "net10.0-windows10.0.19041.0");
            if (!File.Exists(helper)) throw new FileNotFoundException("Keep alongdesk-worker.exe beside AlongDesk.exe.", helper);
            if (target.Id != request.SessionId) throw SessionCoordinator.Changed();
            await ChildSessionProcessLauncher.ConnectAsync(target, helper, $"--launch-helper {name} {request.SessionId}",
                AppContext.BaseDirectory, elevated, pipe, SeatCommand.Launch, Guid.ParseExact(name[^32..], "N"), limit.Token).ConfigureAwait(false);
            if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint session) || session != request.SessionId)
                throw new ApiException("wrong_session", "Launch helper connected from a different session.");
            return await CompleteHandshakeAsync(request with { RequireElevation = elevated }, pipe, limit.Token, timeout.Token, target).ConfigureAwait(false);
        }
        finally { _launchGate.Release(); }
    }

    internal static NamedPipeServerStream CreatePipe(string name)
    {
        using WindowsIdentity owner = WindowsIdentity.GetCurrent();
        PipeSecurity security = new();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(owner.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        // Explicit account ACL permits the same user's non-elevated helper, unlike CurrentUserOnly.
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);
    }

    internal async Task<object?> CompleteHandshakeAsync(LaunchRequest request, NamedPipeServerStream pipe, CancellationToken cancellation,
        CancellationToken completionDeadline = default, SessionTarget? target = null)
    {
        cancellation.ThrowIfCancellationRequested();
        using StreamReader reader = new(pipe, new UTF8Encoding(false), false, 4096, true);
        using StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, Protocol.Json).AsMemory(), cancellation).ConfigureAwait(false);
        JsonElement response = JsonSerializer.Deserialize<JsonElement>(await Protocol.ReadLineAsync(reader, cancellation).ConfigureAwait(false));
        if (!response.GetProperty("ok").GetBoolean())
            throw new ApiException(response.GetProperty("error").GetProperty("code").GetString()!, response.GetProperty("error").GetProperty("message").GetString()!);
        if (!response.GetProperty("result").GetProperty("prepared").GetBoolean()) throw new IOException("Launch helper did not prepare the request.");
        cancellation.ThrowIfCancellationRequested();
        target?.Require();
        // Commit boundary: from here, finish recording the actual process even if the caller cancels.
        using CancellationTokenSource committed = CancellationTokenSource.CreateLinkedTokenSource(completionDeadline);
        committed.CancelAfter(TimeSpan.FromSeconds(request.CaptureOutput ? request.WaitSeconds + 25 : 35));
        try
        {
            await writer.WriteLineAsync("start".AsMemory(), committed.Token).ConfigureAwait(false);
            response = JsonSerializer.Deserialize<JsonElement>(await Protocol.ReadLineAsync(reader, committed.Token).ConfigureAwait(false));
            if (!response.GetProperty("ok").GetBoolean())
                throw new ApiException(response.GetProperty("error").GetProperty("code").GetString()!, response.GetProperty("error").GetProperty("message").GetString()!);
            LaunchedProcess started = response.GetProperty("result").Deserialize<LaunchedProcess>(Protocol.Json)!;
            Process? process = null;
            try
            {
                process = Process.GetProcessById(started.ProcessId);
                _ = process.Handle;
                if (process.StartTime.ToUniversalTime().Ticks != started.StartedAt || process.SessionId != request.SessionId)
                {
                    process.Dispose();
                    throw new ApiException("session_changed", "Launched process identity changed.");
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            { process?.Dispose(); process = null; }
            object result;
            if (process is not null)
            {
                try { result = _processes.Track(process, request.SessionId, target == null ? null : target.Require); }
                catch { process.Dispose(); throw; }
                await writer.WriteLineAsync("tracked".AsMemory(), committed.Token).ConfigureAwait(false);
            }
            else
            {
                await writer.WriteLineAsync("exit".AsMemory(), committed.Token).ConfigureAwait(false);
                JsonElement exit = JsonSerializer.Deserialize<JsonElement>(await Protocol.ReadLineAsync(reader, committed.Token).ConfigureAwait(false));
                result = _processes.TrackExited(started.ProcessId, started.StartedAt, exit.GetProperty("exitCode").GetInt32(), request.SessionId, target == null ? null : target.Require);
            }
            Dictionary<string, JsonElement> tracked = JsonSerializer.SerializeToElement(result, Protocol.Json).Deserialize<Dictionary<string, JsonElement>>()!;
            if (target != null) tracked["sessionGeneration"] = JsonSerializer.SerializeToElement(target.Identity.Generation);
            if (request.CaptureOutput)
            {
                await writer.WriteLineAsync("capture".AsMemory(), committed.Token).ConfigureAwait(false);
                JsonElement captured = JsonSerializer.Deserialize<JsonElement>(await Protocol.ReadLineAsync(reader, committed.Token).ConfigureAwait(false));
                if (captured.TryGetProperty("exited", out var exProp) && exProp.GetBoolean())
                {
                    tracked["state"] = JsonSerializer.SerializeToElement("exited");
                    if (captured.TryGetProperty("exitCode", out var ecProp)) tracked["exitCode"] = ecProp.Clone();
                }
                foreach (string key in new[] { "stdout", "stderr", "outputTruncated", "timedOut", "streamsComplete" })
                    if (captured.TryGetProperty(key, out var val)) tracked[key] = val.Clone();
            }
            tracked["cancellationRequested"] = JsonSerializer.SerializeToElement(cancellation.IsCancellationRequested);
            if (!string.IsNullOrWhiteSpace(request.ProfileName))
            {
                tracked["profileName"] = JsonSerializer.SerializeToElement(request.ProfileName);
                tracked["profilePath"] = JsonSerializer.SerializeToElement(request.ProfileRoot);
            }
            return tracked;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        { throw new ApiException("launch_unconfirmed", "Launch was committed, but its result could not be confirmed. Query application.list before deciding what to do; do not retry automatically."); }
    }

    public async Task<object?> GetAsync(JsonElement p, bool wait, CancellationToken cancellation) =>
        await _processes.GetAsync(p, wait, cancellation).ConfigureAwait(false);
    public void Dispose() => _processes.Dispose();

    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint sessionId);
}
