using System.Text.Json;
using static AlongDesk.ConnectionText;

namespace AlongDesk;

internal sealed partial class MainForm
{
    private readonly ToolStripButton _diagnose = new();
    private readonly ToolStripMenuItem _trayDiagnose = new();
    private FlowLayoutPanel? _diagnosticPanel;
    private CancellationTokenSource? _diagnosticRead;
    private bool _repairing;

    private void InstallDiagnostics(ContextMenuStrip menu)
    {
        _toolbar.Items.Insert(1, _diagnose);
        menu.Items.Insert(4, _trayDiagnose);
        _diagnose.Click += async (_, _) => await ShowDiagnosticsAsync();
        _trayDiagnose.Click += async (_, _) => { ShowViewer(); await ShowDiagnosticsAsync(); };
    }

    private void UpdateDiagnosticLanguage()
    {
        _diagnose.Text = _trayDiagnose.Text = UiText.Choose("诊断与修复…", "Diagnose and repair…");
        if (_diagnosticPanel != null) _ = ShowDiagnosticsAsync();
    }

    private void CloseDiagnostics()
    {
        _diagnosticRead?.Cancel();
        _diagnosticRead?.Dispose();
        _diagnosticRead = null;
        _diagnosticPanel?.Dispose();
        _diagnosticPanel = null;
    }

    private async Task ShowDiagnosticsAsync(string? stage = null, int reason = 0)
    {
        if (_exiting || IsDisposed) return;
        CloseDiagnostics();
        int cycle = _connectCycle;
        var read = _diagnosticRead = new();
        var token = read.Token;
        var panel = _diagnosticPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, WrapContents = false, FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(18), BackColor = SystemColors.Window, ForeColor = SystemColors.WindowText
        };
        _viewport.Controls.Add(panel);
        panel.BringToFront();
        bool Current() => !_exiting && _diagnosticPanel == panel && cycle == _connectCycle;
        Label Line(string message)
        {
            var label = new Label { Text = message, AutoSize = true, MaximumSize = new Size(Math.Max(300, panel.Width - 70), 0),
                Margin = new Padding(4), UseMnemonic = false };
            panel.Controls.Add(label);
            return label;
        }
        Button AddButton(string text)
        {
            var button = new Button { Text = text, AutoSize = true, Padding = new Padding(6, 2, 6, 2) };
            panel.Controls.Add(button);
            return button;
        }

        Line(stage == null ? _lastError ?? _diagnose.Text ?? "" : FailureText(stage, reason));
        AddButton(UiText.Choose("关闭诊断", "Close diagnostics")).Click += (_, _) => CloseDiagnostics();
        if (!_ready) AddButton(UiText.Choose("重新连接", "Reconnect")).Click += async (_, _) => await UiActionAsync(ConnectAsync);
        var progress = Line(UiText.Choose("正在检查本机…", "Checking this PC…"));
        ConnectionReport report;
        try { report = await Task.Run(() => ConnectionDiagnostics.Check(Environment.ProcessId, token), token); }
        catch (Exception)
        {
            if (Current()) progress.Text = UiText.Choose("检查未完成，可重新打开诊断。", "Check incomplete. Reopen diagnostics to retry.");
            return;
        }
        if (!Current()) return;
        var e = report.Evidence;
        progress.Text = e.Diagnosis switch
        {
            "listener_late_suspected" => UiText.Choose("侦听器可能启动较晚，请重试连接。", "Listener may have started late. Retry the connection."),
            "authentication_failed" => UiText.Choose("侦听器已接收连接，身份验证失败。", "Listener accepted the connection. Authentication failed."),
            "transport_failed" => UiText.Choose("传输失败。516 不能证明密码错误。", "Transport failed. 516 does not establish a bad password."),
            _ => UiText.Choose("没有足够的关联事件确定原因。", "Insufficient matching events to determine a cause.")
        };
        foreach (var item in report.Checks.OrderBy(c => c.Passed == true))
            Line((item.Passed switch { true => UiText.Choose("通过", "Pass"), false => UiText.Choose("异常", "Review"),
                _ => UiText.Choose("未知", "Unknown") }) + "   " + CheckName(item.Id));

