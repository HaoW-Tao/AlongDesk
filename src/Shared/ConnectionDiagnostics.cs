using Microsoft.Win32;
using System.Diagnostics.Eventing.Reader;
using System.Net;
using System.Text.Json;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AlongDesk;

internal sealed record ConnectionFinding(string Id, bool? Passed, string? Action = null);
internal sealed record SharingImpact(bool? GuestEnabled, int? FileShares, int? SharedPrinters,
    int? InboundSessions, int? OutboundConnections)
{
    public bool Idle => InboundSessions == 0 && OutboundConnections == 0;
}
internal sealed partial record ConnectionReport(List<ConnectionFinding> Checks, LsaValues Policy, SharingImpact Sharing,
    ConnectionEvidence Evidence, bool Backup, bool Pending, bool? Managed, LsaValues? RestoreTo = null);
internal sealed record ConnectionEvent(DateTime Time, int Pid, Guid Activity, string Kind, int? Reason = null);
internal sealed record ConnectionEvidence(string Diagnosis = "incomplete_evidence", int? Reason = null,
    bool LocalLogonPassed = false, bool Accepted261 = false, bool ListenerLate258 = false,
    bool TcpTimeout = false, bool ClientSslFailure = false, bool HandshakeFailed = false, bool NetworkUnknown = false,
    bool Truncated = false, int UnavailableChannels = 0);

internal static class ConnectionDiagnostics
{
    internal const string Parameters = @"SYSTEM\CurrentControlSet\Services\TermService\Parameters";
    internal static string Hosts => Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");
    private const string Smb = @"root\Microsoft\Windows\SMB";

    private static T? Probe<T>(Func<T> read) where T : struct
    {
        try { return read(); }
        catch { return null; }
    }

    private static IEnumerable<object> Query(string query, string scope = @"root\cimv2")
    {
        dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
        foreach (dynamic row in locator.ConnectServer(".", scope).ExecQuery("SELECT * FROM " + query)) yield return row;
    }

    // SWbemObject dynamic dispatch can bind Type to the wrong COM member.
    private static object Field(dynamic row, string name) => row.Properties_.Item(name).Value;

    internal static bool IsFolder(string name, uint type) => type is 0 or 0x80000000 &&
        !Regex.IsMatch(name, @"^(?:[A-Z]|ADMIN|IPC|PRINT)\$$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static SharingImpact Sharing() => new(
        Probe(() => !(bool)Field(Query("Win32_UserAccount WHERE LocalAccount=TRUE AND SID LIKE '%-501'").Single(), "Disabled")),
        Probe(() => Query("Win32_Share").Count(s => IsFolder((string)Field(s, "Name"), ShareType(Field(s, "Type"))))),
        Probe(() => Query("Win32_Printer WHERE Local=TRUE AND Shared=TRUE").Count()),
        Probe(() => Query("MSFT_SmbSession", Smb).Count()), Probe(() => Query("MSFT_SmbConnection", Smb).Count()));

    // Automation also represents CIM_UINT32 as a signed VT_I4, including the special-share bit.
    internal static uint ShareType(object value) => value is int n && n < 0 ? unchecked((uint)n)
        : Convert.ToUInt32(value, System.Globalization.CultureInfo.InvariantCulture);

