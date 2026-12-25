using System.Text.Json;

namespace AlongDesk;

internal sealed partial class ConnectionDiagnosis(ConnectionReport baseline, DiagnosticFacts facts)
{
    private readonly HashSet<string> seen = [];
    private ConnectionReport report = baseline with
    {
        Route = facts.Route, Language = facts.Language, RuntimeAvailable = facts.Online,
        PasswordlessBackup = facts.SignInBackup, Observations = [], Issues = [], ConnectionFailure = null
    };
    private void Observe(string domain, string id, bool? passed) => report.Observations.Add(new(domain, id, passed));

    private void Issue(string code, string severity = "error", string confidence = "confirmed", string suffix = "")
    {
        if (!Catalog.TryGetValue(code, out var d) || !seen.Add(code)) return;
        var title = d.Domain switch
        {
            "preview" => ("画面预览", "Preview"), "audio" => ("音频", "Audio"), "display" => ("显示模式", "Display"),
            "startup" => ("启动项恢复", "Startup recovery"), "auth" => ("账户登录", "Sign-in"),
            "full" => ("Full 会话", "Full session"), _ => ("RDP 连接", "RDP connection")
        };
        report.Issues.Add(new(d.Domain, d.Component, code, severity, confidence,
            (facts.Language == "en" ? title.Item2 : title.Item1) + " · " + d.Component, Message(code, facts.Language) + suffix,
            ConnectionRemediation.For(d.Action, facts, report)));
    }

    internal ConnectionReport Build(bool runtimeOnly = false)
    {
        var s = facts.Runtime;
        bool full = facts.Route == "full";
        var auth = s.Field("auth") ?? default;
        if (facts.Current && s.Field("connectionFailure") is { } e && e.Text("route") == facts.Route &&
            e.Text("code") is string failure && Catalog.ContainsKey(failure))
        {
            var stage = DiagnosticLog.SafeStage(e.Text("stage"));
            report = report with { ConnectionFailure = new(facts.Route, stage, failure, e.Int("exitCode"),
                e.Int("win32Error"), e.Int("hResult"), e.Int("seatExitCode")) };
            Issue(failure);
            if (e.Int("exitCode") is >= 33 and <= 36 and var cleanup && e.Int("seatExitCode") is > 0 and var seat)
            {
                Issue(ConnectionFailure.Full(seat).Code);
                Issue(ConnectionFailure.Full(cleanup).Code);
            }
        }
        if (s.Flag("fullSignOutUncertain")) Issue("full_logoff_unconfirmed");
        if (s.Text("recoveryCode") is string recovery && Catalog.ContainsKey(recovery)) Issue(recovery);
        else if (s.Field("recoveryError") != null) Issue("recovery_required");

        bool? restricted = facts.Account is { IsInternetIdentity: true, PasswordlessBuildVersion: int version }
            ? version == 2 : auth.Bool("passwordlessRestricted") ?? (facts.Account == null ? null : false);
        Observe("auth", "signInAllowed", !restricted);
        if (restricted == true) Issue("auth_passwordless_restricted", "warning", "suspected");
        if (facts.SignInBackup == true) Issue("auth_passwordless_backup", "info");
        Observe("auth", "nonBlankCredential", !auth.Bool("blankPassword"));
        Observe("auth", "savedCredential", facts.Online ? auth.Bool("savedCredential") : facts.Account?.HasSavedCredential);
        if (full && auth.Flag("blankPassword")) Issue("full_password_required");

        if (runtimeOnly)
        {
            if (full && facts.Audio != null) Audio();
            if (facts.Current) Runtime(s, full);
            return report;
        }

        var startup = facts.Startup;
        Observe("startup", "approvalsRestored", startup == null ? null : startup.PendingCount == 0);
        if (startup?.Recoverable > 0) Issue("startup_orphaned");
        if (startup == null || startup.OwnerState is "unknown" or "mixed") Issue("startup_unverified", "warning", "unknown");
        if (startup?.OwnerState == "alive" || s.Flag("startupSettling")) Issue("startup_active", "info");

        if (full)
        {
            var inspection = facts.Full;
            Observe("full", "payloadPresent", inspection?.PayloadPresent);
            Observe("full", "systemExports", inspection?.Support switch { 0 => true, 30 or 31 => false, _ => null });
            Observe("full", "runDirectoryTrusted", inspection?.DirectoryTrusted);
            if (inspection?.DirectoryTrusted == null) Issue("full_run_unverified", "warning", "unknown");
            if (inspection?.Support == null && inspection?.PayloadPresent != false)
                Issue("full_probe_unavailable", "warning", "unknown");
            if (inspection?.PayloadPresent == false) Issue("full_payload_missing");
            if (inspection?.DirectoryTrusted == false) Issue("full_run_untrusted");
            if (inspection?.Support is int rc && rc != 0) Issue(ConnectionFailure.Full(rc, stage: "preflight").Code);
            Audio();
        }
        else Rdp();
        if (facts.Current) Runtime(s, full);
        return report;
    }

