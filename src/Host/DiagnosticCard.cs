using static AlongDesk.UiText;

namespace AlongDesk;

// A single vertical column. Width is set by the visible client area, never by a translated string.
internal class DiagnosticColumn : FlowLayoutPanel
{
    internal static readonly Color Ink = Color.FromArgb(29, 42, 62), Subtle = Color.FromArgb(73, 91, 112),
        Accent = Color.FromArgb(16, 91, 156), Canvas = Color.FromArgb(241, 245, 249);
    internal static Color Tone(string severity) => severity switch
    {
        "error" => Color.FromArgb(177, 46, 43), "warning" => Color.FromArgb(146, 83, 4), _ => Accent
    };

    internal DiagnosticColumn()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        DoubleBuffered = true;
        ForeColor = Ink;
        Margin = Padding.Empty;
    }

    internal Label Line(string text, Color? color = null, bool bold = false)
    {
        var label = new Label { Text = text, AutoSize = true, UseMnemonic = false, ForeColor = color ?? Ink,
            Margin = new Padding(0, 4, 0, 4) };
        if (bold) label.Font = new(Font, FontStyle.Bold);
        Controls.Add(label);
        return label;
    }

    internal static Button ActionButton(string text, bool primary = false)
    {
        var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.Flat, UseMnemonic = false, Cursor = Cursors.Hand, Padding = new Padding(9, 4, 9, 4),
            BackColor = primary ? Accent : Color.White, ForeColor = primary ? Color.White : Accent, Margin = new Padding(0, 5, 6, 5) };
        b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(191, 209, 225);
        return b;
    }

    internal void Fit(int width)
    {
        SuspendLayout();
        MinimumSize = new Size(width, 0);
        int inner = Math.Max(80, width - Padding.Horizontal);
        foreach (Control c in Controls)
            if (c is DiagnosticColumn column) column.Fit(inner);
            else c.MaximumSize = new Size(inner - c.Margin.Horizontal, 0);
        ResumeLayout(true);
    }
}

internal sealed class DiagnosticCard : DiagnosticColumn
{
    internal DiagnosticCard(DiagnosticIssue issue, Action<Remediation> run)
    {
        BackColor = Color.White;
        Padding = new Padding(16, 10, 14, 12);
        Margin = new Padding(0, 0, 0, 10);
        AccessibleName = issue.Title;
        Paint += (_, e) =>
        {
            using var stripe = new SolidBrush(Tone(issue.Severity));
            e.Graphics.FillRectangle(stripe, 0, 0, 3, Height);
        };
        string level = issue.Severity switch
        {
            "error" => Choose("阻塞", "Blocking"), "warning" => Choose("注意", "Warning"), _ => Choose("参考", "Info")
        };
        Line(level + "   /   " + issue.Title, Tone(issue.Severity), true);
        Line(issue.Cause);
        Line(issue.Code, Subtle);
        foreach (var r in issue.Remediations)
        {
            bool clickable = r.Method != null || r.SettingsUri != null || r.Id is "recover" or "credential" or "reconnect";
            string title = r.Id switch
            {
                "credential" => Choose("重新输入密码并连接", "Enter credentials and connect"),
                "recover" => Choose("重试恢复", "Retry recovery"),
                "reconnect" => Choose("重新连接", "Reconnect"),
                _ when r.SettingsUri != null => Choose("打开系统设置", "Open Windows Settings"),
                _ => r.Title
            };
            if (!clickable || title != r.Title) Line(r.Title, Ink, true);
            if (clickable)
            {
                var button = ActionButton(title, r.Kind == "automatic" && r.Available);
                button.Enabled = r.Available;
                button.Click += (_, _) => run(r);
                Controls.Add(button);
            }
            Line(Choose("影响  ", "Impact  ") + string.Join(" ", r.Impact), Subtle);
            if (!r.Available) Line(Blocked(r.BlockedReason!), Tone("warning"));
        }
    }

