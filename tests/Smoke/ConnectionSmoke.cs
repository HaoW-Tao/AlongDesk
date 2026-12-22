using AlongDesk;
using System.Text.Json;

internal static class ConnectionSmoke
{
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
    }

    private static bool SharesAvailable()
    {
        try
        {
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
            return locator.ConnectServer(".", @"root\cimv2").ExecQuery("SELECT Name, Type FROM Win32_Share").Count >= 0;
        }
        catch (System.Runtime.InteropServices.COMException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static async Task RunAsync(string root)
    {
        if (SharesAvailable())
            Check(ConnectionDiagnostics.Sharing().FileShares is >= 0, "Win32_Share COM property access");
        foreach (object type in new object[] { 0, 0u, int.MinValue, 0x80000000u })
            Check(ConnectionDiagnostics.IsFolder("Share", ConnectionDiagnostics.ShareType(type)), "boxed share type");
        foreach (uint hr in new uint[] { 0x8004100E, 0x80041002, 0x80041010, 0x80041003 })
        {
            bool Missing() => throw new System.Runtime.InteropServices.COMException("rsop", unchecked((int)hr));
            Check(ConnectionDiagnostics.Managed(() => false, () => false, Missing) == (hr == 0x80041003 ? (bool?)null : false), "RSoP");
            Check(ConnectionDiagnostics.Managed(() => true, Missing, Missing) == true &&
                ConnectionDiagnostics.Managed(() => false, () => true, Missing) == true &&
                ConnectionDiagnostics.Managed(Missing, () => false, () => false) == null, "domain and registry policy");
        }
        var first = JsonSerializer.SerializeToElement(new { state = "error", connected = false, ready = false,
            hostDesktopInteractive = true, recoveryError = (string?)null, childSessionId = (int?)null, startupSettling = false,
            auth = new { accountKind = "local", savedCredential = false, blankPassword = false, passwordlessRestricted = false } });
        Check(!ConnectionRepair.CanTrial(first) && ConnectionRepair.CanTrial(first, true), "first-use interactive retry only");
        var cold = new ConnectionAttempt(7, true, null);
        Check(cold.Current(7, true, false) && !cold.Current(8, true, false) &&
            !cold.Current(7, false, false) && !cold.Current(7, true, true), "late callback");
        Check(ConnectionAttempt.RetryDelayMs == 400 && cold.TakeRetry(516, false) && !cold.TakeRetry(516, false), "one retry");
        Check(!new ConnectionAttempt(1, false, null).TakeRetry(516, false), "warm");
        Check(!new ConnectionAttempt(1, true, 42).TakeRetry(516, false), "existing");
        var connected = new ConnectionAttempt(2, true, null);
        Check(!connected.TakeRetry(516, true) && !connected.TakeRetry(264, false), "cancelled or other error");
        connected.MarkConnected();
        Check(!connected.TakeRetry(516, false), "after connect");
        Check(!ConnectionAttempt.PasswordRejected(-2) && !ConnectionAttempt.PasswordRejected(516) &&
            ConnectionAttempt.PasswordRejected(0), "credential evidence");

        var form = File.ReadAllText(Path.Combine(root, "src/Host/MainForm.cs"));
        string Between(string a, string b) => form[form.IndexOf(a, StringComparison.Ordinal)..form.IndexOf(b, StringComparison.Ordinal)];
        Check(!Between("control.OnDisconnected", "control.OnFatalError").Contains("InvalidateRejectedPassword"), "disconnect preserves DPAPI");
        Check(!form.Contains("ConnectionDiagnostics.Check") && !form.Contains("ShowDiagnosticsAsync") &&
            !Between("private object Status()", "private async Task<object?> DispatchPipeAsync").Contains("InspectCurrentAccount"), "normal path");
        Check(!Capabilities.HostMethods.Any(m => m.StartsWith("diagnostic.")), "no write RPC");
        foreach (string method in new[] { "diagnostic.repair", "diagnostic.restore" })
        {
            try { await ConnectionRepair.RunAsync(method, JsonSerializer.SerializeToElement(new { confirm = false }), 1, default); throw new Exception(method); }
            catch (ApiException e) when (e.Code == "confirmation_required") { }
        }

        DateTime now = DateTime.UtcNow;
        Guid client = Guid.NewGuid(), server = Guid.NewGuid();
        List<ConnectionEvent> rows = [new(now.AddSeconds(-1), 4, default, "precheck"), new(now, 4, client, "start")];
        var disc = new ConnectionEvent(now.AddSeconds(16), 4, client, "disconnect", 516);
        var late = new ConnectionEvent(now.AddSeconds(3), 5, server, "listen");
        var timeout = new ConnectionEvent(now.AddSeconds(15), 4, client, "tcp_timeout");
        Check(ConnectionDiagnostics.Correlate([.. rows, late, timeout, disc], 4, true).Diagnosis == "listener_late_suspected", "cold 16s");
        Check(ConnectionDiagnostics.Correlate([.. rows, late, timeout, disc], 4, false).Diagnosis == "transport_failed", "missing manager");
        var accept = new ConnectionEvent(now, 5, server, "accept");
        var hs = new ConnectionEvent(now, 5, server, "handshake");
        var ssl = new ConnectionEvent(now, 4, client, "ssl_failed");
        var ntlm = new ConnectionEvent(now.AddMilliseconds(1999), 6, default, "network_unknown");
        ConnectionEvidence Evidence(params ConnectionEvent[] extra) => ConnectionDiagnostics.Correlate([.. rows, accept, .. extra], 4, true);
        Check(Evidence(hs, ssl).Diagnosis == "authentication_failed" && Evidence(ntlm).NetworkUnknown, "paired evidence");
        Check(!Evidence(ntlm with { Time = now.AddSeconds(2) }).NetworkUnknown && !Evidence(hs with { Activity = client }, ssl).HandshakeFailed,
            "unrelated evidence");
        Check(!Evidence(accept, hs, ssl).Accepted261 && !Evidence(ssl with { Kind = "connected" }).Accepted261, "ambiguous or connected");
        Check(Evidence(ntlm, disc).Diagnosis == "transport_failed" && ConnectionDiagnostics.Correlate(rows, 4, true, true).Truncated, "never infer password from socket error");
        Check(ConnectionDiagnostics.IsFolder("private$", 0x80000000) && !ConnectionDiagnostics.IsFolder("ADMIN$", 0) &&
            !ConnectionDiagnostics.IsFolder("C$", 0) && !ConnectionDiagnostics.IsFolder("private", 1), "share filtering");
        var idle = new SharingImpact(null, 2, null, 0, 0);
        Check(idle.Idle && !(idle with { InboundSessions = null }).Idle && !(idle with { OutboundConnections = 1 }).Idle, "SMB protection");
        string text = "127.0.0.1 localhost\r\n10.0.0.1 localhost other # comment\r\n";
        Check(ConnectionDiagnostics.RepairHosts(text) == "127.0.0.1 localhost\r\n10.0.0.1 other # comment\r\n", "hosts aliases");
        var report = new ConnectionReport([new("forceGuest", false, "classic")], new(1, 0), idle, Evidence(ntlm), false, false, false);
        string language = UiText.Language;
        try
        {
            foreach (string locale in new[] { "zh-CN", "en" })
            {
                UiText.Language = locale;
                string caption = ConnectionText.FailureText("private-path", 516) + ConnectionText.Sharing(idle);
                Check(caption.Contains("516") && !caption.Contains("private") && caption.Contains("?") &&
                    caption.Contains(locale == "en" ? "Guest" : "来宾"), "localized safe summary");
            }
        }
        finally { UiText.Language = language; }
        var json = JsonSerializer.Serialize(report, Protocol.Json);
        foreach (string secret in new[] { "private$", "S-1-", "用户名", "userName", "machineName", "path", "password\"", "pid\"", client.ToString() })
            Check(!json.Contains(secret, StringComparison.OrdinalIgnoreCase), "sensitive report field");
        var ready = JsonSerializer.SerializeToElement(new { childSessionId = 5, hostSessionId = 1, connected = true, ready = true,
            display = new { actualWidth = 1280, actualHeight = 720 } });
        Check(ConnectionRepair.Live(ready, 5) && !ConnectionRepair.Live(ready, 1) && !ConnectionRepair.Live(ready, 6), "WTS verification");
    }
}
