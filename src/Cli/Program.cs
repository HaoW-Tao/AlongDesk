using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AlongDesk;

if (args is ["--watch-policy", var transaction] && Guid.TryParseExact(transaction, "N", out var id))
{
    try { ConnectionPolicy.Watch(id); return 0; }
    catch { return 1; }
}

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);
if (args.Length == 0 || args.Contains("--help"))
{
    Console.WriteLine("""
        alongdeskctl [--host-session ID] METHOD [--params JSON | --json JSON | --params-file FILE | --stdin] [--timeout SECONDS]

        system.inspect       只读本机环境检查（无需 Host，不连接或修复）
        computer.describe    离线查看托管协议、调用参数、可选 MCP 启动信息或合成探针
        computer.open / status / observe / act / control / close  主会话跨进程操作子桌面，见 docs/computer-agent.md
        audioPlugin.status   跨会话音频插件状态 / Local audio plugin status
        audioPlugin.reset / audioPlugin.uninstall  重置或卸载 / Local admin, confirm:true
        diagnostic.check     只读诊断 / Read only: route, language, includeRuntime (default true)
        diagnostic.repair    管理员修复 / Local admin, action + confirm:true, classic needs mode
        diagnostic.restore   还原策略 / Local admin, confirm:true, action:passwordless for sign-in only
        diagnostic.export    导出脱敏诊断 ZIP（本机；params.outputPath 必填，不覆盖）
        host.start           确保宿主运行在当前账户交互 Default 桌面（支持隔离桌面逃逸）
        host.capabilities    接口版本、能力、限制和当前会话状态
        session.status       会话、连接、窗口与启动状态
        session.connect      创建或重新连接子会话（Full 单次音频覆盖 fullAudioMode: relay/native）
        session.wait         等待子会话就绪；超时只停止等待，不改会话
        settings.get         读取持久配置及当前连接的 frameBufferRedirection 状态
        settings.set         保存语言、分辨率、缩放、输入法策略、查看窗口模式等配置
                             enableFrameBufferRedirection 取 true、false 或 null（系统默认），下次连接应用
                             gpuPreview 为布尔值，实时切换。rdpFrameIntervalMs 为 0（系统默认）、15、8、4 或 3
                             非默认帧间隔在连接和重连时临时改变机器设置，实际路径见 session.status 的 preview
        profile.list         列出按 profileName 隔离的应用配置目录
        profile.delete       删除指定的隔离配置目录
        viewer.get / set     查询或设置查看窗口模式 (normal/pip/ghost)、裁切、置顶、透传与接管
        viewer.benchmark     对比当前连接的画面模式（保持窗口可见，建议 --timeout 75）
        recording.sources    列出伴随桌面和可录制窗口
        recording.start      开始同步录制（target、fps、maxHeight、captureCursor、outputDirectory、note）
        recording.status     查看当前和最近录制
        recording.stop       停止录制并校验视频和索引
        worker.bridge        常驻 stdio JSON-RPC 桥接（直连执行器通道，供 Python/非 .NET 调用）
        session.disconnect   断开连接，保留子会话程序
        session.logoff       注销子会话，结束其中的程序
        inputMethod.list     列出子桌面键盘布局、文字服务及当前选择
        inputMethod.set      选择或锁定子桌面键盘布局或文字服务（支持 plainLayout / none）
        process.launch       在指定子会话启动程序（可选 profileName 隔离）
        process.get          查询本 Host 跟踪的启动进程
        process.wait         等待启动进程退出（不结束进程）
        worker.status        查看子桌面执行器及所属客户端
        worker.pause         暂停自动化并交给人操作
        worker.resume        恢复自动化
        worker.cancel        取消当前执行中的命令并保持执行器存活
        worker.stop          停止执行器，保留应用和子桌面
        application.list     列出当前账户的子桌面应用及其他会话实例
        application.terminate 结束已列出的子桌面应用进程，不结束主桌面实例
        viewer.show          显示宿主窗口
        viewer.hide          隐藏窗口并保持连接
        display.set          设置会话尺寸或查看缩放
        event.read           读取状态事件
        message.send         向 main 或 child 发送 JSON 消息
        message.receive      读取当前会话指定通道的未确认消息
        message.ack          确认已处理的消息
        startup.restore      提前恢复本次暂存的登录启动项，或重试遗留恢复
        host.quit            退出宿主并断开连接，不注销子会话

        宿主与客户端须使用同一 Windows 账户（支持同账户普通权限工具通信及免 UAC 按需唤醒）。
        子会话客户端用 --host-session 指定主会话编号。
        请求详细格式见 docs/interfaces.md。
        """);
    return 0;
}