    private static string Blocked(string why) => why switch
    {
        "smb_busy" => Choose("SMB 正在使用或状态未知。", "SMB is busy or its state is unknown."),
        "managed_policy" => Choose("策略受管或管理状态未知。", "Policy ownership is managed or unknown."),
        "session_not_idle" or "audio_router_busy" => Choose("请保存工作，待会话或音频路由结束后复查。", "Save work and recheck after the session or audio router ends."),
        "credential_required" => Choose("当前账户登录条件不满足试连要求。", "Sign-in conditions do not permit a trial."),
        "audio_enhancements_disabled" => Choose("请先启用音频增强。", "Enable audio enhancements first."),
        _ => Choose("暂不可用 · ", "Unavailable · ") + why
    };
}

internal sealed class DiagnosticCenter : Panel
{
    private readonly FlowLayoutPanel list = new() { Dock = DockStyle.Fill, AutoScroll = true,
        FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = DiagnosticColumn.Canvas, Padding = new(12) };
    private readonly Label summary = new() { AutoSize = true, ForeColor = DiagnosticColumn.Ink };
    private readonly Label notice = new() { AutoSize = true, UseMnemonic = false, ForeColor = DiagnosticColumn.Accent };
    private readonly FlowLayoutPanel tools = new() { AutoSize = true, Margin = Padding.Empty, Padding = Padding.Empty };
    private readonly DiagnosticColumn head = new() { Dock = DockStyle.Top, Padding = new(12, 8, 8, 6), BackColor = Color.White };
    private readonly Button refresh, export;
    private bool expanded;

    internal DiagnosticCenter(Action reload, Action save, Action close)
    {
        DoubleBuffered = true;
        BackColor = DiagnosticColumn.Canvas;
        refresh = DiagnosticColumn.ActionButton(Choose("重新检查", "Recheck"), true);
        export = DiagnosticColumn.ActionButton(Choose("导出诊断包…", "Export ZIP…"));
        var dismiss = DiagnosticColumn.ActionButton(Choose("关闭", "Close"));
        refresh.Click += (_, _) => reload();
        export.Click += (_, _) => save();
        dismiss.Click += (_, _) => close();
        tools.Controls.AddRange([refresh, export, dismiss]);
        head.Controls.AddRange([summary, tools, notice]);
        Controls.Add(list);
        Controls.Add(head);
        Resize += (_, _) => Fit();
    }

    internal void Arrange(bool ready)
    {
        if (Parent == null) return;
        bool side = ready && Parent.ClientSize.Width >= LogicalToDeviceUnits(930);
        Dock = side ? DockStyle.Right : DockStyle.Fill;
        if (side)
        {
            Width = LogicalToDeviceUnits(438);
            SendToBack(); // reserve space before the viewport's Fill layout
        }
        else BringToFront();
    }

    private void Fit()
    {
        head.Fit(Math.Max(120, ClientSize.Width));
        int width = Math.Max(100, ClientSize.Width - list.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 4);
        foreach (Control c in list.Controls)
            if (c is DiagnosticColumn column) column.Fit(width);
            else c.MaximumSize = new Size(width, 0);
    }

    internal void Feedback(string message, bool busy = false)
    {
        notice.Text = message;
        refresh.Enabled = export.Enabled = list.Enabled = !busy;
    }

    private static string CheckLabel(string id) => id switch
    {
        "savedCredential" => Choose("已保存凭据", "Saved credential"),
        "nonBlankCredential" => Choose("账户使用非空密码", "Nonblank sign-in credential"),
        "signInAllowed" => Choose("允许 Microsoft 账户密码登录", "Microsoft account sign-in permitted"),
        "approvalsRestored" => Choose("启动项已恢复", "Startup entries restored"),
        "payloadPresent" => Choose("Full 组件完整", "Full components present"),
        "systemExports" => Choose("系统支持 Full", "Windows Full support"),
        "runDirectoryTrusted" => Choose("运行目录可信", "Run directory trust"),
        "pluginReady" => Choose("音频插件就绪", "Audio plugin ready"),
        "legacyRemoved" => Choose("旧版音频插件已清理", "Legacy effects removed"),
        "defaultMatches" => Choose("默认设备匹配", "Default output matches"),
        "enhancementsEnabled" => Choose("音频增强已启用", "Enhancements enabled"),
        "registered" => Choose("音频插件已注册", "Plugin registered"),
        "attached" => Choose("音效已挂接", "Effect attached"),
        "hashesMatch" => Choose("插件文件校验", "Plugin file integrity"),
        "receiverReady" => Choose("音频接收端就绪", "Receiver ready"),
        "apoConnected" => Choose("音频处理组件已连接", "Audio effect connected"),
        "lastExitOutput" => Choose("上次退出有声音输出", "Console output at last exit"),
        "modeMatched" => Choose("显示模式匹配", "Display mode matched"),
        "gpuTransfer" => Choose("GPU 共享传输", "GPU transfer"),
        "serviceDll" => Choose("服务 DLL 配置", "Service DLL configuration"),
        "activeX" => Choose("RDP 控件注册", "RDP control registration"),
        "hosts" => Choose("hosts 本机映射", "Local hosts aliases"),
        "TermService" or "SessionEnv" or "UmRdpService" => id,
        _ => ConnectionText.CheckName(id)
    };

