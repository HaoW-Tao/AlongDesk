# C# 客户端与完整示例

[English](client-quickstart.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [Worker 接口说明](executor-interface.zh-CN.md) · [键鼠与输入法](input.zh-CN.md) · [通用 Agent 接入](computer-agent.zh-CN.md)

`AlongDesk.Client` 是可直接引用的 .NET 10 Windows 类库（命名空间 `AlongDesk`），无需复制 Host、Worker 或命名管道代码。仓库提供源码，发行包 `sdk/` 目录包含编译好的 `AlongDesk.Client.dll`（未发布至 NuGet.org）。

在 .NET 中调用 `await client.StartHostAsync(route: "full", connect: true, waitReady: true)`，已有 Host 时可用 `await client.ConnectAsync(route: "full")`。读取 `SessionStatus.SessionRoute` 和 `SessionGeneration`。Full 下，`FullAudioRebindRequired` 提示默认播放设备变化，`FullAudioStatus` 返回上次退出检查结果。两者均可为 null。Python 封装提供 `start_host(route="full", connect=True, waitReady=True)`、`connect(route="full")` 和 `open_computer("job-1", route="full")`。

省略 `route` 沿用当前选择。`left/right/middle/x1/x2` 和横滚均使用截图像素，查看器等比黑边在图像外。Full 上请求 `transport:"rdp"` 时检查 `effectiveTransport:"sendInput"` 和 Seat 回执。人工使用 `viewer.set` 的 `relativeMouse:true` 相当于在聚焦预览上按 Ctrl+Alt+M，Esc 退出。

.NET 鼠标接口支持 `button: "x1"` 或 `"x2"`。`ScrollAsync` 支持 `horizontal: true`。`MoveRelativeAsync` 可指定传输通道。Python 桥接的 `click` 和 `scroll` 使用相同按钮名和滚轮方向。仅应人工操作请求调用 `SetRelativeMouseAsync` 或 Python `set_relative_mouse`。

`session.status.sessionRoute` 返回当前选择的 `rdp`（默认）或 `full`。`host.start`、`session.connect` 和 `computer.open` 均可传 `route`，省略时沿用当前路线。`host.capabilities.fullSession` 返回 `installed`、`supported`（控制台与 Windows 导出）和 `automation:true`。开始自动化前请核对路线。[两种会话](session-routes.zh-CN.md)

## 录制子会话

连接就绪后可直接调用以下 Host 接口，无需启动 Worker。示例使用整屏。将 `target` 换为来源列表里的 `windowId` 可录制单窗。详见[参数与产物](interfaces.zh-CN.md)。

```csharp
var sources = await client.GetRecordingSourcesAsync();
await client.StartRecordingAsync(target: "desktop", fps: 37, maxHeight: 720);
try
{
    await Task.Delay(2000);
    Console.WriteLine(await client.GetRecordingStatusAsync());
}
finally { Console.WriteLine(await client.StopRecordingAsync()); }
```

现有示例的两个客户端都支持以下写法。

```python
import time
sources = client.recording_sources()
client.recording_start(target="desktop", fps=37, max_height=720, capture_cursor=False)
try:
    time.sleep(2)
    print(client.recording_status())
finally:
    print(client.recording_stop()["files"])
```

## 1. 运行随包完整示例

1. 解压 `AlongDesk-1.0.1-win-x64.zip`，以管理员身份启动 `AlongDesk.exe`，点击「连接桌面」并等待状态显示「已就绪」。
2. 在同一 Windows 账户的 PowerShell 中进入解压目录，执行：

```powershell
.\examples\QuickStart\AlongDesk.QuickStart.exe .\alongdesk-worker.exe .\examples\DemoApp\AlongDesk.DemoApp.exe
```

示例启动仅允许操作 `DemoApp` 的 Worker，等待窗口出现后填入 `Hello AlongDesk`、勾选复选框、选中列表项 `Two`、触发 **Submit** 按钮，并等待输出 `Submitted: Hello AlongDesk / Two`，全程使用 UI Automation 而无需截图坐标。执行完毕（或按 `Ctrl+C` 取消）后自动停止所持有的 Worker，演示窗口保留供查看。

从源码构建并运行：

```powershell
dotnet build .\AlongDesk.sln -c Release
dotnet run --project .\examples\QuickStart -c Release -- .\src\Worker\bin\Release\net10.0-windows10.0.19041.0\alongdesk-worker.exe .\examples\DemoApp\bin\Release\net10.0-windows\AlongDesk.DemoApp.exe
```

源码位于 `examples/QuickStart/Program.cs` 与 `examples/DemoApp/DemoForm.cs`。

## 2. 自绘启动器与双进程示例

在已就绪的 **1.0.1 Host** 子桌面且无其他客户端占用 Worker 时，可运行视觉与 RDP 扫描码模式：

```powershell
.\examples\QuickStart\AlongDesk.QuickStart.exe --visual .\alongdesk-worker.exe .\examples\DemoApp\AlongDesk.DemoApp.exe
```

1. 示例以自绘启动器模式拉起 `DemoApp`（蓝色自绘按钮无独立 UIA 节点），并输出 Worker 截图路径。
2. 在命令行输入按钮像素坐标 `x y`（或输入 `center`）。点击后启动器会拉起拥有独立 PID 的第二个目标进程，示例按唯一标题查找并绑定该新窗口。
3. 示例截取新窗口后通过 `transport: "rdp"` 发送按键 `A`（校验 `keyboard.verification: "foreground_layout"`），再点击目标窗口的自绘按钮并保存完成态截图。
4. 在坐标提示处输入 `pause` 可测试人工接管（`worker.pause`），在查看窗口手动操作后输入 `resume` 即可恢复选窗与抓图。

## 3. 接入自己的 .NET 10 项目

用 `ConnectFullAsync("native")` 或 `ConnectFullAsync("relay")` 覆盖单次 Full 登录音频，查看 `SessionStatus.AppliedFullAudioMode`、`FullAudioRouter`、`Display` 和 `ConnectionFailure`。`ApiException.DiagnosticCode` 与 `DiagnosticStage` 可为空。确认修复可用[本地 CLI](diagnostics.zh-CN.md)。

目标框架设为 `net10.0-windows`（`x64`），任选源码引用或 DLL 引用：

```xml
<!-- 源码工程引用 -->
<ProjectReference Include="路径\src\Client\AlongDesk.Client.csproj" />
<!-- 或发行包 DLL 引用 -->
<Reference Include="AlongDesk.Client">
  <HintPath>路径\sdk\AlongDesk.Client.dll</HintPath>
</Reference>
```

最小 UIA 调用示例：

```csharp
using AlongDesk;
using System.Diagnostics;

uint hostSession = (uint)Process.GetCurrentProcess().SessionId;
await using var client = new AlongDeskClient(hostSession, workerPath, allowedExe);
await client.StartWorkerAsync(cancellationToken);

var process = await client.LaunchProcessAsync(new(allowedExe), cancellationToken);
var windows = await client.WaitForWindowAsync(process.ProcessId!.Value, cancellationToken: cancellationToken);
if (windows.Truncated || windows.Windows.Length != 1)
    throw new InvalidOperationException("请按标题或窗口身份进一步筛选。");

await client.SelectWindowAsync(windows.Windows[0].WindowId, cancellationToken);
var input = await client.WaitForElementAsync(new() { AutomationId = "InputText" }, cancellationToken: cancellationToken);
await client.SetElementValueAsync(input.ElementId, "Hello", cancellationToken);
```

通过 `WorkerStartOptions` 一次配置免白名单、默认 `rdp` 扫描码传输、Worker 作用域的 `plainLayout` 英文键盘锁定、动作回放记录与 60 FPS 共享内存视频流：

```csharp
var startOptions = new WorkerStartOptions
{
    AllowAnyExecutable = true,
    DefaultTransport = "rdp",
    InputMethod = "plainLayout",
    LockInputMethod = true,
    EnableFlightRecorder = true
};
await using var gameClient = new AlongDeskClient(hostSession, workerPath, startOptions);
await gameClient.StartWorkerAsync(cancellationToken);
await gameClient.StartFrameStreamAsync(source: "client", maxFps: 60, cancellationToken: cancellationToken);
```

- 截图通过直连 Worker 管道在内存中返回（`WorkerResult.Result` 元数据 + `WorkerResult.Image` PNG 字节）。
- 协议错误抛出 `ApiException`（通过 `ApiException.Code` 读取稳定错误码），调用方取消抛出 `OperationCanceledException`。
- `DisposeAsync` / `StopWorkerAsync` 会按序等待在途握手结束、释放持有的输入并停止 Worker，保留子桌面应用。
- Python 接入可使用 `examples/alongdesk_client.py` 中的 `AlongDeskWorkerBridge` 与 `AlongDeskFrameReader`；MCP 接入见 [MCP 与 Computer Use](mcp-computer-use.zh-CN.md)。

## 4. 控件查找与操作

`ElementSelector` 支持 `AutomationId`、`Name`、数字 `ControlType`（常用：按钮 `50000`、复选框 `50002`、下拉框 `50003`、编辑框 `50004`、列表项 `50007`）、`ClassName`、递归上级 `Ancestor` 与零基序号 `Index`。字符串匹配精确区分大小写。

```csharp
var button = await client.FindElementAsync(new()
{
    Name = "Submit",
    ControlType = 50000,
    Ancestor = new() { AutomationId = "SettingsPanel" }
});
await client.InvokeElementAsync(button.ElementId);
```

- `FindElementAsync` 无匹配时返回 `element_not_found`，未指定 `Index` 而命中多项时返回 `ambiguous_element`，达到扫描上限时返回 `element_search_incomplete`。
- `WaitForElementAsync` 仅在 `element_not_found` 时轮询等待 `1..90` 秒（默认 `15` 秒），遇到歧义立即返回。
- 控件操作覆盖 `Invoke`、`Value`（`SetValue`，其中 `ComboBox` 支持按选项文本直接匹配选中）、`Toggle`、`SelectionItem`（`Select`）以及 `ExpandCollapse`（可通过 `CallWorkerAsync` 调用 `element.expand` / `element.collapse`），不静默回退为鼠标点击。
- 密码控件隐藏 `Name` 与 `Value` 并拒绝控件写操作（`password_element`）。执行 UIA 写操作、换窗或暂停恢复后旧 `elementId` 与截图自动失效，下一步操作前请重新查询。
