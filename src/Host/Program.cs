using System.Diagnostics;
using System.Security.Principal;

namespace AlongDesk;

internal static class Program
{
    private static void Forward(uint parent, HostOptions options)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        new PipeClient(parent).CallAsync("viewer.show", new { route = options.Route, connect = options.Connect,
            viewOnly = options.ViewOnly, suppressStartup = options.SuppressStartup, fullRefreshHz = options.FullHz,
            fullCaptureMode = options.Capture, nativeAudio = options.NativeAudio, keepAudio = options.KeepAudio,
            skipRecovery = options.SkipRecovery }, limit.Token).GetAwaiter().GetResult();
    }

    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--watch-policy", string transaction] && Guid.TryParseExact(transaction, "N", out Guid policy))
        {
            try { ConnectionPolicy.Watch(policy); }
            catch { Environment.ExitCode = 1; }
            return;
        }
        if (args is ["--watch-interval", string id] && Guid.TryParseExact(id, "N", out Guid change))
        {
            try { RdpRefresh.Watch(change); }
            catch (Exception) { Environment.ExitCode = 1; } // Journal remains for recovery.
            return;
        }
        if (args.Length == 3 && args[0] == "--input-method-helper")
        {
            try { SessionInputMethods.RunHelper(args[1], uint.Parse(args[2])); }
            catch (Exception error) { DiagnosticLog.Host.Write("input-method-helper", errorCode: Protocol.ErrorCode(error)); Environment.ExitCode = 1; }
            return;
        }
        bool started = false;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            // This only reads preferences; MainForm reports an unreadable settings file.
            try { UiText.Language = HostSettings.Load(HostSettings.FilePath).Language; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException) { }
            HostOptions options = HostOptions.Parse(args);
            if (options.Language is not null) UiText.Language = options.Language;
            if (args.Contains("--help"))
            {
                MessageBox.Show("AlongDesk.exe [--route rdp|full | --full] [--connect]\nAlongDesk.exe [--connect] [--hidden] [--width 1920] [--height 1080]\n[--suppress-startup | --normal-startup] [--view-only | --interactive] [--connect-timeout 60]\n[--audio | --no-audio] [--language zh-CN|en] [--portable | --preview-test]\n\n" + UiText.Choose(
                    "--portable 使用独立偏好并跳过安装登记。--preview-test 隐藏启动，仅查看，临时禁用登录启动项，锁定子桌面纯英文布局，关闭声音重定向，配置仅本次有效。\n默认只打开管理窗口。设置可保存语言、分辨率、缩放、启动策略、仅查看、剪贴板、声音和等待提醒；命令行覆盖仅作用于本次运行，除非之后保存设置。声音默认关闭，修改后重连生效。启动抑制仅新建子会话生效。子桌面应用可单独结束；结束整个子桌面会注销并关闭全部子桌面应用。\n命令接口使用 alongdeskctl.exe，见 README.zh-CN.md。",
                    "--portable keeps separate preferences and skips registration. --preview-test uses temporary settings, hidden view-only startup, login startup suppression, plain child keyboard layout and no audio redirection.\nOpens the management window without connecting. Settings saves language, resolution, scaling, startup policy, view-only mode, clipboard, audio and the reminder. CLI overrides apply to this run unless subsequently saved. Audio defaults off and changes apply on reconnect. Startup suppression affects only new sessions. Child apps can be ended individually; ending the whole child desktop signs it out and closes its apps.\nUse alongdeskctl.exe for the command interface; see README.md."), UiText.AppName);
                return;
            }
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                throw new InvalidOperationException(UiText.Choose("请以管理员身份运行伴随桌面。", "Run AlongDesk as administrator."));
            if (!HostSettings.Portable) InteractiveDesktopLauncher.RegisterInstallation();
            uint parentId = (uint)Process.GetCurrentProcess().SessionId;
            if (parentId == 0) throw new InvalidOperationException(UiText.Choose("请从已登录的交互桌面启动。", "Start from a signed-in interactive desktop."));
            if (!options.AllowIsolatedDesktop && !InteractiveDesktopLauncher.IsInteractiveDefaultDesktop(out string desktopName))
            {
                if (options.RelaunchGuard)
                    throw new InvalidOperationException($"Host still on isolated desktop ({desktopName}); aborting relaunch.");
                if (IsHostRunning(parentId)) { Forward(parentId, options); return; }
                string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Host executable unavailable.");
                string forwarded = string.Join(" ", args.Select(CommandLine.Quote).Append("--relaunch-guard"));
                InteractiveDesktopLauncher.LaunchInSession(parentId, executable, forwarded, AppContext.BaseDirectory,
                    elevated: true, description: "Launch AlongDesk Host onto interactive Default desktop.");
                WaitForHostPipe(parentId, TimeSpan.FromSeconds(15));
                return;
            }
            // One host per account, including across sessions; do not take over an existing viewer.
            using Mutex instance = new(true, $@"Global\AlongDesk-{identity.User!.Value}", out bool created);
            if (!created && options.Route != null) { Forward(parentId, options); return; }
            if (!created) throw new InvalidOperationException(UiText.Choose("该账户已有伴随桌面宿主。请使用托盘或 alongdeskctl viewer.show 显示现有窗口。", "A host is already running for this account. Use the tray or alongdeskctl viewer.show to open it."));
            using var window = new MainForm(options, parentId);
            started = true;
            Application.ThreadException += (_, e) => window.RuntimeFault(e.Exception);
            try { Application.Run(window); }
            catch (Exception error)
            {
                window.RuntimeFault(error);
                DiagnosticLog.Host.Write("shutdown", errorCode: Protocol.ErrorCode(error));
                Environment.ExitCode = 1;
            }
            finally { instance.ReleaseMutex(); }
        }
        catch (Exception error)
        {
            if (started)
            {
                DiagnosticLog.Host.Write("shutdown", errorCode: Protocol.ErrorCode(error));
                Environment.ExitCode = 1;
                return;
            }
            DiagnosticLog.Host.Write("startup", errorCode: Protocol.ErrorCode(error));
            Environment.ExitCode = 1;
            string message = error.GetBaseException().Message;
            if (InteractiveDesktopLauncher.IsInteractiveDefaultDesktop(out _))
                MessageBox.Show(message, UiText.Choose("伴随桌面启动失败", "AlongDesk could not start"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            else
                Console.Error.WriteLine(message);
        }
    }

    private static bool IsHostRunning(uint sessionId)
    {
        try
        {
            new PipeClient(sessionId).CallAsync("session.status", new { }, CancellationToken.None).GetAwaiter().GetResult();
            return true;
        }
        catch { return false; }
    }

    private static void WaitForHostPipe(uint sessionId, TimeSpan limit)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + limit;
        PipeClient client = new(sessionId);
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                client.CallAsync("session.status", new { }, CancellationToken.None).GetAwaiter().GetResult();
                return;
            }
            catch (ApiException error) when (error.Code == "host_not_running")
            {
                Thread.Sleep(150);
            }
        }
        throw new TimeoutException("AlongDesk Host launched onto the interactive desktop, but its control pipe did not become ready in time.");
    }
}
