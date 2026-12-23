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
                return await Task.Run(() => ConnectionDiagnostics.Check(0, token), token).WaitAsync(token);
            if (!parameters.TryGetProperty("confirm", out var confirm) || confirm.ValueKind != JsonValueKind.True)
                throw new ApiException("confirmation_required", "Explicit confirmation required.");
            string action = method == "diagnostic.restore" ? "restore" : parameters.GetProperty("action").GetString()!;
            if (action == "restore" && method != "diagnostic.restore") throw new ApiException("invalid_request", "Use diagnostic.restore.");
            string? mode = parameters.TryGetProperty("mode", out var m) ? m.GetString() : null;
            return await ApplyAsync(action, mode, session, token);
        }
        catch (Exception ex)
        {
            string code = ex is InvalidOperationException or KeyNotFoundException ? "invalid_request" : Protocol.ErrorCode(ex);
            throw new ApiException(code, "Local diagnostics could not complete. Run diagnostic.check to review the current state.");
        }
    }

    internal static async Task<object> ApplyAsync(string action, string? mode, uint session, CancellationToken token, Func<CancellationToken, Task<JsonElement>>? interactive = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new ApiException("access_denied", "Administrator required.");
        if (action == "restore")
        {
            RequireIdleSharing();
            token.ThrowIfCancellationRequested();
            ConnectionPolicy.Restore();
            return new { restored = true };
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
                    : await client.CallAsync("session.connect", new { prompt = false, remember = false }, timeout.Token);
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
        return new { repaired = true, action };
    }

    internal sealed record TrialResult(bool Connected, bool Permanent, bool Restored);

    internal static bool CanTrial(JsonElement s, bool interactive = false)
    {
        var auth = s.GetProperty("auth");
        return (!s.TryGetProperty("sessionRoute", out var route) || route.GetString() == "rdp") &&
            s.GetProperty("state").GetString() is "idle" or "disconnected" or "error" &&
            s.GetProperty("recoveryError").ValueKind == JsonValueKind.Null && s.GetProperty("hostDesktopInteractive").GetBoolean() &&
            !s.GetProperty("connected").GetBoolean() && !s.GetProperty("ready").GetBoolean() &&
            s.GetProperty("childSessionId").ValueKind == JsonValueKind.Null && !s.GetProperty("startupSettling").GetBoolean() &&
            auth.GetProperty("accountKind").GetString() is "local" or "microsoft" && (interactive || auth.GetProperty("savedCredential").GetBoolean()) &&
            !auth.GetProperty("blankPassword").GetBoolean() && !auth.GetProperty("passwordlessRestricted").GetBoolean();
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
