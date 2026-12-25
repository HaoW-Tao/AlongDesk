using System.Text.Json;
using System.IO.Pipes;
using System.Text.RegularExpressions;
using AlongDesk;

internal static class DiagnosisSmoke
{
    private static void Require(bool ok, string msg) { if (!ok) throw new Exception(msg); }
    private static readonly Regex forbidden = new Regex("private\\$|S-1-|用户名|userName|machineName|path|password\"|pid\"|LEAK|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}", RegexOptions.IgnoreCase);
    private static JsonElement J(object o) => JsonSerializer.SerializeToElement(o, Protocol.Json);
    private static void Safe(ConnectionReport report)
    {
        var json = JsonSerializer.Serialize(report, Protocol.Json);
        var match = forbidden.Match(Regex.Unescape(json));
        Require(!match.Success, "unsafe " + match.Value);
        foreach (var i in report.Issues)
        {
            Require(i.Remediations.Length > 0 && i.Remediations.All(r => r.Impact.Length > 0 && (r.Kind == "manual" ||
              (r.Method != null && r.Params != null && J(r.Params).Bool("confirm") == false && r.RequiresConfirmation))), "contract " + i.Code);
        }
    }
    private static readonly ConnectionReport baseline = new ConnectionReport([], new(1, 1), new(null, 0, 0, 0, 0), new(), false, false, false);
    private const string stage = "LEAK";
    private static JsonElement Snapshot(string code) => J(new
    {
        sessionRoute = "full",
        attached = "LEAK",
        hostProcessId = 12,
        connected = true,
        ready = true,
        instanceId = Guid.NewGuid(),
        visible = true,
        startupSettling = false,
        auth = new { userName = "LEAK", blankPassword = false, savedCredential = true, passwordlessRestricted = true },
        preview = new { path = "gpu", gpuRequested = true, cpuFallback = true, fallback = "dxgi_no_output" },
        fullAudioRebindRequired = true,
        fullAudioRouter = new { receiverReady = true, apoConnected = false, muted = true },
        fullAudioStatus = "silent",
        recoveryError = "LEAK",
        recoveryCode = "startup_restore_failed",
        lastError = "LEAK",
        display = new { width = 2560, height = 1440, refreshHz = 144, actualWidth = 1920, actualHeight = 1080, actualRefreshHz = 60, modeMatched = false },
        connectionFailure = new { route = "full", stage, code, win32Error = 1327, exitCode = 32, path = "LEAK" }
    });
    internal static async Task RunAsync(string? preview)
    {
        Catalog();
        Native();
        await PipeAsync();
        await CommandsAsync();
        await ConfirmationsAsync();
        Scenarios(preview);
    }

    private static void Catalog()
    {
        Require(ConnectionDiagnosis.Codes.Count() >= 120, "missing codes");
        foreach (var language in new[] { "en", "zh-CN" })
            foreach (var code in ConnectionDiagnosis.Codes)
            {
                var f = new DiagnosticFacts("full", language, "relay", Snapshot(code), null, false, new(1, 1, "exited"), new(true, 0, true, true), null);
                var report = new ConnectionDiagnosis(baseline, f).Build();
                Require(report.ConnectionFailure?.Code == code && report.Issues.Any(i => i.Code == code), "code " + code);
                var issue = report.Issues.Single(i => i.Code == code);
                bool Localized(string value) => value.Length > 0 && (language == "en" ? value.All(c => c < '一') : value.Any(c => c >= '一' && c <= '龥'));
                Require(Localized(issue.Title) && Localized(issue.Cause) && issue.Remediations.All(r => Localized(r.Title) && r.Impact.All(Localized) && r.Scope.Length > 0 && r.Rollback.Length > 0), "translation " + code);
                Safe(report);
            }
        Console.WriteLine("PASS bilingual privacy & remediation " + ConnectionDiagnosis.Codes.Count() + " x 2");
    }