    internal void Render(ConnectionReport report, string state, Action<Remediation> run)
    {
        list.SuspendLayout();
        list.AutoScrollPosition = Point.Empty;
        while (list.Controls.Count > 0) list.Controls[0].Dispose();
        var issues = report.Issues;
        int errors = issues.Count(i => i.Severity == "error"), warnings = issues.Count(i => i.Severity == "warning");
        var observations = report.Observations.AsEnumerable();
        if (report.Route == "rdp")
            observations = observations.Concat(report.Checks.Select(c => new DiagnosticObservation("rdp", c.Id, c.Passed)));
        int passed = observations.Count(i => i.Passed == true);
        summary.Text = (report.Route == "rdp" ? "RDP" : "Full") + "   ·   " + state + "   ·   " +
            Choose($"阻塞 {errors}   告警 {warnings}   通过 {passed}", $"Blocking {errors}   Warnings {warnings}   Passed {passed}");
        void Title(string text) => list.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = DiagnosticColumn.Ink,
            Font = new(Font, FontStyle.Bold), Margin = new Padding(0, 6, 0, 9), UseMnemonic = false });
        if (report.ConnectionFailure is { } failure)
        {
            string details = Choose("失败阶段   ", "Failed at   ") + failure.Stage;
            if (failure.ExitCode is int exit) details += $"   #{exit}";
            if (failure.Win32Error is int win) details += $"   Win32 {win}";
            if (failure.HResult is int hr) details += $"   0x{hr:X8}";
            if (failure.SeatExitCode is int seat) details += $"   Seat {seat}";
            Title(details);
        }
        if (report.Checks.Count > 0 && errors + warnings == 0) Title(Choose("当前未发现阻塞或降级", "No blocking issues or warnings detected"));
        foreach (var level in new[] { "error", "warning" })
        {
            if (!issues.Any(i => i.Severity == level)) continue;
            Title(level == "error" ? Choose("需要先解决", "Blocking issues") : Choose("性能与功能降级", "Degradations & warnings"));
            foreach (var issue in issues.Where(i => i.Severity == level)) list.Controls.Add(new DiagnosticCard(issue, run));
        }
        var toggle = DiagnosticColumn.ActionButton(Choose("正常与参考项", "Passed & info checks"));
        var info = new DiagnosticColumn();
        foreach (var issue in issues.Where(i => i.Severity == "info")) info.Controls.Add(new DiagnosticCard(issue, run));
        foreach (var item in observations)
        {
            string result = item.Passed switch { true => "✓  ", false => "−  ", _ => "?  " };
            info.Line(result + CheckLabel(item.Id), DiagnosticColumn.Subtle);
        }
        if (report.Route == "rdp" && report.Checks.Count != 0) info.Line(ConnectionText.Sharing(report.Sharing));
        void Toggle()
        {
            toggle.Text = (expanded ? "−  " : "+  ") + Choose("正常与参考项", "Passed & info checks");
            info.Visible = expanded;
        }
        toggle.Click += (_, _) => { expanded = !expanded; Toggle(); };
        list.Controls.AddRange([toggle, info]);
        Toggle();
        Fit();
        list.ResumeLayout(true);
    }
}

