# 两条路线的键鼠与输入法

[English](input.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [Worker 接口说明](executor-interface.zh-CN.md) · [通用 Agent 接入](computer-agent.zh-CN.md)

在 `host.start`、`session.connect` 或 `computer.open` 中选择 `route`。GPU 查看窗将桌面或裁切区域等比居中。黑边忽略新按下，拖出时钳制到图像边缘，在外部松开仍会释放。人工使用 `viewer.set {"relativeMouse":true}` 或 Ctrl+Alt+M 前先聚焦可交互的首帧。Esc、失焦及恢复自动化都会释放光标。`input.scroll` 横滚用 `horizontal:true` 和带符号的位移。

点击、拖拽、按住和释放的 `button` 取值均为 `left/right/middle/x1/x2`。使用 `transport:"rdp"` 时，侧键、横滚轮与相对移动由 RDP 子桌面的 Worker 或 Full 的认证 Seat 执行，结果含 `effectiveTransport:"sendInput"`。同一手势保持原请求通道。人工相对鼠标捕获另见[查看器设置](usage.zh-CN.md)。

适用 AlongDesk 1.0.1（协议 `0.9`）。调用前请确认子桌面已就绪（`ready`）且宿主运行在交互 `WinSta0\Default` 桌面上，随后启动 Worker 并选择目标窗口。指针坐标以最近一次 `window.capture` 返回的 PNG 像素为准。

Full 的兼容传输 `rdp` 由 Seat 执行扫描码、绝对移动、鼠标按键和纵向滚轮。`input.forward` 返回 `transport`、`effectiveTransport`、`sessionRoute`、`inputReleased`。每批 `receipt` 包含 `sequence`、`executed`、`heldKeys`、`heldButtons`、`errorCode`、`inputReleased`。部分执行或回执缺失时，重试前先检查现状。预览失焦只释放人工按键。暂停或停止 Worker 只释放自动化按键。Windows 输入完整性限制仍然适用。

## 1. 两条输入通道

输入请求通过 `transport` 选择通道，默认遵循 Worker 启动时的 `--default-transport`（未指定时为 `"sendInput"`）；失败不会静默切换通道或自动重放。若宿主处于非 `Default` 隔离桌面，`"rdp"` 通道会明确返回 `host_desktop_isolated`。

| 能力 | `sendInput` | `rdp` |
| --- | --- | --- |
| 键名、组合键、原始扫描码、独立按下/释放、重复按键 | 支持 | 支持（经子会话 RDP 输入槽发送扫描码） |
| 点击、独立鼠标按下/释放、绝对路径移动、拖拽 | 支持 | 支持（查看窗口隐藏期间同样可用） |
| 竖向滚轮 | 支持 | 支持 |
| 确定性 Unicode 文本输入（`input.type`） | 支持（`intervalMs == 0` 时分块批量注入） | 不支持（返回 `input_transport_unsupported`） |
| 侧键、相对位移与横向滚轮 | 支持 | 子会话内 `SendInput` |

普通键盘、左中右键、绝对移动与纵滚轮在 `rdp` 路线上通过宿主当前连接的 `IMsRdpInputSink` 注入事件，不移动主桌面光标、不激活宿主窗口、不安装内核驱动。Worker 仍先在子会话核对焦点与几何边界，再经内部 `input.forward` 交由宿主转发。

## 2. 方法与参数

指针坐标类操作均需要 `captureId`；纯键盘方法（`input.keyDown`、`input.press`、`input.type`）在已选窗时可省略 `captureId`。输入后默认使当次 `captureId` 失效；传入 `keepCapture: true` 可在窗口几何与焦点未变时继续复用。

| 方法 | 参数 | 行为 |
| --- | --- | --- |
| `input.keyDown` | `key`（或 `scanCode`/`extended`），可选 `captureId`、`keepCapture`、`mode`、`transport`、`repeat`、`holdMs` | 跨调用持续按住单个物理键（`repeat: true` 用于重复已持有的键） |
| `input.keyUp` | `key` 或 `scanCode`/`extended`，可选 `keepCapture` | 沿原通道释放本 Worker 持有的按键，无需截图或焦点 |
| `input.press` | `key`（支持 1～4 键组合如 `CTRL+S`）或 `scanCode`/`extended`，可选 `durationMs`、`repeatCount`、`intervalMs` | 按下、保持 `durationMs`（`0..5000`）后释放 |
| `input.mouseDown` | `captureId`、`x`、`y`、`button`（`left/right/middle/x1/x2`）、`transport`，可选 `holdMs` | 移动到指定位置并按住鼠标键 |
| `input.mouseUp` | `button`（默认 `left`） | 沿原通道释放持有的鼠标键，不移动指针、无需截图 |
| `input.move` | `captureId`、`x,y` 或 `path:[{x,y},...]`、`durationMs`、`transport`（或 `mode:"relative",dx,dy`） | 沿 1～128 个采样点移动，保留已按住的修饰键与鼠标键 |
| `input.click` | `captureId`、`x`、`y`、`button`、`count`（`1..12`）、`durationMs`、`transport` | 单击、双击或多次点击 |
| `input.drag` | `captureId`、`x,y` 起点 + `endX,endY` 或 `path`、`durationMs`（`0..5000`）、`button`、`transport` | 在起点按下鼠标键，沿路径移动后释放 |
| `input.hover` | `captureId`、`x`、`y`、`durationMs`（默认 `600`）、`transport` | 移动到目标点并停留，不点击 |
| `input.scroll` | `captureId`、`x`、`y`、`delta`（`-1200..1200`，`+120` 为向上/向右一格）、`horizontal`、`count`、`intervalMs`、`transport` | 竖向或横向滚轮滚动 |
| `input.type` | `text`（最多 4000 字符），可选 `intervalMs`、`captureId`、`keepCapture` | 直接写入 Unicode 文本，不覆盖剪贴板，不经过输入法候选 |

- 键名默认采用 `mode: "virtualKey"`（`mode: "scanCode"` 按目标线程当前键盘布局映射扫描码；C# `KeyInput` 默认 `scanCode`）。原始 `scanCode` 使用十进制 Set-1 通码 `1..127`，`E0` 扩展键附加 `extended: true`。
- 在窗口级截图（`source: "screen"` 或 `"window"`）下，每次指针落点通过实时 `WindowFromPoint` 校验目标窗口及同线程关联弹出面；在全子桌面截图（`source: "desktop"`）下支持在允许程序范围内跨窗口点击与拖拽。
- 托管 `computer.act` 的键盘接收者追踪与模态交接机制见[输入期间的界面变化](computer-agent.zh-CN.md#输入期间的界面变化)。

## 3. 跨调用持有与自动释放

- 托管 `computer.act` 中的 `input.keyDown` 与 `input.mouseDown` 带租约期限 `holdMs`（`1..120000`，默认 `10000` 毫秒）；对同一按键/鼠标键和原通道传 `renew: true` 可只续期而不重复发送按下事件。
- `input.press` 会继承同一通道上已持有的修饰键，并在结束时保持该修饰键按下状态。
- `keyUp` 与 `mouseUp` 仅释放当前 Worker 持有的输入，并沿用按下时记录的扫描码与传输通道。
- 暂停、停止、取消或客户端退出时会自动释放 Worker 持有的全部输入。若 Worker 进程异常终止，Host 会回收其持有的 RDP 键鼠状态。动作异常也会触发释放，但 `window.select` 和 `window.capture` 除外，二者全程不注入键鼠事件，包括松开事件。
- 持有键鼠期间允许继续截图或读取 UIA 树；切换窗口、调整窗口尺寸、执行 UIA 写操作及 `input.type` 前必须先释放已持有的输入（否则返回 `input_busy`）。

C# `Shift + End` 选区示例：

```csharp
async Task<string> CaptureId() =>
    (await client.CallWorkerAsync("window.capture")).Result.GetProperty("captureId").GetString()!;

var shift = new KeyInput { Key = "SHIFT_L", Transport = "rdp" };
try
{
    await client.KeyDownAsync(await CaptureId(), shift);
    await client.PressAsync(await CaptureId(), new() { Key = "END", Transport = "rdp" });
}
finally
{
    await client.KeyUpAsync(shift);
}
```

## 4. 游戏键与中文组合输入

新建子会话默认采用 `inputMethodPolicy: "preserve"`，保持用户原有的微软拼音、微信输入法等日常输入习惯。

当游戏、重度快捷键软件或自动化需要发送物理按键且避免中文输入法候选框拦截时，可按以下方式锁定纯英文键盘布局：

1. **按需动态锁定与解除（推荐）**：无需暂停 Worker（仅要求当前无未释放输入），调用 `inputMethod.set`：

```powershell
$state = .\alongdeskctl.exe session.status | ConvertFrom-Json
if (-not $state.ok -or -not $state.result.ready) { throw '需要已就绪的子桌面。' }
$sid = $state.result.childSessionId
@{ sessionId = $sid; id = 'plainLayout'; locked = $true; scope = 'worker' } |
    ConvertTo-Json -Compress | .\alongdeskctl.exe inputMethod.set --stdin
```

- `id: "plainLayout"` 会选用子会话内已启用的纯英文键盘布局；若尚未加载，子会话助手会按需调用 `LoadKeyboardLayoutW("00000409", KLF_ACTIVATE)` 在子会话内加载美式英文布局，不修改主桌面或注册表默认项。
- `scope: "worker"` 会在当前 Worker 退出时自动解锁；也可随时传 `{"sessionId": $sid, "clear": true}` 或 `id: "none"` 手动解除，或调用 `inputMethod.list` 查看全部可用布局与文字服务。
- 注：托管入口 `computer.open` 默认会在任务期间自动锁定 `plainLayout` 并在 `computer.close` 时还原原输入法（显式传 `"inputMethod": "preserve"` 除外）。

2. **全局默认策略**：在宿主「设置」或 `settings.set` 中将 `inputMethodPolicy` 设为 `"plainLayout"`，可在每次连接子会话时默认锁定英文布局。

如需测试真实中文输入法组词过程，可通过 `inputMethod.set` 切换到微软拼音等文字服务后，以 `input.press`（`transport: "rdp"`）逐键发送拼音字母并观察候选框，再按空格、回车或数字键上屏。

## 5. RDP 输入与物理 HID 设备边界

`rdp` 通道通过远程桌面连接内置的 [IMsRdpInputSink](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpinputsink) 发送键鼠与滚轮事件，不走 Win32 `SendInput`。尽管事件不会携带 `SendInput` 注入标记，Windows [Raw Input 设备枚举](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getrawinputdevicelist)仍会区分 RDP 输入设备与本机物理 USB HID 设备。由于内核虚拟 HID 框架（[VHF](https://learn.microsoft.com/en-us/windows-hardware/drivers/hid/virtual-hid-framework--vhf-)）的输入固定路由至物理控制台会话而非指定 Child Session，AlongDesk 不安装内核驱动，也不修改系统签名策略。