    private static void Native()
    {
        (int Exit, string Stage, string Code)[] matrix =
        [
            (30,"preflight","full_create_export_missing"), (31,"preflight","full_stop_export_missing"),
            (32,"sessionCreate","full_create_failed"), (33,"sessionCreate","full_identity_invalid"),
            (34,"sessionIdentity","full_identity_unconfirmed"), (35,"cleanup","full_cleanup_unverified"),
            (36,"logoff","full_logoff_timeout"), (38,"sessionCreate","full_console_changed"),
            (39,"broker","full_identity_exchange_failed"), (40,"broker","full_service_dispatch_failed"),
            (41,"broker","full_service_context_invalid"), (43,"broker","full_broker_log_failed"),
            (44,"broker","full_console_unverified"), (46,"broker","full_service_arguments_invalid"),
            (60,"preflight","full_console_required"), (61,"prepareLogin","full_login_prepare_failed"),
            (62,"prepareLogin","full_login_channel_failed"), (63,"prepareLogin","full_account_identity_failed"),
            (66,"prepareLogin","full_login_pack_failed"), (69,"serviceCreate","full_service_create_failed"),
            (70,"staging","full_run_untrusted"), (71,"preflight","full_payload_incompatible"),
            (91,"seatLaunch","full_worker_descriptor_invalid"), (92,"seatLaunch","full_seat_token_failed"),
            (93,"seatLaunch","full_seat_environment_failed"), (94,"seatLaunch","full_seat_launch_failed"),
            (95,"seatLaunch","full_seat_process_failed"), (96,"seatLaunch","full_seat_identity_unverified"),
            (116,"serviceStart","full_service_start_failed"), (117,"serviceStatus","full_service_status_failed"),
            (118,"serviceStatus","full_service_failed"), (119,"cleanup","full_service_cleanup_failed"),
            (130,"broker","full_broker_initialize_failed"), (131,"display","full_display_unavailable"),
            (132,"display","full_display_context_invalid"), (133,"display","full_display_request_invalid"),
            (142,"seatHandshake","full_seat_peer_invalid"), (143,"seat","full_seat_protocol_invalid"),
            (0,"seatHandshake","full_handshake_failed"), (-1,"seatHandshake","full_handshake_failed")
        ];
        foreach (var (exit, where, expected) in matrix)
        {
            var failure = ConnectionFailure.Full(exit, 5);
            Require(failure.Code == expected && failure.Stage == where && failure.Win32Error == 5 &&
                DiagnosticLog.SafeStage(where) == where, $"mapping {exit}");
        }
        foreach (var (n, c) in new[] { (1315, "auth_account_name_invalid"), (1326, "credential_rejected"), (1327, "auth_account_restricted") }) Require(ConnectionFailure.Full(32, n).Code == c, c);
        foreach (var (s, c) in new[] { ("comInitialize", "full_com_initialize_failed"), ("audioDescriptor", "audio_descriptor_invalid"), ("audioReceiver", "audio_receiver_failed") }) Require(ConnectionFailure.Full(130, stage: s).Code == c, c);
        Require(ConnectionFailure.Full(70, stage: "preflight").Code == "full_payload_load_failed" &&
         ConnectionFailure.Full(70).Code == "full_run_untrusted" && ConnectionFailure.Full(130).Code == "full_broker_initialize_failed" &&
         ConnectionFailure.Full(60, stage: "prepareLogin").Code == "full_login_input_invalid" &&
         ConnectionFailure.Full(999).Code == "full_unknown_failure", "stage-sensitive mapping");
        foreach (int reason in new[] { 1315, 1326, 1327 })
            Require(new BrokerResult(false, 0, 0, reason, false, 32).CredentialRejected == (reason == 1326), "credential rejection " + reason);
        for (int exit = 33; exit <= 36; exit++)
        {
            var primary = ConnectionFailure.Full(exit, seat: 143);
            Require(primary.SeatExitCode == 143 && primary.ExitCode == exit && primary.Code == "full_seat_protocol_invalid", "first failure " + exit);
        }
        Console.WriteLine("PASS native mapping");
    }