string requestId = Guid.NewGuid().ToString("N");
string? method = null;
Stopwatch elapsed = Stopwatch.StartNew();
try
{
    uint hostSessionId = (uint)Process.GetCurrentProcess().SessionId;
    int? requestedTimeout = null;
    string? parameters = null;
    List<string> bridgeArgs = [];
    for (int index = 0; index < args.Length; index++)
    {
        if (method == "worker.bridge")
        {
            if (args[index] == "--host-session" && index + 1 < args.Length) hostSessionId = uint.Parse(args[++index]);
            else bridgeArgs.Add(args[index]);
            continue;
        }
        string Next() => ++index < args.Length ? args[index] : throw new ArgumentException("参数缺少值。");
        switch (args[index])
        {
            case "--host-session": hostSessionId = uint.Parse(Next()); break;
            case "--timeout": requestedTimeout = int.Parse(Next()); break;
            case "--params":
            case "--json": SetParameters(Next()); break;
            case "--params-file": SetParameters(File.ReadAllText(Next(), Encoding.UTF8)); break;
            case "--stdin": SetParameters(Console.In.ReadToEnd().TrimStart('\uFEFF')); break;
            default:
                if (method is not null || args[index].StartsWith("--"))
                    throw new ArgumentException($"未知参数：{args[index]}");
                method = args[index];
                break;
        }
    }
    if (method == "worker.bridge")
        return await WorkerBridge.RunAsync(hostSessionId, bridgeArgs.ToArray());
    void SetParameters(string value)
    {
        if (parameters is not null) throw new ArgumentException("JSON 参数来源只能指定一次。");
        parameters = value;
    }
    bool diagnostic = method is "diagnostic.check" or "diagnostic.repair" or "diagnostic.restore";
    bool audioPlugin = method is "audioPlugin.status" or "audioPlugin.reset" or "audioPlugin.uninstall";
    bool local = audioPlugin || diagnostic || method is "system.inspect" or "diagnostic.export";
    int timeout = requestedTimeout ?? (method switch { "process.launch" => Protocol.LaunchRpcTimeoutSeconds,
        "session.connect" or "session.logoff" or "session.disconnect" or "recording.sources" or "recording.start" or "recording.stop" => 185,
        "diagnostic.repair" => 195, "host.start" => 60, "computer.open" => 195, "computer.act" or "computer.observe" => 140, _ => 30 });
    if (string.IsNullOrWhiteSpace(method) || (hostSessionId == 0 && !local) || timeout is < 1 or > 300)
        throw new ArgumentException("需要方法名、交互会话编号，超时范围为 1～300 秒。");
    using JsonDocument document = JsonDocument.Parse(parameters ?? "{}");
    if (document.RootElement.ValueKind != JsonValueKind.Object)
        throw new ArgumentException("params 必须是 JSON 对象。");
    using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(timeout));
    if (local && args.Contains("--host-session"))
        throw new ArgumentException("Local diagnostics do not accept --host-session.");
    PipeClient client = new(hostSessionId);
    // Only a non-portable Host owns installation discovery. The CLI can be run
    // from an unpacked test bundle while a different installation is active.
    object result = method.StartsWith("computer.", StringComparison.Ordinal)
        ? await ComputerGateway.CallAsync(hostSessionId, method, document.RootElement, null, cancellation.Token)
        : audioPlugin ? DesktopAudioInstaller.Command(method, document.RootElement)
        : diagnostic ? await ConnectionRepair.RunAsync(method, document.RootElement, hostSessionId, cancellation.Token)
        : method == "diagnostic.export" ? DiagnosticBundle.Export(document.RootElement, cancellation.Token)
        : method == "system.inspect" ? SystemInspection.Inspect()
        : method == "host.start" ? await InteractiveDesktopLauncher.EnsureHostAsync(hostSessionId, document.RootElement, cancellation.Token)
        : method == "session.wait" ? await client.WaitReadyAsync(document.RootElement, cancellation.Token)
        : await client.CallAsync(method, document.RootElement, cancellation.Token, requestId);
    Console.WriteLine(JsonSerializer.Serialize(new ApiResponse(requestId, true, result, null), Protocol.Json));
    DiagnosticLog.Cli.Write(local ? "export" : "reply", requestId, method, elapsed.Elapsed.TotalMilliseconds);
    return 0;
}
catch (Exception error)
{
    var failure = error as ApiException;
    DiagnosticLog.Cli.Write(failure?.DiagnosticStage ?? "reply", requestId, method, elapsed.Elapsed.TotalMilliseconds,
        failure?.DiagnosticCode ?? Protocol.ErrorCode(error));
    Console.WriteLine(JsonSerializer.Serialize(Protocol.Failure(requestId, error), Protocol.Json));
    return 1;
}