    private void Rdp()
    {
        bool transport = report.ConnectionFailure?.ExitCode == 516 || report.Evidence.Reason == 516;
        if (transport && report.Checks.Any(c => c.Action == "classic"))
            report = report with { Checks = report.Checks.Select(c => c.Action == "classic" ? c with { Action = null } : c).ToList() };
        foreach (var item in report.Checks.Where(i => i.Passed == false))
        {
            if (transport && item.Id == "forceGuest") continue;
            var code = item.Id switch
            {
                "TermService" => "rdp_term_service", "SessionEnv" => "rdp_session_env", "UmRdpService" => "rdp_redirector",
                "serviceDll" => "rdp_service_dll", "activeX" => "rdp_activex", "hosts" => "rdp_hosts",
                "childEnabled" => "rdp_child_disabled", "childPolicy" => "rdp_child_policy",
                "childConfiguration" => "rdp_child_configuration", "loopback" => "rdp_loopback",
                "forceGuest" => "rdp_guest_mapping", _ => null
            };
            if (code != null) Issue(code, item.Id is "forceGuest" or "childEnabled" ? "warning" : "error",
                item.Id == "forceGuest" ? "suspected" : "confirmed");
        }
        if (report.Pending) Issue("rdp_policy_pending", "warning");
        else if (report.Backup) Issue("rdp_policy_backup", "info");
        if (transport && report.Evidence.Diagnosis == "authentication_failed") return;
        if (!facts.Runtime.Flag("ready") && report.Evidence.Diagnosis is "transport_failed" or "authentication_failed" or "listener_late_suspected")
            Issue(report.Evidence.Diagnosis, "warning", "suspected");
    }

    private void Audio()
    {
        var a = facts.Audio;
        bool relay = facts.AudioMode == "relay";
        string level = relay ? "error" : "info";
        Observe("audio", "pluginReady", a?.Ready);
        Observe("audio", "legacyRemoved", !a?.LegacyInstalled);
        Observe("audio", "enhancementsEnabled", a?.EnhancementsEnabled);
        Observe("audio", "defaultMatches", a?.DefaultMatches);
        Observe("audio", "registered", a?.Registered);
        Observe("audio", "attached", a?.Attached);
        Observe("audio", "hashesMatch", a?.HashesMatch);
        if (a == null) { Issue("audio_unavailable", relay ? "warning" : "info", "unknown"); return; }
        if (a.LegacyInstalled) Issue("audio_legacy_installed", "warning");
        if (a.IssueCode != null) Issue(a.IssueCode, level);
        if (a.Busy && !(facts.Current && facts.Runtime.Text("appliedFullAudioMode") == "relay"))
        {
            Issue("audio_router_busy", "warning");
            return;
        }
        if (a.EnhancementsEnabled == false) Issue("audio_enhancements_disabled", level);
        if (a.IssueCode == null && !a.Installed && !a.LegacyInstalled && relay) Issue("audio_install_pending", "info");
        if (!a.Installed || a.IssueCode != null) return;
        if (a.DefaultMatches == false && !facts.Runtime.Flag("fullAudioRebindRequired")) Issue("audio_endpoint_changed", "warning");
        if (a.Registered == false) Issue("audio_registration_missing", level);
        if (a.Attached == false && a.DefaultMatches == true) Issue("audio_effect_detached", level);
        if (a.HashesMatch == false || !a.Ready && !a.LegacyInstalled && a.DefaultMatches == true &&
            a.Attached != false && a.Registered != false && a.EnhancementsEnabled != false)
            Issue("audio_installation_inconsistent", level);
    }