internal sealed class RepairConfirmation : Form
{
    private readonly CheckBox option = new() { AutoSize = true, Margin = new Padding(0, 12, 0, 8) };
    internal bool Selected => option.Checked;

    internal RepairConfirmation(Remediation action, ConnectionReport? policy, bool reconnect)
    {
        Text = Choose("确认操作", "Confirm action");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Color.White;
        var body = new DiagnosticColumn { Padding = new(20, 14, 20, 14) };
        void Heading(string text) => body.Line(text, DiagnosticColumn.Accent, true);
        Heading(Choose("将执行的操作", "Proposed action"));
        body.Line(action.Id switch
        {
            "credential" => Choose("重新输入密码并连接", "Enter credentials and connect"),
            "recover" => Choose("重试恢复未完成的变更", "Retry unfinished recovery"),
            _ => action.Title
        });
        string scope = action.Scope switch
        {
            "machine" => Choose("整台电脑", "This PC"), "user" => Choose("当前账户", "Current account"),
            "connection" => Choose("本次连接", "This connection"), _ => Choose("当前会话", "Current session")
        };
        Heading(Choose("后果与影响范围", "Impact and scope") + "   /   " + scope);
        foreach (string effect in action.Impact) body.Line(effect);
        if (policy != null)
        {
            body.Line(ConnectionText.Sharing(policy.Sharing));
            var to = action.Id == "classic" ? new LsaValues(0, 1) : policy.RestoreTo;
            body.Line($"ForceGuest   {policy.Policy.ForceGuest} → {to?.ForceGuest}      LimitBlankPasswordUse   {policy.Policy.LimitBlankPasswordUse} → {to?.LimitBlankPasswordUse}");
        }
        if (action.Kind == "workaround")
            body.Line(Choose("试连会创建真实登录。需要时将提示输入账户密码。", "Starts a real login and asks for your credentials if needed."));
        if (action.Id == "passwordless") body.Line("DevicePasswordLessBuildVersion   2 → 0");
        if (action.Id == "restoreSignIn") body.Line("DevicePasswordLessBuildVersion   0 → 2");
        Heading(Choose("恢复方式", "Rollback"));
        body.Line(action.Rollback switch
        {
            "supported" => Choose("通过诊断中心的备份还原操作恢复原策略。", "Restore the policy backup from this center."),
            "automatic" when action.Kind == "workaround" => Choose("下次使用原偏好。若保存为默认值，可在设置中改回。", "The original preference remains unless saved. Change it back in Settings."),
            "automatic" => Choose("试验结束后自动还原。", "Restored automatically after the trial."),
            "manual" when action.Id == "tryDisplay" => Choose("在显示设置中选回原刷新率。", "Select the previous refresh rate in display settings."),
            "manual" when action.Method?.StartsWith("audioPlugin.") == true => Choose("可重新安装或卸载当前插件。旧版本需手动恢复。", "Reinstall or remove the current plugin. Older versions require manual restoration."),
            "manual" => Choose("需要手动恢复原配置。", "Restore the previous configuration manually."),
            _ => Choose("此操作没有自动撤销步骤。", "No automatic undo is available.")
        });
        option.Text = action.Id switch
        {
            "retryNative" => Choose("成功后保存为默认设置（下次 Full 默认使用原生音频）", "On success, use native audio by default for Full"),
            "retryRdp" => Choose("成功后保存为默认设置（下次默认使用 RDP 路线）", "On success, make RDP the default route"),
            _ => reconnect ? Choose("修复成功后自动重连", "Reconnect after successful repair") : ""
        };
        if (option.Text.Length > 0) body.Controls.Add(option);
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        var cancel = DiagnosticColumn.ActionButton(Choose("取消", "Cancel"));
        var confirm = DiagnosticColumn.ActionButton(Choose("确认执行", "Confirm"), true);
        cancel.DialogResult = DialogResult.Cancel;
        confirm.DialogResult = DialogResult.OK;
        buttons.Controls.AddRange([cancel, confirm]);
        body.Controls.Add(buttons);
        body.Fit(480);
        Controls.Add(body);
        AcceptButton = CancelButton = cancel;
        ActiveControl = cancel;
    }
}
