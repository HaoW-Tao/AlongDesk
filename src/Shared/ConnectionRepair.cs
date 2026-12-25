using Microsoft.Win32;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace AlongDesk;

internal static class ConnectionRepair
{
    internal static async Task<object> RunAsync(string method, JsonElement parameters, uint session, CancellationToken token)
    {
        try
        {
            if (method == "diagnostic.check")
                return await ConnectionDiagnostics.CheckAsync(parameters, session, token);
            var (action, mode) = ParseAction(method, parameters);
            return await ApplyAsync(action, mode, session, token);
        }
        catch (Exception ex)
        {
            string code = ex is InvalidOperationException or KeyNotFoundException ? "invalid_request" : Protocol.ErrorCode(ex);
            var api = ex as ApiException;
            string? cause = api?.DiagnosticCode is string id && ConnectionDiagnosis.Codes.Contains(id) ? id : null;
            string message = cause != null ? ConnectionDiagnosis.Message(cause, "en") : code switch
            {
                "invalid_request" => "Invalid diagnostic parameters.",
                "confirmation_required" => "Review the proposed changes and explicitly confirm this action.",
                "access_denied" => "Administrator access required.",
                "session_not_idle" => "The desktop is in use or its sign-out is unconfirmed.",
                "host_not_running" => "An existing Host is required for a verified retry.",
                "policy_conflict" => "Policy or recovery state changed. Review the current diagnostics.",
                "repair_unavailable" => "The proposed repair no longer matches the current state.",
                _ => "Local diagnostics could not complete. Run diagnostic.check to review the current state."
            };
            throw new ApiException(code, message)
            {
                DiagnosticCode = cause,
                DiagnosticStage = api?.DiagnosticStage is string stage ? DiagnosticLog.SafeStage(stage) : null
            };
        }
    }

    internal static (string Action, string? Mode) ParseAction(string method, JsonElement parameters)
    {
        if (!parameters.TryGetProperty("confirm", out var confirm) || confirm.ValueKind != JsonValueKind.True)
            throw new ApiException("confirmation_required", "Explicit confirmation required.");
        bool restore = method == "diagnostic.restore";
        if (restore) parameters.Only("confirm", "action");
        else parameters.Only("confirm", "action", "mode");
        string? requested = parameters.Text("action");
        if (restore ? requested is not (null or "passwordless") : requested is null or "restore" or "restoreSignIn")
            throw new ArgumentException("Invalid action.");
        string action = restore ? requested == null ? "restore" : "restoreSignIn" : requested!;
        string? mode = parameters.Text("mode");
        if (action != "classic" && mode != null) throw new ArgumentException("Unexpected mode.");
        if (!restore && action is not ("TermService" or "SessionEnv" or "UmRdpService" or "serviceDll" or "activeX" or
            "enableChild" or "hosts" or "classic" or "passwordless" or "retryNative" or "retryRdp" or "startupRestore"))
            throw new ArgumentException("Unknown repair.");
        return (action, mode);
    }

