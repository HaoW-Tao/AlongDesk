# Worker 与通用客户端接口

[English](executor-interface.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [命令行与 Host 接口](interfaces.zh-CN.md) · [输入接口](input.zh-CN.md)

### 路线与输入回执

在 `host.start`、`session.connect` 或 `computer.open` 选择 `route`。两条路线使用相同的 Worker，核对 `sessionRoute` 和 `worker.status.inputTransports`。Full 上请求 `transport:"rdp"` 时应返回 `effectiveTransport:"sendInput"`。检查 `receipt.sequence`、`executed`、`heldKeys`、`heldButtons`、`errorCode` 及 `inputReleased`。部分执行后先观察再操作。隐藏查看窗不会断开 Worker。

按钮支持 `left/right/middle/x1/x2`，横滚用 `horizontal:true`。坐标以截图为准，查看器等比黑边与裁切不改变 Worker 坐标。`viewer.set {"relativeMouse":true}` 供人工接管使用（Ctrl+Alt+M 开启，Esc 退出）。Worker 相对移动用 `input.move` 和 `mode:"relative"`。

适用 AlongDesk 1.0.1（协议 `0.9`）。Host、Worker、客户端 SDK、CLI 桥接和内置 `alongdesk-mcp.exe` 均属底座组件。完整键鼠参数与 RDP 通道见[输入接口](input.zh-CN.md)，通用 Agent 生命周期见 [SKILL.md](../SKILL.md) 与[通用 Agent 接入](computer-agent.zh-CN.md)。

两条路线共用 Worker 方法。`worker.status` 返回 `sessionRoute` 和 `inputTransports.effectiveRdp`。在 Full 下，`transport:"rdp"` 与 `defaultTransport:"rdp"` 通过可信 Seat 执行，返回 `effectiveTransport:"sendInput"`。隐藏预览时自动化继续运行，断开连接会结束 Worker 连接。

## 职责与入口

| 能力 | 实现归属 | 调用入口 |
| --- | --- | --- |
| 会话、查看窗口、配置隔离、程序启动和消息 | Host | `alongdeskctl` 或同账户命名管道 JSON |
| 主子会话双向剪贴板共享 | Host 的 RDP 重定向 | `settings.get/set` 的 `redirectClipboard` |
| 窗口、截图、MMF 视频流、键鼠、UIA、黑匣子与音频采样 | Worker | 优先直连管道 `AlongDesk-Worker-<SID>-<workerId>`（回退 Host `message.*` 中继） |
| 握手、等待、取消停止、结果和 PNG 读取 | `AlongDesk.Client` | 公共单文件 C# 类库 |
| Python 常驻桥与内置 MCP / Computer Use | `alongdeskctl worker.bridge` / `alongdesk-mcp.exe` | 随包独立可执行文件，无外部包依赖 |

Host 接口见[命令行与 JSON 接口](interfaces.zh-CN.md)。保存剪贴板开关将在下次连接生效，可通过 `appliedRedirectClipboard`、`clipboardReconnectRequired` 判断当前连接状态。`input.type` 使用 Unicode 注入，不覆盖剪贴板。

## 直接调用 Worker

需要每条命令独立启动 CLI 的 Agent 可使用[通用 Agent 托管入口](computer-agent.zh-CN.md)，由 Host 在主会话持有任务上下文。仅托管入口使用 `--managed-computer`，通过 `ready.managedComputer` 与进程身份握手，在执行点校验窗口、焦点、DPI、弹层、控件和持键租约，并在错误中返回 `dispatch`。常规 SDK 与 `worker.bridge` 保持原有握手、截图与输入语义。两种模式共用同一独占 Worker 槽位，不可在同一任务中途混用。

直连动作管道与控制管道分别排空各自响应；取消等待时保留未读完的行，核对响应编号后再发送下一条请求。管道失步时停止复用，写入结果不确定时不自动重试。

1. 查询 `session.status`，获取本次 `instanceId`、`hostSessionId`、`childSessionId`，确认 `ready: true`。
2. 生成 32 位无分隔符 GUID 作为 `workerId`，通道名固定为 `alongdesk-<workerId>`（`Protocol.WorkerChannelPrefix`）。
3. 调用 Host `process.launch` 时传入 `elevated:true`，在子会话中使用以下命令行启动 `alongdesk-worker.exe`。

~~~text
alongdesk-worker.exe --host-session <main> --session <child> --instance <instanceId> --channel alongdesk-<workerId> --owner-process <客户端PID> --owner-started <客户端启动UTC ticks> [--allow-exe <EXE绝对路径> | --allow-any-exe] [--default-transport sendInput|rdp] [--flight-recorder] [--flight-recorder-capacity 8..128]
~~~

可重复传入 `--allow-exe` 或传 `--allow-any-exe`（需宿主允许 `allowUnrestrictedWorker: true`）。Worker 启动后除接入宿主中继外，还会打开高吞吐 1-hop 双向直连命名管道 `AlongDesk-Worker-<SID>-<workerId>`（最多 4 并发客户端连接，Action 与 Control 分离，支持直接返回 `imageBase64` 免落盘），并在 `kind: "ready"` 握手中返回 `directPipe`。`AlongDesk.Client` 与 `alongdeskctl worker.bridge` 自动优先走直连管道；无 `directPipe` 时回退 `message.*` 中继。

4. 若走 Host `message.send` 中继，请求参数结构如下：

~~~json
{
  "to": "child",
  "channel": "alongdesk-<workerId>",
  "payload": {
    "id": "<新的32位GUID>",
    "workerId": "<workerId>",
    "instanceId": "<instanceId>",
    "sessionId": 5,
    "method": "window.list",
    "params": {},
    "deadline": "<当前UTC时间之后120秒以内的ISO8601时间>"
  }
}
~~~

暂停、恢复、状态、取消与停止请求在 `message.send` 外层传 `control: true`，使用预留控制队列容量；`message.receive` 可传 `waitMs: 1000` 阻塞等待。回复通道为 `alongdesk-<workerId>-<命令id>`，通过 `message.receive` 读取、`message.ack` 确认，核对发送会话与 `payload.id`。Worker 命令在执行前确认消费，不自动重复执行。

5. 基本调用顺序：列窗或等待窗口 → `window.select` → `window.capture` → 使用当次 `captureId` 输入 → 再次观察确认结果。

Host、Worker 与客户端须使用同一版本构建。Host 和 Worker 以管理员身份运行，CLI（含 `worker.bridge`）和 MCP 服务继承调用方权限。`process.launch` 默认以普通权限启动外部应用，传 `elevated:true` 请求管理员权限。随包 DemoApp 必须传 `elevated:true`。Worker 校验 allowlist 并仅查询自身启动所得 `processToken`。

## Worker 方法一览

| method | params | 主要结果与语义 |
| --- | --- | --- |
| `window.list` | 可选 `processId`、`titleContains`、`maxResults`（`1..128`，默认 `32`） | 返回最多 `maxResults` 个允许且可见的窗口及 `truncated` |
| `window.wait` | `processId` 或 `titleContains`；可选 `maxResults`、`timeoutSeconds`（`1..90`）、`requireForeground` | 等待可见窗口出现（`requireForeground: true` 要求目标处于前台，托管批内可自动锚定接收者） |
| `window.select` | `windowId` | 仅在确认目标窗口已取得前台且未最小化后提交选择 |
| `window.get` | `{}` | 当前选中窗口的实际 `bounds`/`state`、标题、进程与焦点状态 |
| `window.set` | `bounds:{x,y,width,height}` 和/或 `state:"normal"\|"minimized"\|"maximized"` | 返回实际 `window` 与 `applied`，并清空旧截图和控件引用 |
| `window.capture` | `source:"screen"\|"window"\|"desktop"`（默认 `screen`）；可选 `crop`、`maxWidth`、`maxHeight`、`returnImageBase64`、`writeFile` | Worker 端单次裁剪缩放编码 PNG（返回源物理尺寸 `width/height` 与交付像素 `imageWidth/imageHeight`）、`captureId`、`imageOrigin`、`window`、`capturedAt` |
| `frame.start / status / stop` | `source:"client"\|"window"`，`maxFps:1..120` | 启动、查询或停止 WGC 零拷贝双缓冲共享内存视频流（`Global\AlongDesk-Frame-<SID>-<workerId>`） |
| `recorder.status / set / clear / export` | `enabled`、`capacity`（`8..128`）、`outputPath`、`overwrite` | 控制动作飞行黑匣子并导出含 `manifest.json`、`frames/*.jpg` 与离线 `viewer.html` 的 ZIP |
| `audio.status / sample` | `durationMs:50..5000`、`includeWavBase64` | 查询并静默 Loopback 采样当前子会话音频（峰值、RMS、三频段能量及可选 WAV） |
| `element.list` | `includeDocumentText`（默认 `false`）、`filter:"interactive"\|"all"`、`maxNodes`（`1..128`）、`maxDepth`（`0..16`） | 批量缓存读取当前窗口 UIA 控件树，含 `elementId/parentId`、类型、名称、值、状态、屏幕像素 `bounds`、`truncated/complete/reason`、`focusedElement`、`selectedText` 及可选 `documentText` |
| `element.get` | `elementId` | 在当前窗口重新读取该控件最新属性，不触发动作 |
| `element.find` | `selector`、`maxNodes`（`1..4096`，默认 `4096`）、`maxDepth`（`0..16`，默认 `16`） | 返回唯一匹配的 `ElementInfo`；无匹配返回 `element_not_found`，多匹配返回 `ambiguous_element`，扫描截断返回 `element_search_incomplete` |
| `element.check` | `selector`，可选 `check`、`windowId`、`maxNodes`、`maxDepth` | 非破坏性只读条件核验（保留既有控件引用，在文本截断前比对原始属性与祖先），返回 `{matched,complete,matchCount,reason}` |
| `element.wait` | 同 `find`；`timeoutSeconds`（`1..90`，默认 `15`） | 未命中时等待；托管批内携带 `_keepManagedObservation: true` 时保留既有控件引用 |
| `element.invoke` | `elementId` | 调用 `InvokePattern` |
| `element.setValue` | `elementId`、`value`（最多 `4000` 字符，不含 NUL） | `ValuePattern` 写入文本（`ComboBox` 支持按选项文本直接匹配选中）；只读控件拒绝 |
| `element.toggle` | `elementId` | 调用 `TogglePattern` 切换一次（建议先核对 `toggleState`） |
| `element.select` | `elementId` | 调用 `SelectionItemPattern` 单项选中 |
| `element.expand / collapse` | `elementId` | 调用 `ExpandCollapsePattern` 展开或折叠下拉框、树节点或折叠面板（树节点含 `expandState`） |
| `input.click` | `captureId,x,y`；可选 `button:left/right/middle/x1/x2`、`count:1..12`、`durationMs`、`transport` | 注入点击 |
| `input.hover` | `captureId,x,y`；`durationMs`（`0..5000`，默认 `600`） | 移动到目标点并停留，不点击 |
| `input.type` | `text`（最多 `4000` 字符）；可选 `captureId`、`keepCapture`、`intervalMs` | Unicode 文本输入（`intervalMs == 0` 时分块批量注入）；省略 `captureId` 时校验当前选中窗口焦点 |
| `input.press` | `key` 或 `scanCode/extended`；可选 `captureId`、`keepCapture`、`mode`、`transport`、`durationMs`、`repeatCount`、`intervalMs` | 单键或最多 4 键组合，继承已持有的修饰键 |
| `input.keyDown / keyUp` | `key` 或 `scanCode/extended`；`down` 可选 `captureId`、`keepCapture`、`mode`、`transport`、`repeat` | 跨调用持有或释放按键；`keyUp` 仅释放本 Worker 持有的键 |
| `input.mouseDown / mouseUp` | `button`；`down` 需 `captureId,x,y,transport` | 跨调用持有或释放鼠标键；`mouseUp` 无需截图 |
| `input.move` | `captureId`；`x,y` 或 `path`；`durationMs`、`transport`（或相对移动 `mode:"relative",dx,dy`） | 移动指针，保持当前持有状态 |
| `input.scroll` | `captureId,x,y,delta`；可选 `horizontal`、`count`、`intervalMs`、`transport` | `+120` 为向上（横向向右）一格，负数反向 |
| `input.drag` | `captureId,x,y`；`endX,endY` 或 `path`；`durationMs`（`0..5000`）、`button`、`transport` | 按下、沿路径拖拽并释放 |
| `process.launch` | 允许的 `executable`；可选 `arguments`、`workingDirectory`、`environment`、`elevated` | 启动进程并返回 `processToken`、初始 PID、`processStartedAt` |
| `process.get` | `processToken` | 查询 `running/exited/unknown` 与已知退出码（不接受任意 PID） |
| `process.wait` | `processToken`；`timeoutSeconds`（`1..90`，默认 `15`） | 等待进程退出；超时返回 `timedOut: true`，不终止进程 |
| `clipboard.get` | 可选 `expectedSequence` | 读取子会话 Unicode 文本、`sequence`、`available`、`truncated` |
| `clipboard.set` | `text`；可选 `expectedSequence` | 写入 Unicode 文本并返回新 `sequence`；序号不匹配返回 `clipboard_changed` |
| `worker.status` | `{}` | Worker 版本、方法清单、状态、`activeMethod`、`inputReleased`、WGC 支持与限制 |
| `worker.pause` | `{}` | 关闭动作入口、取消在途动作并释放输入，成功后 `paused: true, inputReleased: true` |
| `worker.resume` | `{}` | 恢复动作入口并清空旧窗口/截图/控件引用，不重放已取消动作 |
| `worker.cancel` | `{}` | 经控制通道取消当前执行中的命令并释放输入，同时保持 Worker 存活 |
| `worker.stop` | `{}` | 取消在途操作、释放输入并退出 Worker；业务应用、Host 与子会话保留 |

## 核心机制与 0.9 扩展能力

### WGC 零拷贝共享内存视频流（`frame.start / status / stop`）

适用于高帧率视觉识别（OpenCV / YOLO 等）。选窗后调用 `frame.start`（`{"source":"client"|"window","maxFps":30}`，默认裁切窗口客户区），Worker 创建仅对当前用户 SID 授权的跨会话双缓冲共享内存 `Global\AlongDesk-Frame-<SID>-<workerId>`。`frame.status` 返回 `mappingName`、`totalBytes`、`width`、`height`、`stride`、`originX`、`originY`、`sequence`：

| 字节偏移 | 类型 (`<8sIIIIIIiiQqQ`) | 字段 | 含义 |
| --- | --- | --- | --- |
| `0..8` | `char[8]` | `Magic` | 固定 `"ADFRM001"` |
| `8..12` | `uint32` | `Version` | 固定 `1` |
| `12..16` | `uint32` | `Flags` | `bit0`=运行中，`bit1`=仅客户区裁切 |
| `16..28` | `uint32 × 3` | `Width / Height / Stride` | 帧宽高及每行字节数（`Width * 4`） |
| `28..32` | `uint32` | `ActiveSlot` | 当前完整可读槽位 `0` 或 `1`；像素偏移 `64 + ActiveSlot * SlotCapacityBytes` |
| `32..40` | `int32 × 2` | `OriginX / OriginY` | 本帧左上角对应的子桌面屏幕像素坐标 |
| `40..48` | `uint64` | `Sequence` | 写完槽位并切换 `ActiveSlot` 后递增；读取前后核对一致即无撕裂 |
| `48..56` | `int64` | `TimestampUtcTicks` | 帧写入 UTC ticks |
| `56..64` | `uint64` | `SlotCapacityBytes` | 单槽位字节容量 |

Python 端可通过 `examples/alongdesk_client.py` 中的 `AlongDeskFrameReader(mapping_name, total_bytes).read_latest()` 直接读取 BGRA 缓冲，配合 `numpy.frombuffer(..., dtype=np.uint8).reshape((h, w, 4))` 零复制送入推理管线。

### 动作飞行黑匣子（`recorder.status / set / clear / export`）

默认关闭（可通过宿主设置 `enableFlightRecorder`、Worker 参数 `--flight-recorder` 或运行时 `recorder.set` 开启，环形缓冲步数 `8..128`，默认 `32`）。按步记录时间、耗时、结果、窗口尺寸、点击/拖拽坐标与 JPEG 缩略图，并在 `clipboard.set` 时自动脱敏正文。调用 `recorder.export`（`{"outputPath":"...zip","overwrite":true}`）可导出含 `manifest.json`、`frames/step-*.jpg` 与零依赖离线时间轴查看器 `viewer.html` 的 ZIP 包。

### 子会话静默音频采样（`audio.status / sample`）

在 Host 开启 `enableAudioTap: true` 并重连一次子会话以启用子桌面音频输出端点；当 `redirectAudio: false` 时，Host 通过 `ProcessAudioMute` 将主会话 `AlongDesk.exe` 进程即时静音（调整 `redirectAudio` 可免重连实时切换扬声器输出）。`audio.status` 返回端点与采样率/声道数；`audio.sample`（`{"durationMs":250,"includeWavBase64":false}`）通过 CoreAudio WASAPI Loopback 在子会话静默采样，返回 `silent`、`peak`、`rms`、`dbFs`、`lowBandEnergy`、`midBandEnergy`、`highBandEnergy` 及可选 base64 PCM WAV。

### 人工接管

人工接管流程：`worker.pause` → 确认 `paused: true, inputReleased: true` → Host `viewer.show`（若开启了 `viewOnly` 则关闭仅查看）→ 人工操作 → `worker.resume` → 重新选择窗口并观察。

Worker 状态包括 `ready`、`busy`、`pausing`、`paused`、`release_failed`。暂停关闭动作入口后最多等待 5 秒确认在途动作结束。超时返回 `pause_unconfirmed`，输入释放未确认返回 `input_release_unconfirmed`。暂停期间普通方法返回 `worker_paused`，`status/resume/pause/stop` 走独立控制通道不受普通动作锁阻塞。取消、暂停、停止、客户端退出和动作异常时会自动释放 Worker 持有的按键与鼠标键。其中 `window.select` 和 `window.capture` 报错时保留已有按住状态。

### 进程与环境

启动取消经 Worker 传至 Host：提交给启动助手前可撤销，提交后完成真实进程登记并保留应用（响应附带 `cancellationRequested`；提交后无法确认返回 `launch_unconfirmed`，应先通过 Host `application.list` 核查）。Host 最多跟踪 128 条进程记录，保留真实进程句柄与启动时间以避免 PID 复用误绑；停止 Worker 不会终止已启动的业务应用。`environment` 为仅作用于当次子进程的字符串/null 映射（null 表示移除该变量），不修改用户或系统环境变量。

### 窗口与控件

- `window.select` 与 `window.capture` 全程不注入键鼠事件。选窗失败时，Worker 保留原选中窗口、截图与 UIA 控件引用。继续操作前请确认实际前台，焦点、窗口尺寸与引用有效期仍按原规则校验。
- 若返回 `focus_not_acquired` 或抓帧期间发生 `focus_changed`，请查看 `error.details`（C# 的 `ApiException.Details`）。其中 `stage` 标识失败阶段，`anchorFocused` 表示本次锚点是否取得过前台。目标窗口 `target` 与实际前台窗口 `foreground` 均包含 `hwnd`、`pid`、`className`、`ownerHwnd`、`enabled` 和 `minimized`。句柄均为十六进制字符串，空前台对应 `hwnd: "0"`、`pid: 0`。
- `window.get/set` 作用于已选窗口。`bounds` 使用子会话屏幕像素（宽高 `64..16384`，`x/y` `-32768..32768`，须与子会话桌面相交）；调整最小化或最大化窗口尺寸时应显式传 `state: "normal"`。
- UIA 查询采用 `IUIAutomationCacheRequest`（`TreeScope_Element | TreeScope_Children`）批量预取所选窗口的 Control View，支持同子会话内跨进程嵌入子控件（如 WebView2、XAML Islands、通用文件对话框；显式配置 `--allow-exe` 时写操作亦校验子控件所属 EXE）。单次 provider 超时 1 秒，整次查询预算 5 秒。
- `filter: "interactive"` 默认扫描最多 4096 节点并返回最多 128 个交互节点（深度上限 16），同时区分展示截断 `truncated` 与完备负证据 `complete`。密码控件不读取名称与值；普通 `name`/`value` 最多返回 `128`/`256` 字符，`automationId`/`className` 最多 `96`/`64` 字符，而只读 `element.check` 在截断前按原始完整属性与未剪枝祖先匹配。
- `list/get/find/wait` 返回 `supportedPatterns`（`Invoke`、`Value`、`Toggle`、`SelectionItem`、`ExpandCollapse`）、`readOnly`、`toggleState`、`selected`、`expandState`。`selector` 支持精确区分大小写的 `automationId`、`name`、`controlType`、`className`、递归 `ancestor` 与零基 `index`（`ancestor` 不含 `index`）。
- UIA 写操作执行前通过 HWND / `RuntimeId` 重新定位并核实窗口进程身份、`enabled` 与对应 Pattern，成功后清空旧截图与控件引用。缺少 Pattern、禁用或只读分别返回 `pattern_not_supported`、`element_disabled`、`element_read_only`，不隐式回退坐标点击。

### 剪贴板

仅支持 Unicode 文本，`clipboard.set` 最多 `4000` 字符且不含 NUL；`clipboard.get` 超长截断并标记 `truncated`。传入 `expectedSequence` 时在持有剪贴板后核对序号，不一致返回 `clipboard_changed`，被其他程序占用超过约 500ms 返回 `clipboard_busy`。开启 `redirectClipboard` 时子会话写入会同步至主会话剪贴板。

## C# 公共客户端

引用 `src/Client/AlongDesk.Client.csproj` 或发行包 `sdk/AlongDesk.Client.dll`，直接使用公开的 `AlongDeskClient`、强类型请求/结果与 `ApiException.Code`。完整示例见[客户端快速开始](client-quickstart.zh-CN.md)。

`StartWorkerAsync` 读取当前 Host 状态并完成握手；`CallWorkerAsync` 自动附加 `desktopId`（不透明执行器绑定 ID）；`CallHostAsync` 调用 Host JSON RPC；`DisposeAsync` 与 `StopWorkerAsync` 停止所持有的 Worker 而不关闭业务应用。`window.capture` 返回 `WorkerResult.Result` 与已解码的 PNG 字节 `WorkerResult.Image`。

## 截图、输入与停止边界

- 图像坐标为子会话截图实际像素，与主桌面查看窗缩放无关。
- 截图可包含同进程同线程关联 popup / 菜单 / tooltip，返回 `imageOrigin` 与 `surfaces`（父窗口与 popup 之间的空隙涂灰且不可点击，tooltip 标记 `inputAllowed: false`）；父窗口被独立模态对话框禁用时返回 `modal_active`。
- `captureId` 有效期最长 2 分钟，默认每次输入后失效；传入 `keepCapture: true` 可在窗口几何与焦点未变时继续复用。
- `source: "screen"` 使用 `CopyFromScreen`（可能包含遮挡物）；`source: "window"` 使用真实 WGC 独立窗口帧（最小化或不支持时明确返回 `capture_unsupported` / `capture_unavailable`，不静默回退；独立窗口帧不含关联 popup，菜单操作请改用 `screen` 或 `desktop`）。两种模式均不绕过输入焦点与实时 `WindowFromPoint` 遮挡命中校验。
- `input.press` 支持 `F1..F24`、`KP_0..KP_9` / `NUMPAD_0..NUMPAD_9`、`KP_ENTER/ADD/SUBTRACT/MULTIPLY/DIVIDE/DECIMAL`、`CONTROL_L/R`、`ALT_L/R`、`SHIFT_L/R`、`WIN_L/R`、`PAGE_UP/DOWN`、`BACK_SPACE`、`MENU/APPS` 及命名标点。RDP 按键与输入法锁定策略见[游戏键与中文组合输入](input.zh-CN.md#4-游戏键与中文组合输入)。
- 同一 Worker 串行处理普通动作（并发普通请求返回 `busy`），控制方法走独立通道。宿主实例或子会话变化、连接断开时 Worker 自动退出。
- 落盘截图默认写至 `%LOCALAPPDATA%\AlongDesk\captures\<通道>\capture.png`（上限 1600 万像素 / 24 MB；直连管道可传 `returnImageBase64: true, writeFile: false` 免落盘）。有副作用命令传输不确定时客户端优先停止 Worker 防止重复注入；只读查询/等待被外部取消时优先发送 `worker.cancel` 保持 Worker 存活。

常见错误码：`app_not_allowed`、`wrong_session`、`session_changed`、`not_ready`、`busy`、`modal_active`、`focus_not_acquired`、`focus_changed`、`window_changed`、`window_occluded`、`stale_capture`、`input_busy`、`invalid_capture`、`timeout`、`worker_stopped`、`stop_unconfirmed`。