    internal static bool? Managed() => Managed(
        () => (bool)Field(Query("Win32_ComputerSystem").Single(), "PartOfDomain"),
        () => new[] { @"SOFTWARE\Policies\Microsoft\Windows\System", @"SOFTWARE\Policies\Microsoft\Windows\Lsa",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System" }.Any(path =>
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key?.GetValue("ForceGuest") != null || key?.GetValue("LimitBlankPasswordUse") != null;
        }),
        () => Query("RSOP_SecuritySettingNumeric", @"root\rsop\computer")
            .Any(r => Regex.IsMatch((string)Field(r, "KeyName"), "ForceGuest|LimitBlankPasswordUse", RegexOptions.IgnoreCase)));

    internal static bool? Managed(Func<bool> domain, Func<bool> locked, Func<bool> snapshot)
    {
        var joined = Probe(domain);
        if (joined != false) return joined;
        var configured = Probe(locked);
        if (configured != false) return configured;
        try { return snapshot(); }
        catch (System.Runtime.InteropServices.COMException e) when (
            (uint)e.HResult is 0x8004100E or 0x80041002 or 0x80041010) { return false; }
        catch { return null; }
    }

    internal static string RepairHosts(string text)
    {
        // Treat the file as bytes, including the optional UTF-8 BOM.
        const string bom = "\u00ef\u00bb\u00bf";
        if (text.StartsWith(bom, StringComparison.Ordinal)) return bom + RepairHosts(text[bom.Length..]);
        return Regex.Replace(text, @"(?m)^[^\r\n#]+", line =>
        {
            var parts = Regex.Split(line.Value.Trim(), @"\s+");
            if (parts.Length < 2 || !IPAddress.TryParse(parts[0], out var ip) || IPAddress.IsLoopback(ip)) return line.Value;
            var keep = parts.Where(x => !x.TrimEnd('.').Equals("localhost", StringComparison.OrdinalIgnoreCase)).ToArray();
            return keep.Length == parts.Length ? line.Value : keep.Length == 1 ? "" : string.Join(" ", keep) + " ";
        });
    }

    internal static async Task<ConnectionReport> CheckAsync(JsonElement parameters, uint session, CancellationToken token)
    {
        parameters.Only("route", "language", "includeRuntime");
        var route = Protocol.Route(parameters);
        var language = parameters.Text("language") ?? "zh-CN";
        if (language is not ("zh-CN" or "en")) throw new ArgumentException("Invalid language.");
        JsonElement runtime = default;
        if (parameters.Bool("includeRuntime") != false)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(1500);
            try
            {
                var snapshot = await new PipeClient(session).CallAsync("session.status", new { }, limit.Token);
                if (snapshot.Text("sessionRoute") is "rdp" or "full") runtime = snapshot;
            }
            catch (Exception) when (!token.IsCancellationRequested) { /* Offline checks remain available. */ }
        }
        return await Task.Run(() =>
        {
            var facts = Collect(route, language, runtime, token);
            var baseline = Check(runtime.Field("hostProcessId") is { ValueKind: JsonValueKind.Number } pid &&
                pid.TryGetInt32(out int id) ? id : 0, token);
            try { return new ConnectionDiagnosis(baseline, facts).Build(); }
            catch (Exception ex) when (facts.Online && ex is ArgumentException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                return new ConnectionDiagnosis(baseline, facts with { Runtime = default }).Build();
            }
        }, token).WaitAsync(token);
    }

    internal static DiagnosticFacts Collect(string? route, string language, JsonElement runtime, CancellationToken token)
    {
        static T? Read<T>(Func<T> read) where T : class
        {
            try { return read(); }
            catch (Exception e) when (e is not OperationCanceledException) { return null; }
        }
        var settings = Read(() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Protocol.LocalData, "AlongDesk", "settings.json"))));
        using (settings)
        {
            var local = settings?.RootElement ?? default;
            route ??= runtime.Text("sessionRoute") ?? (Read(() => local.Text("sessionRoute") ?? "") == "full" ? "full" : "rdp");
            string mode = Read(() => runtime.Text("appliedFullAudioMode") ?? runtime.Text("fullAudioMode") ??
                local.Text("fullAudioMode") ?? "relay") == "native" ? "native" : "relay";
            var account = Read(SessionAuth.InspectSignInPolicy);
            bool? backup = Probe(ConnectionPolicy.HasSignInBackup);
            var startup = Read(StartupSuppression.Inspect);
            token.ThrowIfCancellationRequested();
            var full = route == "full" ? Read(() => ConnectionFullDiagnostics.Inspect(token)) : null;
            var audio = route == "full" ? Read(() => DesktopAudioInstaller.Status(new WindowsAudioMachine(DesktopAudioInstaller.BuildDirectory))) : null;
            return new(route, language, mode, runtime, account, backup, startup, full, audio);
        }
    }

    internal static object Summary(CancellationToken token)
    {
        var facts = Collect("full", "en", default, token);
        var full = facts.Full;
        var audio = facts.Audio;
        return new
        {
            full = new { payloadPresent = full?.PayloadPresent, exportsAvailable = full?.Support switch
                { 0 => (bool?)true, 30 or 31 => false, _ => null }, runDirectoryTrusted = full?.DirectoryTrusted },
            audio = new { installed = audio?.Installed, ready = audio?.Ready, legacyInstalled = audio?.LegacyInstalled,
                enhancementsEnabled = audio?.EnhancementsEnabled, defaultMatches = audio?.DefaultMatches },
            startup = new { pendingCount = facts.Startup?.PendingCount },
            issueCodes = new ConnectionDiagnosis(new([], default, new(null, null, null, null, null), new(), false, false, null), facts)
                .Build().Issues.Select(i => i.Code).ToArray()
        };
    }

    internal static ConnectionReport Check(int hostPid, CancellationToken token)
    {
        var checks = new List<ConnectionFinding>();
        void CheckOne(string id, bool? pass, string? action = null)
        {
            token.ThrowIfCancellationRequested();
            checks.Add(new(id, pass, pass == false ? action : null));
        }
        bool? dll = Probe(() => File.Exists(Path.Combine(Environment.SystemDirectory, "termsrv.dll")) &&
            string.Equals(Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + Parameters, "ServiceDll", null) as string,
                Path.Combine(Environment.SystemDirectory, "termsrv.dll"), StringComparison.OrdinalIgnoreCase));
        CheckOne("serviceDll", dll, "serviceDll");
        foreach (string name in new[] { "TermService", "UmRdpService", "SessionEnv" })
            checks.Add(ConnectionService.Inspect(name, dll == true));
        var permitted = Probe(() => Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services",
            "fDenyChildConnections", null) is null or 0);
        CheckOne("childPolicy", permitted);
        CheckOne("childConfiguration", Probe(() => Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Terminal Server",
            "fDenyChildConnections", null) is null or 0));
        CheckOne("childEnabled", Probe(ChildSessionNative.IsEnabled), permitted == true ? "enableChild" : null);
        CheckOne("activeX", Probe(() => File.Exists(Path.Combine(Environment.SystemDirectory, "mstscax.dll")) &&
            string.Equals(Registry.GetValue(@"HKEY_CLASSES_ROOT\CLSID\{A0C63C30-F08D-4AB4-907C-34905D770C7D}\InprocServer32", "", null)
                as string, Path.Combine(Environment.SystemDirectory, "mstscax.dll"), StringComparison.OrdinalIgnoreCase)), "activeX");
        CheckOne("hosts", Probe(() =>
        {
            if (!File.Exists(Hosts)) return true;
            var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(Hosts));
            return RepairHosts(text) == text;
        }), "hosts");
        CheckOne("loopback", Probe(() => Dns.GetHostAddresses("localhost") is { Length: > 0 } addresses && addresses.All(IPAddress.IsLoopback)));
        var policy = Probe(() =>
        {
            using var key = Registry.LocalMachine.OpenSubKey(ConnectionPolicy.Lsa)!;
            return new LsaValues(ConnectionPolicy.Dword(key, "ForceGuest"), ConnectionPolicy.Dword(key, "LimitBlankPasswordUse"));
        }) ?? default;
        using var journal = Registry.LocalMachine.OpenSubKey(ConnectionPolicy.Journal);
        using var legacy = Registry.LocalMachine.OpenSubKey(ConnectionPolicy.Legacy);
        object? original = journal?.GetValue("Original") ?? legacy?.GetValue("Original");
        bool backup = original != null;
        LsaValues? restoreTo = original switch { "v1:1:0" => new(1, 0), "v1:1:1" => new(1, 1), _ => null };
        bool pending = journal?.GetValue("Pending") != null;
        var sharing = Sharing();
        var managed = Managed();
        var evidence = History(hostPid, token);
        CheckOne("forceGuest", policy.ForceGuest switch { 0 => true, 1 => false, _ => null },
            policy.LimitBlankPasswordUse is 0 or 1 && !pending && !backup && sharing.Idle && managed == false &&
            !evidence.Truncated && evidence.Reason != 516 ? "classic" : null);
        return new(checks, policy, sharing, evidence, backup, pending, managed, restoreTo);
    }

    internal static ConnectionEvidence Correlate(List<ConnectionEvent> rows, int livePid, bool manager, bool truncated = false)
    {
        if (truncated) return new(Truncated: true);
        var starts = rows.Where(r => r.Kind == "start").OrderByDescending(r => r.Time).ToArray();
        foreach (var start in starts)
        {
            if (start.Activity == Guid.Empty || start.Pid <= 0 || livePid > 0 && livePid != start.Pid) continue;
            bool local = rows.Any(r => r.Kind == "precheck" && r.Pid == start.Pid && r.Time <= start.Time && r.Time >= start.Time.AddSeconds(-20));
            if (!local && livePid != start.Pid) continue;
            DateTime end = starts.Where(r => r.Time > start.Time).Select(r => r.Time).Append(start.Time.AddSeconds(30)).Min();
            var window = rows.Where(r => r.Time >= start.Time && r.Time < end).OrderBy(r => r.Time).ToArray();
            var client = window.Where(r => r.Activity == start.Activity && r.Pid == start.Pid).ToArray();
            var accepts = window.Where(r => r.Kind == "accept").ToArray();
            var disc = client.LastOrDefault(r => r.Kind == "disconnect");
            if (accepts.Length > 1 || client.Any(r => r.Kind == "connected")) return new(Reason: disc?.Reason);
            var accept = accepts.FirstOrDefault();
            bool handshake = accept != null && accept.Activity != Guid.Empty &&
                window.Any(r => r.Kind == "handshake" && r.Activity == accept.Activity && r.Pid == accept.Pid && r.Time >= accept.Time);
            bool network = accept != null && window.Any(r => r.Kind == "network_unknown" &&
                r.Time >= accept.Time && r.Time < accept.Time.AddSeconds(2));
            bool late = window.Any(r => r.Kind == "listen" && r.Time < disc?.Time);
            bool timeout = client.Any(r => r.Kind == "tcp_timeout");
            bool ssl = client.Any(r => r.Kind == "ssl_failed");
            string diagnosis = disc?.Reason == 516
                ? timeout && late && accept == null && manager ? "listener_late_suspected" : "transport_failed"
                : network || handshake && ssl ? "authentication_failed" : "unclassified";
            return new(diagnosis, disc?.Reason, local, accept != null, late, timeout, ssl, handshake, network);
        }
        return new();
    }

    private static ConnectionEvidence History(int hostPid, CancellationToken token)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var rows = new List<ConnectionEvent>();
        int unavailable = 0;
        bool truncated = false, manager = false;
        foreach (var (channel, ids) in new (string, int[])[]
        {
            ("TerminalServices-RDPClient", [1024,1025,1026,226]),
            ("TerminalServices-RemoteConnectionManager", [258,261]),
            ("RemoteDesktopServices-RdpCoreTS", [139,226]), ("Security", [4624,4625])
        })
        {
            string path = channel == "Security" ? channel : $"Microsoft-Windows-{channel}/Operational";
            string filter = string.Join(" or ", ids.Select(id => $"EventID={id}"));
            int count = 0;
            try
            {
                using var log = new EventLogReader(new EventLogQuery(path, PathType.LogName,
                    $"*[System[({filter}) and TimeCreated[timediff(@SystemTime) <= 1800000]]]") { ReverseDirection = true });
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    using var e = log.ReadEvent();
                    if (e == null) break;
                    if (++count >= 4096) { truncated = true; break; }
                    var data = XElement.Parse(e.ToXml()).Elements().Where(x => x.Name.LocalName is "UserData" or "EventData")
                        .Descendants().Where(x => !x.HasElements).ToArray();
                    string? Field(string key) => data.FirstOrDefault(x => (string?)x.Attribute("Name") == key)?.Value;
                    var values = data.Select(x => x.Value).ToArray();
                    int pid = e.ProcessId ?? 0;
                    int? reason = null;
                    string? kind = e.Id switch
                    {
                        1024 when values.Contains("localhost", StringComparer.OrdinalIgnoreCase) => "start",
                        1025 => "connected", 1026 => "disconnect",
                        258 => "listen", 261 => "accept",
                        226 when values.Contains("TcpEventConnectionTimeout") => "tcp_timeout",
                        226 when values.Any(v => Regex.IsMatch(v, "^TsSslEvent.*Failed$")) => "ssl_failed",
                        139 or 226 when (e.Id == 139 || values.Contains("FEventHandshakeFailed")) &&
                            values.Any(v => v.ToLowerInvariant() is "0x8007052e" or "2147943726" or "-2147023570") => "handshake",
                        4624 when Field("LogonType") == "2" && Field("TargetUserSid") == identity.User?.Value &&
                            Field("ProcessName")?.EndsWith(@"\AlongDesk.exe", StringComparison.OrdinalIgnoreCase) == true &&
                            Field("ProcessId") is { } p && p.StartsWith("0x") && int.TryParse(p.AsSpan(2),
                                System.Globalization.NumberStyles.HexNumber, null, out pid) => "precheck",
                        4625 when string.Equals(Field("TargetDomainName"), Environment.MachineName, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(Field("TargetUserName"), Environment.UserName, StringComparison.OrdinalIgnoreCase) &&
                            Field("LogonType") == "3" && Field("AuthenticationPackageName") == "NTLM" &&
                            Field("Status")?.ToLowerInvariant() == "0xc000006d" && Field("SubStatus")?.ToLowerInvariant() == "0xc0000064" &&
                            Field("IpAddress") is "127.0.0.1" or "::1" or "-" or "" or null => "network_unknown",
                        _ => null
                    };
                    if (e.Id == 1026 && int.TryParse(Field("Value") ?? values.ElementAtOrDefault(1), out int code)) reason = code;
                    if (kind != null && e.TimeCreated is DateTime time) rows.Add(new(time, pid, e.ActivityId ?? Guid.Empty, kind, reason));
                }
                if (channel == "TerminalServices-RemoteConnectionManager") manager = true;
            }
            catch (Exception e) when (e is not OperationCanceledException) { unavailable++; }
        }
        return Correlate(rows, hostPid, manager, truncated) with { UnavailableChannels = unavailable };
    }
}