    private static async Task PipeAsync()
    {
        var session = (uint)Random.Shared.Next(10000000, 200000000);
        async Task Serve(bool fault)
        {
            using var pipe = new NamedPipeServerStream(Protocol.PipeName(session), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var cts = new CancellationTokenSource(4000);
            await pipe.WaitForConnectionAsync(cts.Token);
            using var reader = new StreamReader(pipe);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            using var doc = JsonDocument.Parse((await reader.ReadLineAsync(cts.Token))!);
            var request = doc.RootElement;
            Require(request.Text("method") == "session.status", "unexpected RPC");
            var id = request.Text("id")!;
            var res = fault ? Protocol.Failure(id, ConnectionFailure.Full(32, 1315).Error("full_login_failed", "en"))
                : new ApiResponse(id, true, Snapshot("auth_account_restricted"), null);
            await writer.WriteLineAsync(JsonSerializer.Serialize(res, Protocol.Json));
        }
        var mock = Serve(false);
        var fused = await ConnectionDiagnostics.CheckAsync(J(new { }), session, default);
        await mock;
        Safe(fused);
        Require(fused.RuntimeAvailable && fused.Route == "full", "runtime");
        foreach (var id in new[] { "auth_account_restricted", "preview_cpu_fallback", "preview_dxgi_no_output", "display_mode_unmatched", "audio_rebind_required", "startup_restore_failed", "audio_full_muted", "audio_router_unavailable" })
            Require(fused.Issues.Any(i => i.Code == id), id);
        mock = Serve(true);
        try { await new PipeClient(session).CallAsync("session.status", new { }, default); throw new Exception(); }
        catch (ApiException e) { Require(e.DiagnosticCode == "auth_account_name_invalid" && e.DiagnosticStage == "sessionCreate", "pipe error"); }
        await mock;
        Console.WriteLine("PASS real pipe runtime fusion + diagnostic errors");
    }

    private static void Scenarios(string? preview)
    {
        Require(ProcessIdentity.Current().State() == "alive", "current owner");
        Require(new ProcessIdentity(-1, 1, 1).State() == "unknown", "invalid owner");
        Require((ProcessIdentity.Current() with { StartedAt = 1 }).State() == "exited", "reused id");

        var busy = new AudioPluginStatus(true, true, true, true, true, 1, false) { Attached = true, Registered = true, HashesMatch = true };
        var status = J(new
        {
            sessionRoute = "full", appliedFullAudioMode = "relay", fullSessionActive = true, ready = true, visible = true,
            fullAudioRouter = new { receiverReady = true, apoConnected = true, muted = false },
            display = new { pending = true, modeMatched = false }, preview = new { path = "gpu", gpuRequested = true }
        });
        var clean = new DiagnosticFacts("full", "en", "relay", status, null, false, new(0, 0, "none"), new(true, 0, true, true), busy);
        var one = new ConnectionDiagnosis(baseline, clean).Build();
        Require(one.Issues.Select(i => i.Code).SequenceEqual(["display_pending"]), "busy router or pending mode misclassified");
        var idle = J(new
        {
            sessionRoute = "full", ready = false, state = "error", connected = false, hostDesktopInteractive = true,
            auth = new { blankPassword = false, savedCredential = true },
            connectionFailure = new { route = "full", stage = "audioReceiver", exitCode = 130, code = "audio_receiver_failed" }
        });
        var facts = clean with
        {
            Runtime = idle, Startup = new(1, 1, "exited"),
            Audio = busy with { Busy = false, Ready = false, Legacy = true, Registered = false, Attached = false, HashesMatch = false }
        };
        var fix = new ConnectionDiagnosis(baseline, facts).Build();
        Safe(fix);
        foreach (var id in new[] { "startupRestore", "retryNative", "resetAudioPlugin", "uninstallAudioPlugin" })
            Require(fix.Issues.SelectMany(i => i.Remediations).Any(x => x.Id == id && x.Available), "absent " + id);
        var latest = new ConnectionDiagnosis(baseline, facts with { Runtime = Snapshot("auth_account_name_invalid"), SignInBackup = true }).Build();
        Require(latest.Issues.SelectMany(i => i.Remediations).Any(r => r.Method == "diagnostic.restore" && J(r.Params!).Text("action") == "passwordless"), "restore availability");
        Require(latest.Issues.SelectMany(i => i.Remediations).Where(r => r.Id == "retryRdp" || r.Id == "retryNative").All(r => !r.Available), "guard active");
        var rdp = J(new
        {
            sessionRoute = "rdp", state = "error", hostDesktopInteractive = true, connected = false, ready = false,
            childSessionId = (uint?)null, startupSettling = false, recoveryError = (string?)null,
            auth = new { accountKind = "microsoft", blankPassword = false, passwordlessRestricted = true, savedCredential = true }
        });
        var cls = new ConnectionDiagnosis(baseline with
        {
            Checks = [new("forceGuest", false, "classic"), new("TermService", false, "TermService")]
        }, facts with { Runtime = rdp, Route = "rdp" }).Build();
        Require(cls.Issues.First(i => i.Code == "rdp_guest_mapping").Remediations.All(r => !r.Available), "classic must be blocked");
        Require(cls.Issues.First(i => i.Code == "auth_passwordless_restricted").Remediations.Length == 2, "signin options");
        Safe(cls);
        Console.WriteLine("PASS lifecycle, cleanup, active router, pending display, startup, policy & workaround gates");
        foreach (var owner in new[] { ProcessIdentity.Current(), new ProcessIdentity(0, 0, 0) })
        {
            var record = JsonSerializer.Serialize(new
            {
                Disabled = new byte[] { 3, 1, 2 },
                Process = owner,
                Entries = new[] { new StartupSuppression.Entry(false, "Run", "a", null) }
            });
            Require(!StartupSuppression.RestoreRecord(record, (_, _) => throw new Exception("owner still active or unknown")), "journal preserved");
        }
        var offline = clean with { Runtime = default, Account = new("LEAK", "LEAK", "LEAK", "LEAK", false, null, null, false, 0, 1, true) };
        var stored = new ConnectionDiagnosis(baseline, offline).Build();
        Require(stored.Observations.Single(o => o.Id == "savedCredential").Passed == true, "offline credential state");
        Safe(stored);
        var inactive = new ConnectionDiagnosis(baseline, clean with
        {
            Audio = new(false, false, false, null, true, null, false),
            AudioMode = "native",
            Runtime = J(new { sessionRoute = "full", ready = true, visible = false, preview = new { path = "none" } })
        }).Build();
        Require(inactive.Issues.Count == 0, "hidden native false positive");
        var muted = new ConnectionDiagnosis(baseline, clean with
        {
            Runtime = J(new
            {
                sessionRoute = "full",
                appliedFullAudioMode = "relay",
                ready = true,
                visible = true,
                display = new { modeMatched = true, actualRefreshHz = 144 },
                fullAudioRouter = new { muted = true },
                preview = new { path = "gpu", gpuRequested = true, cpuFallback = true }
            })
        }).Build();
        Require(muted.Issues.Single(i => i.Code == "audio_full_muted").Severity == "info" &&
         muted.Issues.Single(i => i.Code == "preview_cpu_fallback") is { Severity: "warning" } cpu && cpu.Cause.Contains("34 ms") &&
         cpu.Cause.Contains("30 FPS") && muted.Issues.Count == 2, "mute + transfer limit independent of display Hz");
        var degraded = new ConnectionDiagnosis(baseline, clean with
        {
            Route = "rdp", Runtime = J(new
            {
                sessionRoute = "rdp", ready = true, visible = true,
                frameBufferRedirection = new { state = "fallback" },
                preview = new { path = "rdp", gpuRequested = true, interval = new { state = "fallback" } }
            })
        }).Build(runtimeOnly: true);
        Require(degraded.Issues.All(i => i.Severity == "warning") && degraded.Issues.Select(i => i.Code).ToHashSet()
            .SetEquals(["rdp_framebuffer_fallback", "rdp_interval_fallback", "preview_rdp_fallback"]), "RDP runtime badge");

        foreach (bool online in new[] { true, false })
        {
            var cold = new ConnectionDiagnosis(baseline with
            {
                Checks = [new("forceGuest", false, "classic")], Evidence = new("authentication_failed", online ? null : 516)
            }, clean with
            {
                Route = "rdp", Runtime = online ? J(new
                {
                    sessionRoute = "rdp",
                    connectionFailure = new { route = "rdp", code = "transport_failed", exitCode = 516, stage = "disconnected" }
                }) : default
            }).Build();
            Require(!cold.Checks.Any(c => c.Action == "classic"), "516 legacy check action");
            Require(!cold.Issues.SelectMany(i => i.Remediations).Any(r => r.Id is "credential" or "classic"),
                "516 must not suggest credentials or Classic");
        }
        var first = clean with
        {
            Audio = null,
            Runtime = J(new
            {
                sessionRoute = "full",
                state = "error",
                hostDesktopInteractive = true,
                auth = new { blankPassword = false, savedCredential = false },
                connectionFailure = new { route = "full", code = "audio_receiver_failed", stage = "audioReceiver", exitCode = 130 }
            })
        };
        foreach (bool interactive in new[] { true, false })
        {
            var report = new ConnectionDiagnosis(baseline, first with { Interactive = interactive }).Build(true);
            var retries = report.Issues.SelectMany(i => i.Remediations).Where(r => r.Kind == "workaround").ToArray();
            Require(retries.Length == 2 && retries.All(r => interactive ? r.Available : r.BlockedReason == "credential_required"), "first login retry " + interactive);
        }
        UserInterface(first, preview);
        Console.WriteLine("PASS RDP fallback badges, 516, offline credentials and bilingual offscreen diagnostics UI");
    }

    private static async Task CommandsAsync()
    {
        var ticket = Guid.NewGuid();
        using var stream = new MemoryStream();
        stream.Write(FullTransport.Frame(SeatCommand.Benchmark, 1, ticket));
        stream.Write(FullTransport.Packet((int)SeatCommand.Stop, 0, 0));
        stream.Position = 0;
        var inputs = new SeatInputs(_ => throw new Exception("unexpected input"), 800, 600);
        var calls = new List<(SeatCommand, Guid)>();
        int exit = await FullSeat.DispatchAsync(stream, 1, inputs, _ => throw new Exception("unexpected receipt"), (kind, id) => calls.Add((kind, id)));
        Require(exit == 0 && calls.SequenceEqual([(SeatCommand.Benchmark, ticket)]), "benchmark dispatched and Seat still reads Stop");
    }

    private static async Task ConfirmationsAsync()
    {
        foreach (string method in new[] { "diagnostic.repair", "diagnostic.restore" })
            foreach (string action in method == "diagnostic.restore" ? new[] { "passwordless" } : ["passwordless", "retryNative", "retryRdp", "startupRestore"])
                foreach (var p in new[] { J(new { action }), J(new { action, confirm = false }) })
                {
                    try { await ConnectionRepair.RunAsync(method, p, 1, default); throw new Exception("confirmation bypass " + action); }
                    catch (ApiException e) when (e.Code == "confirmation_required") { }
                }
        foreach (string method in new[] { "audioPlugin.reset", "audioPlugin.uninstall" })
            foreach (var p in new[] { J(new { verify = true }), J(new { verify = true, confirm = false }) })
            {
                try { DesktopAudioInstaller.Command(method, p); throw new Exception("audio gate"); }
                catch (ApiException e) when (e.Code == "confirmation_required") { }
            }
        foreach (var method in new[] { "diagnostic.repair", "diagnostic.restore" })
        {
            try { await ConnectionRepair.RunAsync(method, J(new { action = "other", confirm = true }), 1, default); throw new Exception("unknown action"); }
            catch (ApiException e) when (e.Code == "invalid_request") { }
        }
        Require(ConnectionRepair.ParseAction("diagnostic.restore", J(new { confirm = true })).Action == "restore" &&
        ConnectionRepair.ParseAction("diagnostic.restore", J(new { confirm = true, action = "passwordless" })).Action == "restoreSignIn", "separate restore targets");
        Require(!J(Protocol.Failure("x", new ApiException("busy", "busy"))).GetProperty("error").TryGetProperty("diagnosticCode", out _), "legacy optional fields");
    }

    private sealed class Offscreen : Form
    {
        protected override bool ShowWithoutActivation => true;
    }
    private static void UserInterface(DiagnosticFacts facts, string? preview)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var language = UiText.Language;
            try
            {
                foreach (var lang in new[] { "zh-CN", "en" })
                {
                    UiText.Language = lang;
                    using var form = new Offscreen { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-10000, -10000) };
                    form.ClientSize = form.LogicalToDeviceUnits(new Size(1280, 800));
                    var view = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
                    var gpu = new Panel { Dock = DockStyle.Fill };
                    view.Controls.Add(gpu);
                    var center = new DiagnosticCenter(() => { }, () => { }, () => { });
                    form.Controls.AddRange([view, center]);
                    var report = new ConnectionDiagnosis(baseline, facts with { Language = lang, Interactive = true }).Build(true);
                    center.Render(report, lang == "en" ? "Disconnected" : "未连接", _ => throw new Exception("unexpected execution"));
                    center.Arrange(false);
                    form.Show();
                    form.PerformLayout();
                    gpu.BringToFront();
                    Require(center.Bounds == form.ClientRectangle && form.Controls.GetChildIndex(center) == 0, "failure overlay");
                    center.Arrange(true);
                    form.PerformLayout();
                    Require(view.Right == center.Left && view.Width > 0 && center.Width > 350, "ready sidebar");
                    var list = center.Controls.OfType<FlowLayoutPanel>().Single(c => c.AutoScroll);
                    var card = list.Controls.OfType<DiagnosticCard>().Single();
                    Require(card.Controls.OfType<Button>().Count(b => b.Enabled) >= 3 && card.Controls.OfType<Label>().Any(l => l.Text.Contains(lang == "en" ? "Impact" : "影响")), "localized card and interactive actions");
                    RepairConfirmation Confirm(string id) => new(report.Issues.Single().Remediations.Single(r => r.Id == id), null, false);
                    using var dialog = Confirm("retryNative");
                    using var rdp = Confirm("retryRdp");
                    foreach (var confirmation in new[] { dialog, rdp })
                    {
                        var option = confirmation.Controls.OfType<DiagnosticColumn>().Single().Controls.OfType<CheckBox>().Single();
                        Require(!confirmation.Selected && confirmation.CancelButton == confirmation.AcceptButton &&
                            confirmation.ActiveControl == confirmation.CancelButton, "confirmation defaults");
                        Require(option.Text.Contains(confirmation == rdp ? "RDP" : "Full"), "correct preference");
                        option.Checked = true;
                        Require(confirmation.Selected, "save on success opt-in");
                        option.Checked = false;
                    }
                    if (preview != null)
                    {
                        Directory.CreateDirectory(preview);
                        using var image = new Bitmap(center.Width, center.Height);
                        center.DrawToBitmap(image, center.ClientRectangle);
                        image.Save(Path.Combine(preview, "diagnostics-" + lang + ".png"));
                        var content = dialog.Controls.OfType<DiagnosticColumn>().Single();
                        using var host = new Offscreen
                        {
                            ClientSize = content.PreferredSize,
                            ShowInTaskbar = false,
                            StartPosition = FormStartPosition.Manual,
                            Location = form.Location
                        };
                        host.Controls.Add(content);
                        host.Show();
                        using var confirmation = new Bitmap(content.Width, content.Height);
                        content.DrawToBitmap(confirmation, content.ClientRectangle);
                        confirmation.Save(Path.Combine(preview, "confirm-" + lang + ".png"));
                    }
                    var info = list.Controls.OfType<DiagnosticColumn>().Single(c => c is not DiagnosticCard);
                    var toggle = list.Controls.OfType<Button>().Single();
                    Require(!info.Visible, "info initially folded");
                    toggle.PerformClick();
                    Require(info.Visible, "expand references");
                    center.Feedback("repair", true);
                    Require(!list.Enabled, "repair gate");
                    center.Feedback("done");
                    Require(list.Enabled, "repair completed");
                    form.ClientSize = new Size(640, 680);
                    center.Arrange(true);
                    form.PerformLayout();
                    Require(center.Bounds == form.ClientRectangle && form.Controls.GetChildIndex(center) == 0, "compact full width");
                }
            }
            catch (Exception e) { failure = e; }
            finally { UiText.Language = language; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw failure;
    }
}