    private void Runtime(JsonElement s, bool full)
    {
        if (full)
        {
            if (s.Flag("fullAudioRebindRequired") || s.Field("fullAudioRouter")?.Flag("rebindRequired") == true)
                Issue("audio_rebind_required", "warning");
            if (s.Field("fullAudioRouter") is { } router)
            {
                Observe("audio", "receiverReady", router.Bool("receiverReady"));
                Observe("audio", "apoConnected", router.Bool("apoConnected"));
                if (router.Flag("muted")) Issue("audio_full_muted", "info");
                if (router.Bool("receiverReady") == false) Issue("audio_receiver_failed", "warning");
                if (router.Bool("apoConnected") == false) Issue("audio_router_unavailable", "warning");
            }
            if (s.Text("fullAudioStatus") is string status)
            {
                string? code = status switch
                {
                    "silent" => "audio_console_silent", "muted" => "audio_console_muted", "deferred" => "audio_recovery_deferred",
                    "unknown" => "audio_measurement_unknown", "approvalRequired" => "audio_approval_required", _ => null
                };
                Observe("audio", "lastExitOutput", status == "output" ? true : status == "silent" ? false : null);
                if (code != null) Issue(code, status == "silent" ? "warning" : "info");
            }
            if (s.Field("display") is { } d)
            {
                Observe("display", "modeMatched", d.Flag("pending") ? null : d.Bool("modeMatched"));
                if (d.Flag("pending")) Issue("display_pending", "info");
                else if (d.Bool("modeMatched") == false)
                    Issue("display_mode_unmatched", "warning", suffix:
                        $" {d.Int("width")}×{d.Int("height")} @ {d.Int("refreshHz")} Hz → {d.Int("actualWidth")}×{d.Int("actualHeight")} @ {d.Int("actualRefreshHz")} Hz");
            }
        }
        else
        {
            if (s.Flag("audioReconnectRequired")) Issue("rdp_audio_pending", "info");
            if (s.Field("frameBufferRedirection")?.Text("state") is "fallback" or "unavailable") Issue("rdp_framebuffer_fallback", "warning");
        }
        if (!s.Flag("ready") || !s.Flag("visible") || s.Field("preview") is not { } p || p.Flag("starting") || p.Field("benchmarkMode") != null) return;
        if (!full && p.Field("interval")?.Text("state") == "fallback") Issue("rdp_interval_fallback", "warning");
        Observe("preview", "gpuTransfer", p.Flag("gpuRequested") ? p.Text("path") == "gpu" && !p.Flag("cpuFallback") : null);
        if (p.Flag("cpuFallback")) Issue("preview_cpu_fallback", "warning");
        if (full && p.Text("path") == "none") Issue("preview_unavailable");
        if (!full && p.Flag("gpuRequested") && p.Text("path") == "rdp") Issue("preview_rdp_fallback", "warning");
        if (p.Text("fallback") is string reason) Issue(reason switch
        {
            "dxgi_no_output" => "preview_dxgi_no_output", "dxgi_rotation_unsupported" => "preview_rotation_unsupported",
            "dxgi_adapter_unavailable" => "preview_adapter_unavailable", "no_common_adapter" => "preview_no_common_adapter",
            "first_frame_timeout" => "preview_first_frame_timeout", "rdp_input_unavailable" or "input_failed" => "preview_input_failed",
            _ => "preview_device_failed"
        }, "warning");
    }
}