    internal static async Task<object> ApplyAsync(string action, string? mode, uint session, CancellationToken token, Func<CancellationToken, Task<JsonElement>>? interactive = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new ApiException("access_denied", "Administrator required.");
        token.ThrowIfCancellationRequested();
        if (action == "startupRestore") return StartupSuppression.RestoreAbandoned();
        if (action is "retryNative" or "retryRdp") return await RetryAsync(action, session, token, interactive);
        if (action is "passwordless" or "restoreSignIn")
        {
            bool restore = action == "restoreSignIn";
            ConnectionPolicy.ChangeSignIn(restore);
            return new { action = "passwordless", repaired = !restore, restored = restore, verified = true,
                passwordlessBackup = !restore, reconnectRequired = true };
        }
        if (action == "restore")
        {
            RequireIdleSharing();
            token.ThrowIfCancellationRequested();
            ConnectionPolicy.Restore();
            return new { restored = true, verified = true };
        }
        var check = ConnectionDiagnostics.Check(0, token);
        if (check.Checks.All(item => item.Action != action) || string.IsNullOrEmpty(action))
            throw new ApiException("repair_unavailable", "No matching repair.");
        token.ThrowIfCancellationRequested();
        if (action == "classic")
        {
            if (mode is not ("permanent" or "temporary")) throw new ApiException("invalid_request", "Choose a mode.");
            PipeClient client = new(session);
            var before = await client.CallAsync("session.status", new { }, token);
            if (interactive == null && !before.GetProperty("auth").GetProperty("savedCredential").GetBoolean())
                throw new ApiException("credential_required", "Provide the sign-in password in the Host diagnostics panel.");
            if (before.Field("connectionFailure")?.Int("exitCode") == 516)
                throw new ApiException("repair_unavailable", "Transport failure is not authentication evidence.");
            if (!CanTrial(before, interactive != null) || ChildSessionNative.GetCurrentChildSessionId() != null)
                throw new ApiException("session_not_idle", "An idle interactive host is required.");
            string instance = before.GetProperty("instanceId").GetString()!;
            RequireIdleSharing();
            token.ThrowIfCancellationRequested();
            bool live = await ConnectionPolicy.TrialAsync(mode == "permanent", check.Policy, async () =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(75));
                var state = interactive != null ? await interactive(timeout.Token)
                    : await client.CallAsync("session.connect", new { route = "rdp", prompt = false, remember = false }, timeout.Token);
                var started = state.GetProperty("connectionStartedAt").GetString();
                bool SameAttempt(JsonElement value) => started != null && value.GetProperty("instanceId").GetString() == instance &&
                    value.GetProperty("connectionStartedAt").GetString() == started;
                while (SameAttempt(state))
                {
                    if (state.GetProperty("state").GetString() is "disconnected" or "error") break;
                    if (state.GetProperty("ready").GetBoolean() && ChildSessionNative.GetCurrentChildSessionId() is uint id &&
                        Live(state, id) && ShellPresent(id))
                    {
                        var final = await client.CallAsync("session.status", new { }, timeout.Token);
                        return SameAttempt(final) && Live(final, id) && ChildSessionNative.GetCurrentChildSessionId() == id;
                    }
                    await Task.Delay(500, timeout.Token);
                    state = await client.CallAsync("session.status", new { }, timeout.Token);
                }
                return false;
            });
            return new TrialResult(live, live && mode == "permanent", !live || mode == "temporary");
        }
        ApplyComponent(action);
        var after = ConnectionDiagnostics.Check(0, token);
        string id = action == "enableChild" ? "childEnabled" : action;
        if (!after.Checks.Any(item => item.Id == id && item.Passed == true)) throw new IOException();
        return new { repaired = true, action, verified = true };
    }

    private static async Task<object> RetryAsync(string action, uint session, CancellationToken token,
        Func<CancellationToken, Task<JsonElement>>? interactive)
    {
        var client = new PipeClient(session);
        var capabilities = await client.CallAsync("host.capabilities", new { }, token);
        bool native = action == "retryNative";
        string route = native ? "full" : "rdp";
        if (!capabilities.Flag("connectFullAudioMode"))
            throw new ApiException("version_mismatch", "Update the Host for guarded retries.");
        var before = await client.CallAsync("session.status", new { }, token);
        if (before.Text("state") is not ("idle" or "disconnected" or "error") || !before.Flag("hostDesktopInteractive") ||
            before.Flag("connected") || before.Flag("ready") || before.Field("childSessionId") != null ||
            before.Flag("fullSessionActive") || before.Flag("fullSignOutUncertain") || before.Flag("startupSettling") ||
            before.Field("recoveryError") != null || ChildSessionNative.GetCurrentChildSessionId() != null)
            throw new ApiException("session_not_idle", "An idle interactive desktop is required.");
        if (interactive == null && before.Field("auth") is { } auth && !auth.Flag("savedCredential") &&
            (native || !auth.Flag("blankPassword")))
            throw new ApiException("credential_required", "Use the interactive Host to supply credentials.")
                { DiagnosticCode = "credential_required", DiagnosticStage = "preflight" };
        string expectedInstance = before.Id("instanceId");
        object options = native ? new { route, fullAudioMode = "native", prompt = false, remember = false, expectedInstance }
            : new { route, prompt = false, remember = false, expectedInstance };
        var state = interactive == null ? await client.CallAsync("session.connect", options, token) : await interactive(token);
        var started = state.Text("connectionStartedAt");
        while (started != null && started != before.Text("connectionStartedAt") && state.Text("instanceId") == expectedInstance &&
            state.Text("connectionStartedAt") == started && state.Text("sessionRoute") == route)
        {
            if (state.Flag("ready") && state.Int("childSessionId") is > 0 and var child &&
                Live(state, (uint)child) && state.Field("sessionGeneration") != null &&
                (native ? state.Text("appliedFullAudioMode") == "native" : ChildSessionNative.GetCurrentChildSessionId() == child))
            {
                long logon = native ? ChildSessionNative.LogonTime((uint)child, true) : 0;
                var final = await client.CallAsync("session.status", new { }, token);
                if (final.Text("instanceId") != expectedInstance || final.Text("sessionGeneration") != state.Text("sessionGeneration") ||
                    final.Text("connectionStartedAt") != started || final.Text("sessionRoute") != route || !Live(final, (uint)child) ||
                    (native ? final.Text("appliedFullAudioMode") != "native" || logon <= 0 ||
                        ChildSessionNative.LogonTime((uint)child, true) != logon : ChildSessionNative.GetCurrentChildSessionId() != child)) break;
                return new { action, connected = true, verified = true, sessionRoute = route,
                    appliedFullAudioMode = native ? "native" : null, resolvedBy = "workaround", persistent = false };
            }
            if (state.Text("state") is "error" or "disconnected" || state.Flag("ready"))
            {
                var failure = state.Field("connectionFailure");
                throw new ApiException("connection_failed", "Retry failed verification.")
                {
                    DiagnosticCode = failure?.Text("code") is string code && ConnectionDiagnosis.Codes.Contains(code) ? code : null,
                    DiagnosticStage = failure == null ? null : DiagnosticLog.SafeStage(failure.Value.Text("stage"))
                };
            }
            await Task.Delay(300, token);
            state = await client.CallAsync("session.status", new { }, token);
        }
        throw new ApiException("session_changed", "The login changed during verification.");
    }

    internal sealed record TrialResult(bool Connected, bool Permanent, bool Restored);

    internal static bool CanTrial(JsonElement s, bool interactive = false)
    {
        return s.Field("auth") is { } auth && (!s.TryGetProperty("sessionRoute", out var route) || route.GetString() == "rdp") &&
            s.Text("state") is "idle" or "disconnected" or "error" && s.Flag("hostDesktopInteractive") &&
            s.TryGetProperty("recoveryError", out var error) && error.ValueKind == JsonValueKind.Null &&
            s.TryGetProperty("childSessionId", out var child) && child.ValueKind == JsonValueKind.Null &&
            s.Bool("connected") == false && s.Bool("ready") == false && s.Bool("startupSettling") == false &&
            !s.Flag("fullSessionActive") && !s.Flag("fullSignOutUncertain") &&
            auth.Text("accountKind") is "local" or "microsoft" && (interactive || auth.Flag("savedCredential")) &&
            auth.Bool("blankPassword") == false && auth.Bool("passwordlessRestricted") == false;
    }

    internal static bool Live(JsonElement s, uint id) => id > 0 && id != s.GetProperty("hostSessionId").GetUInt32() &&
        s.GetProperty("childSessionId").ValueKind == JsonValueKind.Number && s.GetProperty("childSessionId").GetUInt32() == id &&
        s.GetProperty("connected").GetBoolean() && s.GetProperty("ready").GetBoolean() &&
        Positive(s.GetProperty("display").GetProperty("actualWidth")) && Positive(s.GetProperty("display").GetProperty("actualHeight"));

    private static bool Positive(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.GetInt32() > 0;

    private static bool ShellPresent(uint id)
    {
        bool found = false;
        foreach (var p in Process.GetProcessesByName("explorer"))
            using (p) { if (p.SessionId == id) found = true; }
        return found;
    }

    private static void RequireIdleSharing()
    {
        if (!ConnectionDiagnostics.Sharing().Idle) throw new ApiException("smb_busy", "SMB activity is present or unknown.");
        if (ConnectionDiagnostics.Managed() != false) throw new ApiException("managed_policy", "Policy ownership is not local or unknown.");
    }

    private static void ApplyComponent(string action)
    {
        string system = Environment.SystemDirectory;
        void Run(string tool, params string[] args)
        {
            var start = new ProcessStartInfo(Path.Combine(system, tool))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            using var p = Process.Start(start) ?? throw new IOException();
            var output = p.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            var error = p.StandardError.BaseStream.CopyToAsync(Stream.Null);
            if (!p.WaitForExit(30000) || p.ExitCode != 0) throw new IOException();
            Task.WaitAll(output, error);
        }
        switch (action)
        {
            case "activeX":
                Run("regsvr32.exe", "/s", Path.Combine(system, "mstscax.dll"));
                break;
            case "serviceDll":
                if (!File.Exists(Path.Combine(system, "termsrv.dll"))) throw new IOException();
                using (var key = Registry.LocalMachine.OpenSubKey(ConnectionDiagnostics.Parameters, true)!)
                {
                    using var backup = Registry.LocalMachine.CreateSubKey(ConnectionPolicy.Journal);
                    if (backup.GetValue("ServiceDllBackup") == null)
                        backup.SetValue("ServiceDllBackup", key.GetValue("ServiceDll", "", RegistryValueOptions.DoNotExpandEnvironmentNames)!);
                    key.SetValue("ServiceDll", @"%SystemRoot%\System32\termsrv.dll", RegistryValueKind.ExpandString);
                }
                break;
            case "enableChild": ChildSessionNative.EnableIfNeeded(); break;
            case "hosts":
                string path = ConnectionDiagnostics.Hosts;
                string text = Encoding.Latin1.GetString(File.ReadAllBytes(path));
                File.Copy(path, path + ".AlongDesk-" + Guid.NewGuid().ToString("N") + ".bak");
                File.WriteAllBytes(path, Encoding.Latin1.GetBytes(ConnectionDiagnostics.RepairHosts(text)));
                Run("ipconfig.exe", "/flushdns");
                break;
            case "TermService" or "SessionEnv" or "UmRdpService":
                ConnectionService.Repair(action);
                break;
            default: throw new ApiException("invalid_request", "Unknown repair.");
        }
    }
}
