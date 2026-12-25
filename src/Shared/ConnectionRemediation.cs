namespace AlongDesk;

internal static class ConnectionRemediation
{
    internal static Remediation[] For(string action, DiagnosticFacts facts, ConnectionReport report)
    {
        string T(string zh, string en) => facts.Language == "en" ? en : zh;
        var s = facts.Runtime;
        string? idle = !facts.Online ? "host_not_running" : s.Flag("fullSignOutUncertain") ? "full_logoff_unconfirmed" :
            facts.Active || s.Flag("startupSettling") || !s.Flag("hostDesktopInteractive") ? "session_not_idle" :
            s.Field("recoveryError") != null ? "recovery_required" : null;
        string? policy = !report.Sharing.Idle ? "smb_busy" : report.Managed != false ? "managed_policy" : null;
        bool Offered(string id) => report.Checks.Any(i => i.Action == id);
        Remediation Manual(string title, string effect, string scope = "session", string? uri = null) =>
            new(action, "manual", title, [effect], scope, false, false, false, "none", SettingsUri: uri);
        Remediation Repair(string id, string title, string effect, string rollback = "none", string? block = null,
            bool host = false, string? mode = null) =>
            new(id, "automatic", title, [effect], "machine", true, host, true, rollback, "diagnostic.repair",
                mode == null ? new { action = id, confirm = false } : new { action = id, mode, confirm = false },
                id == "classic" ? "rdpReady" : "diagnostic.check", BlockedReason: block);
        Remediation Retry(bool native)
        {
            string id = native ? "retryNative" : "retryRdp";
            var block = idle ?? (!facts.Interactive && s.Field("auth") is { } auth && !auth.Flag("savedCredential") &&
                (native || !auth.Flag("blankPassword")) ? "credential_required" : null);
            return new(id, "workaround", native ? T("本次改用原生音频重试", "Retry once with native audio") :
                T("本次用 RDP 重试", "Retry once with RDP"),
                [native ? T("失去独立整体混音，主桌面播放可能受影响。下次新建登录恢复原偏好。",
                    "No independent desktop mixes. Console playback may be affected. The next new login uses your preference.") :
                    T("不使用 Full 独立高刷显示。首选路线保持不变。", "Full high-refresh display is unavailable. The saved route is unchanged.")],
                "connection", true, true, true, "automatic", "diagnostic.repair", new { action = id, confirm = false },
                native ? "fullReady" : "rdpReady", BlockedReason: block);
        }

        var audioImpact = T("安装或迁移音效可能重启音频服务，短暂中断全机播放和录音。卸载无法恢复旧版。",
            "Installing or migrating effects may restart audio services and interrupt playback and recording system-wide. Removal cannot restore the old build.");
        string? audioBlock = s.Flag("fullSessionActive") || s.Flag("fullSignOutUncertain") ? "session_not_idle" :
            facts.Audio switch
            {
                { Busy: true } => "audio_router_busy", { IssueCode: not null } a => a.IssueCode,
                { EnhancementsEnabled: false } => "audio_enhancements_disabled", _ => null
            };
        Remediation Reset() => new("resetAudioPlugin", "automatic", T("清理旧音效并安装当前插件", "Remove legacy effects and install the bundled plugin"),
            [audioImpact], "machine", true, false, true, "manual", "audioPlugin.reset",
            new { confirm = false, verify = true }, "audioPluginReady", BlockedReason: audioBlock);
        var review = T("仅检查状态，不修改系统设置。", "Review only. System settings are unchanged.");
        var reconnect = T("重连会重建预览，断开期间自动化将停止。", "Reconnecting rebuilds the preview. Automation stops while disconnected.");
        var signIn = Manual(T("打开账户 → 登录选项，检查仅允许 Windows Hello 登录的设置。", "Open Accounts → Sign-in options and review Hello-only sign-in."),
            T("关闭限制后，此电脑也允许使用 Microsoft 账户密码登录。", "Turning this off also allows Microsoft account password sign-in on this PC."),
            "machine", "ms-settings:signinoptions");
        var shared = T("将空密码限制设为 1 并关闭来宾映射。共享访问可能需要本机凭据，原来宾访问可能中断。",
            "Enables blank credential restrictions and disables Guest mapping. Shares may require local credentials and Guest access may stop.");
        switch (action)
        {
            case "passwordless":
                return [signIn, Repair(action, T("允许 Microsoft 账户密码登录", "Allow Microsoft account password sign-in"),
                    T("允许在此电脑上使用 Microsoft 账户密码完成子桌面登录，日常主桌面 PIN 解锁不受影响。",
                        "Allows Microsoft account password sign-in on this PC for the companion desktop. Daily console PIN unlock remains available."),
                    "supported", report.Pending ? "policy_pending" : facts.SignInBackup == true ? "policy_conflict" : null)];
            case "restoreSignIn":
                return [new("restoreSignIn", "automatic", T("还原仅允许 Windows Hello 登录", "Restore Hello-only sign-in"),
                    [T("可能再次限制伴随桌面的凭据登录。", "Companion credential sign-in may become restricted again.")],
                    "machine", true, false, true, "manual", "diagnostic.restore", new { action = "passwordless", confirm = false }, "diagnostic.check",
                    BlockedReason: report.Pending ? "policy_pending" : null)];
            case "signin": return [signIn];
            case "credential":
                return [Manual(T("在主窗口重新输入 Windows 账户密码，请勿输入 PIN。", "Enter your Windows sign-in credentials in the Host. Do not use a PIN."),
                    T("仅在选择记住且登录成功后于本机保存。", "Saved locally only after successful login if you choose Remember."), "user")];
            case "startupRestore":
                return [Repair(action, T("还原已退出进程暂存的启动项", "Restore startup entries held by exited processes"),
                    T("下次登录时原启动项可能自动运行，包括机器级项目。保留期间的外部修改。",
                        "Restored apps may start at next login, including machine-wide entries. External edits are preserved.")),
                    Manual(T("检查启动应用", "Review startup apps"), review, "user", "ms-settings:startupapps")];
            case "classic":
                var classicBlock = policy ?? idle ?? (!facts.Current || !Offered("classic") || report.ConnectionFailure?.ExitCode == 516 ?
                    "repair_unavailable" : !ConnectionRepair.CanTrial(s, facts.Interactive) ? "credential_required" : null);
                return [Repair(action, T("临时切换经典认证并试连", "Try Classic authentication once"),
                    shared + T("复测后自动恢复。", " Restored after the test."), "automatic", classicBlock, true, "temporary"),
                    Repair(action, T("验证成功后保留经典认证", "Keep Classic only after verification"),
                    shared + T("可还原备份。", " A backup allows restoration."), "supported", classicBlock, true, "permanent")];
            case "restore":
                return [new(action, "automatic", T("还原登录策略备份", "Restore logon policy"),
                    [T("恢复共享认证和空密码限制原值，可能重新允许空密码访问。", "Restores sharing and sign-in restrictions. Blank credentials may be allowed again.")],
                    "machine", true, false, true, "none", "diagnostic.restore", new { confirm = false }, "diagnostic.check",
                    BlockedReason: policy ?? (report.Pending ? "policy_pending" : null))];
            case "TermService": case "SessionEnv": case "UmRdpService": case "enableChild": case "serviceDll": case "activeX": case "hosts":
                var (title, impact) = action switch
                {
                    "TermService" => (T("恢复并启动远程桌面服务", "Enable and start Remote Desktop Services"),
                        T("可能恢复系统原本允许的普通 RDP 监听。", "May restore ordinary RDP listening if already permitted.")),
                    "enableChild" => (T("启用子会话", "Enable child sessions"), T("改变本机子会话开关。", "Changes the machine-wide child session setting.")),
                    "hosts" => (T("移除错误的 localhost 映射", "Remove incorrect localhost aliases"),
                        T("备份 hosts 后更改全机解析并刷新 DNS 缓存。", "Backs up hosts, alters system-wide resolution and flushes DNS.")),
                    "activeX" => (T("注册系统 RDP 控件", "Register the system RDP control"),
                        T("重新注册系统组件，其他 RDP 客户端也会使用。", "Re-registers a system component shared by other RDP clients.")),
                    "serviceDll" => (T("还原系统服务 DLL", "Restore the system service DLL"),
                        T("备份后修改系统服务配置，可能影响其他 RDP 连接。", "Backs up and changes service configuration. Other RDP connections may be affected.")),
                    _ => (T("恢复辅助服务 ", "Enable service ") + action, T("将已禁用服务改为手动启动。", "Changes the disabled service to manual start."))
                };
                return [Repair(action, title, impact, action == "activeX" ? "none" : "manual",
                    Offered(action) ? null : "repair_unavailable")];
            case "rdp": return [Retry(false)];
            case "install": return [Manual(T("新建路由登录时自动安装。", "Start a new relay login to install automatically."), audioImpact, "machine"), Reset(), Retry(true)];
            case "legacy":
                return [Reset(), new("uninstallAudioPlugin", "automatic", T("卸载旧版及当前音频插件", "Remove legacy and current audio plugins"),
                    [T("可能中断全机播放和录音。下次路由登录会重新安装当前版本，无法自动恢复旧版。",
                        "May interrupt playback and recording system-wide. The next relay login reinstalls the current build. Legacy effects cannot be restored automatically.")],
                    "machine", true, false, true, "manual", "audioPlugin.uninstall", new { confirm = false, verify = true },
                    "audioPluginRemoved", BlockedReason: audioBlock == "audio_enhancements_disabled" ? null : audioBlock), Retry(true)];
            case "reset": return [Reset(), Retry(true)];
            case "sound":
                var sound = Manual(T("打开声音设置，选择默认输出，检查音量及音频增强。", "Open Sound, select the default output and review volume and enhancements."),
                    T("修改默认输出或音效会影响使用该设备的应用。", "Output and effect changes affect other apps on this device."),
                    "machine", "ms-settings:sound");
                return report.ConnectionFailure?.Route == "full" ? [sound, Retry(true), Retry(false)] : [sound, Retry(true)];
            case "mixer":
                return [Manual(T("在 Full 桌面的音量合成器中解除 AlongDesk · Full 静音。", "In the Full volume mixer, unmute AlongDesk · Full."),
                    T("恢复该桌面的整体声音。", "Restores playback for the Full desktop."))];
            case "rebind":
                return [Manual(T("保存工作后注销 Full，再新建路由登录。", "Save work, sign out of Full and start a new relay login."),
                    T("注销将关闭伴随应用，未保存的内容会丢失。", "Signing out closes companion apps and discards unsaved work.") + audioImpact)];
            case "conflict":
                return [Manual(T("核对已安装的音效组件及安装来源，保留第三方注册。", "Review effect ownership and retain third-party registrations."), review), Retry(true)];
            case "preview":
                return [new("comparePreview", "manual", T("运行画面对比，检查显卡驱动，尝试 WGC。", "Compare preview modes, check graphics drivers and try WGC."),
                    [T("预览会短暂中断。对比测试要求窗口可见且自动化空闲。", "Preview pauses briefly. Benchmarking requires a visible viewer and idle automation.")],
                    "session", false, true, true, "automatic", "viewer.benchmark", new { fps = 144 }, "session.status",
                    BlockedReason: !facts.Current || !s.Flag("ready") || !s.Flag("visible") ? "viewer_required" : null)];
            case "display":
                int hz = s.Field("display")?.Int("refreshHz") == 60 ? 120 : 60;
                bool live = facts.Current && s.Flag("ready");
                return [new("tryDisplay", "manual", T($"核对尺寸，尝试 {hz} Hz 后复查显示模式。", $"Check dimensions, try {hz} Hz and read back the display mode."),
                    [live ? T("预览会短暂中断，应用布局可能改变。", "Preview pauses briefly and window layout may change.") :
                        T("影响下一次 Full 连接。", "Applies to the next Full connection.")],
                    "session", false, true, true, "manual", "display.set", new { refreshHz = hz, live }, "session.status",
                    BlockedReason: !facts.Current ? "full_required" : null)];
            case "console":
                return [Manual(T("回到主桌面，核对当前登录账户后重试。", "Return to the main console, check the signed-in account and retry."), reconnect), Retry(false)];
            case "bundle":
                return [Manual(T("退出后从同一可信发行包重新完整解压组件。", "After exiting, extract all components from the same trusted release."),
                    T("更换运行组件前应先保存工作。", "Save work before replacing runtime files.")), Retry(false)];
            case "service":
                return [Manual(T("检查管理员权限和临时服务状态，待清理完成后重试。", "Check elevation and the temporary service state. Retry after cleanup."), review), Retry(false)];
            case "trust":
                return [Manual(T("检查 FullRuns 所有者和重解析点，保留系统及管理员的写权限边界。", "Review FullRuns ownership and links. Keep write access restricted to SYSTEM and administrators."), review), Retry(false)];
            case "policy": return [Manual(T("检查子会话策略及 localhost 解析，受管设备请联系管理员。", "Review child session policy and localhost resolution with the administrator."), review)];
            case "recover": return [Manual(T("在主窗口选择重试恢复，保留原始恢复记录。", "Select Retry recovery in the Host. Keep the recovery records intact."),
                T("重新检查并还原未完成的显示、认证和启动项变更。", "Rechecks and restores unfinished display, sign-in and startup changes."), "machine")];
            case "reconnect": return [Manual(T("在主窗口重新连接并检查是否就绪。", "Reconnect in the Host and check readiness."), reconnect)];
            case "wait": return [Manual(T("等待当前操作完成后重新检查。", "Wait for the current operation to finish and check again."), review)];
            default: return [Manual(T("检查 Windows 登录和进程状态，确认旧登录已结束后再重试。", "Review Windows sessions and processes. Retry after confirming the previous login has ended."), review)];
        }
    }
}
