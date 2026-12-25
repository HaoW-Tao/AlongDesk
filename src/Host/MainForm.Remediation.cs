using System.Diagnostics;
using System.Text.Json;
using static AlongDesk.UiText;

namespace AlongDesk;

internal sealed partial class MainForm
{
    private void OpenSystemSettings(string uri)
    {
        string? path = uri switch
        {
            "ms-settings:sound" => Choose("系统 → 声音", "System → Sound"),
            "ms-settings:signinoptions" => Choose("账户 → 登录选项", "Accounts → Sign-in options"),
            "ms-settings:startupapps" => Choose("应用 → 启动", "Apps → Startup"),
            _ => null
        };
        if (path == null) return;
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { _diagnosticPanel?.Feedback(Choose("请手动打开 Windows 设置 → ", "Open Windows Settings → ") + path); }
    }

    private async Task RunRemediationAsync(Remediation action)
    {
        if (_repairing || !action.Available || _diagnosticPanel is not { } panel) return;
        if (action.SettingsUri != null) { OpenSystemSettings(action.SettingsUri); return; }
        if (action.Id is "reconnect" or "credential" && (IsConnected() || _ready))
        {
            panel.Feedback(Choose("请先保存工作并断开桌面，再重新连接。", "Save your work and disconnect before reconnecting."));
            return;
        }

        _repairing = true;
        _diagnosticRead?.Cancel();
        var stamp = DiagnosticStamp;
        _receipt = "";
        panel.Feedback(Choose("正在核对操作条件…", "Checking prerequisites…"), true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(195));
        try
        {
            bool classic = action.Id == "classic";
            bool retry = action.Id is "retryNative" or "retryRdp";
            bool reconnect = !_ready && !IsConnected() && !retry && !classic &&
                (action.Method == "diagnostic.repair" && action.Id != "startupRestore" || action.Method == "audioPlugin.reset");
            ConnectionReport? policy = null;
            if (classic || action.Id == "restore")
            {
                policy = await Task.Run(() => ConnectionDiagnostics.Check(Environment.ProcessId, limit.Token));
                if (!policy.Sharing.Idle || policy.Managed != false || policy.Pending ||
                    (classic ? !policy.Checks.Any(c => c.Action == "classic") || _connectionFailure?.ExitCode == 516 : policy.RestoreTo == null))
                    throw new ApiException("repair_unavailable", "Policy state changed.");
            }
            if (panel != _diagnosticPanel || stamp != DiagnosticStamp || !Visible) return;
            using var dialog = new RepairConfirmation(action, policy, reconnect);
            if (dialog.ShowDialog(this) != DialogResult.OK || stamp != DiagnosticStamp || panel != _diagnosticPanel) return;
            limit.CancelAfter(TimeSpan.FromSeconds(195));
            panel.Feedback(Choose("正在执行并复查…", "Applying and verifying…"), true);
            var parameters = JsonSerializer.SerializeToElement(action.Params, Protocol.Json);
            PromptedCredential? credential = null;
            // Ask before selecting another route so Cancel preserves the failed attempt and its repair options.
            bool firstTrial = (classic || retry) && !_account.HasSavedCredential && !_account.IsBlankPassword;
            if (action.Id == "credential" || firstTrial)
            {
                _promptingCredential = true;
                try { credential = SessionAuth.PromptPassword(this, _account); }
                finally { _promptingCredential = false; }
                if (credential == null || stamp != DiagnosticStamp) return;
            }
            int trialCycle = -1;
            Task<JsonElement> Trial(CancellationToken ct) => InvokeAsync<JsonElement>(async cancellation =>
            {
                cancellation.ThrowIfCancellationRequested();
                if (stamp != DiagnosticStamp || _ready || !Visible) throw new OperationCanceledException();
                var before = _connectionStartedAt;
                bool native = action.Id == "retryNative";
                await ConnectAsync(JsonSerializer.SerializeToElement(new
                {
                    route = native ? "full" : "rdp", fullAudioMode = native ? "native" : null,
                    password = credential?.Password, remember = !classic && credential?.Remember == true,
                    prompt = !classic, expectedInstance = _instanceId
                }));
                if (_connectionStartedAt == before) throw new OperationCanceledException();
                trialCycle = _connectCycle;
                return JsonSerializer.SerializeToElement(Status(), Protocol.Json);
            }, ct);

            string verified = Choose("已修复并验证。", "Repaired and verified.");
            string pending = Choose("仍待处理，请核对复查结果。", "Still unresolved. Review the checks.");
            switch (action.Method)
            {
                case "viewer.benchmark":
                    CloseDiagnostics();
                    await CompareFromToolbarAsync();
                    if (Visible && _ready) OpenDiagnostics();
                    return;
                case "display.set":
                    await SetDisplayAsync(parameters);
                    _receipt = _pendingFullDisplay || _full.Current == null ? Choose("已设置，下次连接生效。", "Requested for the next connection.") :
                        _full.Display.Matches(_width, _height, _settings.FullRefreshHz) ? verified : pending;
                    break;
                case "audioPlugin.reset": case "audioPlugin.uninstall":
                    var result = await Task.Run(() => DesktopAudioInstaller.Command(action.Method,
                        JsonSerializer.SerializeToElement(new { confirm = true, verify = true })));
                    if (!JsonSerializer.SerializeToElement(result, Protocol.Json).Flag("verified")) { _receipt = pending; return; }
                    _receipt = verified;
                    break;
                case "diagnostic.repair": case "diagnostic.restore":
                    var receipt = await Task.Run(() => ConnectionRepair.ApplyAsync(action.Id, parameters.Text("mode"),
                        _parentSessionId, limit.Token, classic || retry ? Trial : null));
                    if (receipt is ConnectionRepair.TrialResult trial)
                    {
                        _receipt = trial.Permanent ? verified : trial.Connected
                            ? Choose("试连成功，已回滚临时策略。", "Trial succeeded. Temporary changes rolled back.")
                            : Choose("试连未成功，已回滚。", "Trial failed. Changes rolled back.");
                        if (credential is { Remember: true } && trial.Connected && trialCycle == _connectCycle && _ready && !_systemCredentialPromptSeen)
                        {
                            SessionAuth.SavePassword(_account.UserSid, _account.WindowsUserName, credential.Password);
                            _account = _account with { HasSavedCredential = true };
                            AddEvent("auth.saved", new { });
                        }
                    }
                    else if (retry)
                    {
                        if (trialCycle != _connectCycle || !_ready) throw SessionCoordinator.Changed();
                        _receipt = Choose("已采用回退方案，连接已就绪。", "Connected using the workaround.");
                        if (dialog.Selected)
                        {
                            SaveRetryPreference(action.Id);
                            _receipt += Choose(" 已保存默认设置。", " Default saved.");
                        }
                    }
                    else
                    {
                        if (!JsonSerializer.SerializeToElement(receipt, Protocol.Json).Flag("verified")) { _receipt = pending; return; }
                        _receipt = verified;
                        if (action.Id is "passwordless" or "restoreSignIn")
                            _account = _account with { PasswordlessBuildVersion = SessionAuth.InspectSignInPolicy().PasswordlessBuildVersion };
                    }
                    break;
                default:
                    if (action.Id == "recover") { await RecoverStartupAsync(); _receipt = verified; }
                    else if (action.Id is "credential" or "reconnect")
                    {
                        await ConnectAsync(credential == null ? null : JsonSerializer.SerializeToElement(new
                            { password = credential.Password, remember = credential.Remember }));
                        _receipt = _ready ? verified : Choose("请查看当前连接状态。", "Check the current connection state.");
                    }
                    break;
            }
            if (reconnect && dialog.Selected && stamp == DiagnosticStamp && Visible)
            {
                await ConnectAsync();
                if (_connectionFailure != null) _receipt = Choose("组件已修复，重连仍待处理。", "Component repaired. Reconnection needs attention.");
            }
        }
        catch (OperationCanceledException)
        {
            _receipt = limit.IsCancellationRequested ? Choose("等待超时，请复查当前状态。", "Timed out. Check the current state.") :
                Choose("操作已取消。", "Action cancelled.");
        }
        catch (Exception ex)
        {
            _receipt += Choose(" 操作未完成，请复查。", " Action incomplete. Review the checks.") + $" ({Protocol.ErrorCode(ex)})";
        }
        finally
        {
            _repairing = false;
            _lastIndicators = null;
            if (!_exiting && !IsDisposed && _diagnosticPanel != null) await ScanDiagnosticsAsync();
        }
    }

    private void SaveRetryPreference(string id)
    {
        HostSettings Patch(HostSettings s) => id == "retryNative" ? s with { FullAudioMode = "native" } : s with { SessionRoute = "rdp" };
        // Keep launch-time overrides out of the settings file.
        if (!_previewTest) Patch(HostSettings.Load(HostSettings.FilePath)).Save(HostSettings.FilePath);
        _settings = Patch(_settings);
        AddEvent("settings.changed", new { settings = _settings, startupPolicyAppliesTo = "next_new_session" });
    }
}