        Line($"ForceGuest = {report.Policy.ForceGuest?.ToString() ?? "?"}    LimitBlankPasswordUse = {report.Policy.LimitBlankPasswordUse?.ToString() ?? "?"}");
        var impact = report.Sharing;
        var summary = Sharing(impact);
        Line(summary);
        if (!impact.Idle || report.Managed != false)
            Line(UiText.Choose("共享正在使用、策略受管或状态未知，暂不修改登录策略。", "SMB is active, policy is managed or status is unknown. Policy changes are unavailable."));
        if (report.Pending) Line(UiText.Choose("存在待恢复或执行中的策略事务。", "Policy recovery or a trial is pending."));
        if (_ready || _state is "connecting" or "initializing") return;
        var retest = new CheckBox { AutoSize = true, Text = UiText.Choose("修复组件后自动重连", "Reconnect after component repair") };
        panel.Controls.Add(retest);
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 310 };
        mode.Items.AddRange([UiText.Choose("永久修改（仅复测成功后保留）", "Permanent (only after verified success)"),
            UiText.Choose("临时修改（复测后还原）", "Temporary (restore after retest)")]);
        mode.SelectedIndex = 0;
        var actions = report.Checks.Select(c => c.Action).OfType<string>().ToList();
        if ((report.Backup || report.Pending) && impact.Idle && report.Managed == false) actions.Add("restore");
        string warning = UiText.Choose("经典模式将要求共享访问者使用本地账户凭据，原来宾访问可能中断。还原会恢复原共享和空密码策略。",
            "Classic mode requires local credentials for shares. Guest access may stop. Restore reinstates the original sharing and blank-password policies.");
        foreach (string action in actions)
        {
            if (action == "classic")
            {
                if (reason == 516 || e.Reason == 516) continue;
                if (!e.LocalLogonPassed || e.Diagnosis != "authentication_failed")
                    Line(UiText.Choose("尚不能确认来宾映射是原因，仅在已核实兼容问题时尝试。",
                        "Guest mapping is unconfirmed. Try this only for a known compatibility issue."));
                Line(warning);
                Line(UiText.Choose("未保存密码时会先询问，取消不会修改策略。", "If needed, enter your password first. Cancel to leave policies unchanged."));
                panel.Controls.Add(mode);
            }
            AddButton(CheckName(action)).Click += async (_, _) =>
            {
                if (_repairing || !Current()) return;
                bool classic = action == "classic";
                bool permanent = mode.SelectedIndex == 0;
                bool reconnect = retest.Checked && !classic && action != "restore";
                string preview = CheckName(action);
                if (classic || action == "restore") preview += "\n" + summary + "\n" + warning;
                if (action == "restore" && report.RestoreTo is { } saved)
                    preview += $"\nForceGuest → {saved.ForceGuest}    LimitBlankPasswordUse → {saved.LimitBlankPasswordUse}";
                if (classic) preview += $"\n{mode.Text}\nForceGuest 1 → 0    LimitBlankPasswordUse {report.Policy.LimitBlankPasswordUse} → 1";
                if (MessageBox.Show(this, preview, _diagnose.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes || !Current()) return;
                PromptedCredential? credential = null;
                if (classic && !_account.IsBlankPassword && !_account.HasSavedCredential)
                {
                    _promptingCredential = true;
                    try { credential = SessionAuth.PromptPassword(this, _account); }
                    finally { _promptingCredential = false; }
                    if (!Current() || string.IsNullOrEmpty(credential?.Password)) return;
                }
                // Keep a first-use password inside the UI process, off the pipe and out of the journal.
                int trialCycle = -1;
                Task<JsonElement> ConnectTrial(CancellationToken ct) => InvokeAsync<JsonElement>(async cancellation =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!Current() || _ready) throw new OperationCanceledException();
                    await ConnectAsync(JsonSerializer.SerializeToElement(new { password = credential!.Password, prompt = false, remember = false }));
                    trialCycle = _connectCycle;
                    return JsonSerializer.SerializeToElement(Status(), Protocol.Json);
                }, ct);
                _repairing = true;
                progress.Text = UiText.Choose("正在修复…", "Repairing…");
                try
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(115));
                    var result = await Task.Run(() => ConnectionRepair.ApplyAsync(action, permanent ? "permanent" : "temporary",
                        _parentSessionId, limit.Token, credential == null ? null : ConnectTrial));
                    if (credential is { Remember: true } && result is ConnectionRepair.TrialResult { Connected: true } &&
                        trialCycle == _connectCycle && _ready && !_systemCredentialPromptSeen)
                    {
                        SessionAuth.SavePassword(_account.UserSid, _account.WindowsUserName, credential.Password);
                        _account = _account with { HasSavedCredential = true };
                        AddEvent("auth.saved", new { });
                    }
                    if (!Current()) return;
                    progress.Text = UiText.Choose("修复完成，可重新打开诊断复查。", "Repair complete. Reopen diagnostics to check again.");
                    if (reconnect) await UiActionAsync(ConnectAsync);
                }
                catch (Exception error)
                {
                    if (Current()) progress.Text = UiText.Choose("修复未完成，请复查。", "Repair incomplete. Check again.") + $" ({Protocol.ErrorCode(error)})";
                }
                finally { _repairing = false; }
            };
        }
        if (mode.Parent == null) mode.Dispose();
    }
}
