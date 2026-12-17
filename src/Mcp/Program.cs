using System.Diagnostics;
using System.Text;
using AlongDesk;

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);
try
{
    uint host = (uint)Process.GetCurrentProcess().SessionId;
    string? worker = null;
    bool allowAny = false;
    string defaultTransport = "sendInput";
    string? inputMethod = null;
    bool lockInputMethod = true;
    string toolsetMode = "all";
    List<string> allowed = [];
    for (int i = 0; i < args.Length; i++)
    {
        string Next() => ++i < args.Length ? args[i] : throw new ArgumentException("参数缺少值。");
        switch (args[i])
        {
            case "--host-session": host = uint.Parse(Next()); break;
            case "--worker": worker = Path.GetFullPath(Next()); break;
            case "--allow-exe": allowed.Add(Path.GetFullPath(Next())); break;
            case "--allow-any-exe": allowAny = true; break;
            case "--default-transport": defaultTransport = Next(); break;
            case "--input-method": inputMethod = Next(); break;
            case "--no-lock-input-method": lockInputMethod = false; break;
            case "--toolset": toolsetMode = Next(); break;
            default: throw new ArgumentException($"未知参数：{args[i]}");
        }
    }
    if (defaultTransport is not ("sendInput" or "rdp"))
        throw new ArgumentException("--default-transport must be sendInput or rdp.");
    if (toolsetMode is not ("all" or "semantic" or "computer" or "agent"))
        throw new ArgumentException("--toolset must be all, semantic, computer, or agent.");
    if (allowed.Count == 0 && !allowAny) allowAny = true;
    if (host == 0 || host != (uint)Process.GetCurrentProcess().SessionId)
        throw new ArgumentException("MCP 必须在指定宿主的主交互会话内运行。");

    McpTool[] tools = McpTools.SelectToolset(toolsetMode);
    string[] executables = allowed.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    if (toolsetMode == "agent")
    {
        if (worker is not null || inputMethod is not null || !lockInputMethod)
            throw new ArgumentException("--toolset agent uses the Host-managed Worker. --worker and input method switches apply only to legacy toolsets.");
        await using McpAgent agent = new(host, defaultTransport, executables);
        await new McpServer(tools, agent.InvokeAsync).RunAsync();
        return 0;
    }
    worker ??= InteractiveDesktopLauncher.ResolveCompanionExecutable(
        "alongdesk-worker.exe", "Worker", "net10.0-windows10.0.19041.0");
    WorkerStartOptions options = new()
    {
        AllowAnyExecutable = allowAny,
        DefaultTransport = defaultTransport,
        InputMethod = inputMethod,
        LockInputMethod = lockInputMethod
    };
    AlongDeskClient client = new(host, worker, options, executables);
    await using McpRuntime runtime = new(host, client, defaultTransport);
    await new McpServer(tools, runtime.InvokeAsync).RunAsync();
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.GetBaseException().Message);
    return 1;
}
