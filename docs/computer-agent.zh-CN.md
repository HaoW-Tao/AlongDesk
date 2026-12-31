# 通用 Agent 托管协议（在主会话操作子桌面）

[English](computer-agent.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [MCP 接入指南](mcp-computer-use.zh-CN.md) · [Agent 技能说明](../SKILL.md)

### 选择路线与指针操作

在 Full 新建任务可向 `computer.open` 传 `{"openRequestId":"edit-01","route":"full"}`。省略 `route` 沿用 Host 选择。核对 `computer.status.sessionRoute`。坐标使用观察图像，排除查看窗等比黑边。取得新观察后，`input.press` 发送按键，`input.click` 的 `button` 可选 `left/right/middle/x1/x2`，`input.scroll` 支持 `horizontal:true` 和带符号的 `delta`。Full 通过 Seat 执行 `transport:"rdp"`（`effectiveTransport:"sendInput"`）。重试前检查执行和释放证据。人工接管前先暂停，只有人工操作才需要 `viewer.set` 的 `relativeMouse:true` 或 Ctrl+Alt+M，Esc 释放。

本文适用 `computerProtocol: 1`。Agent 在 Windows 主会话运行随包的 `alongdeskctl.exe`（单条命令执行一步，由 Host 跨调用保留任务 Worker、已选窗口与最近观察），或通过支持本机 stdio MCP 的宿主启动 `alongdesk-mcp.exe --toolset agent`（参数与回执结构一致）。

`host.start`、`session.connect` 和 `computer.open` 可传 `"route":"rdp"` 或 `"route":"full"`。省略时沿用 Host 当前路线，初始默认为 `rdp`。通过 `session.status` 或 `computer.status` 的 `sessionRoute` 核对。遇到 `session_route_busy` 时保留已有登录，注销前先征得所有者同意。 用同一个 `openRequestId` 重试时保持 `route` 参数一致。

**最短调用流程：发现能力 → 打开任务 → 枚举窗口 → 明确选窗 → 观察（树或图）→ 执行动作并后置核验 → 关闭任务。** 若已有 [Worker Bridge / C# SDK](executor-interface.zh-CN.md) 或[经典 MCP 工具集](mcp-computer-use.zh-CN.md)正在驱动该子会话，请沿用原通道完成当前任务，避免中断既有 Worker。

## 1. 环境与能力探测

`computer.describe.diagnostics` 列出本机 CLI 命令、路线、语言和修复动作，MCP 工具数量不变。遇到错误时读取可选 `diagnosticCode`、`diagnosticStage`，执行 `alongdeskctl diagnostic.check`。根据可用方案说明原因、范围、后果和还原方式。获得该项明确授权后，才在本机 CLI 把 `params.confirm` 改为 `true`。没有保存凭据的用户可在 Host 界面输入。保留活动任务和会话，核对回执并[复查诊断](diagnostics.zh-CN.md)后再继续。

- **隔离焦点与绕开沙盒黑洞**：通过 AlongDesk 执行桌面操作时无需开启特定厂商自带的原生 Computer Use（如 Codex `@oai/sky`），不会争抢用户当前的物理键鼠与前台窗口焦点。若 Agent 终端运行在 `WinSta0\exebox-*` 等隔离桌面沙盒内，请勿直接在沙盒命令行中启动 GUI 程序（既不可见也无法注入 `SendInput`），应统一通过 AlongDesk `process.launch` 在子桌面启动并控制。
- **浏览器多实例与原生文件对话框**：纯网页任务优先使用主会话浏览器工具；涉及 Windows 原生打开/保存文件对话框或需与桌面软件协同时，在子桌面启动浏览器请传入独立 `--user-data-dir` 并附带 `allowExistingInstance: true`（Edge / Chrome 建议加 `--guest --force-renderer-accessibility`，既跳过首次账户同步弹窗，又将网页 DOM 暴露到 UIA 控件树），防止单实例机制将窗口转回主会话。
- **本机路径发现**：主会话调用进程须与宿主运行在同一 Windows 账户下。独立复制的 Skill 可读取 `%LOCALAPPDATA%\AlongDesk\install.json`（含 `home/cli/mcp/host/version/updatedAt`，由普通 Host 启动时自动更新。`--portable`、`--preview-test` 和本版离线 `computer.describe` 均不改写安装路径）。
- **语义优先、按需读图**：常规窗口控件优先读取 UI Automation（UIA）结构化 JSON（无需视觉模型）；自绘画布、图表或复杂排版再读取 PNG 截图。子会话截图使用子桌面实际像素，与主桌面查看窗位置和缩放无关。
- **CLI 调用约定**：以下示例使用 PowerShell 7（`pwsh`），`$ctl` 指向 `alongdeskctl.exe`。每条命令输出单行 UTF-8 JSON（`ok: true` 读 `result`，否则读 `error.code` / `error.message`），可通过 `--params`、`--json`、`--stdin` 或 `--params-file` 传参，`--timeout` 范围 `1..300` 秒。

```powershell
$ctl = 'D:\Tools\AlongDesk\alongdeskctl.exe'
& $ctl computer.describe
'{"method":"computer.observe"}' | & $ctl computer.describe --stdin
& $ctl computer.status
```

`computer.describe` 离线返回版本、协议号、`computerFeatures` 能力清单、同包可执行文件路径、方法说明与 MCP 配置模板。无句柄 `computer.status` 查询宿主运行与占用状态（未启动时返回 `state: "host_not_running"`；已启动时核对 `ready`、`connected`、`hostDesktopInteractive`、`occupied`、`takeoverActive` 与 `childSessionId`），不会占用 Worker。

### 可选读图探针

用于提前核验当前 Agent 宿主能否正确读取本地 PNG 并换算几何坐标（无需创建子会话）：

```powershell
'{"probe":"image"}' | & $ctl computer.describe --stdin
```

打开 `result.image.path` 对应的 PNG，识别蓝色圆圈内的 4 位数字（保留前导 `0`）及圆心相对整图宽高的归一化坐标 `(x, y)`，回填校验：

```powershell
'{"probe":"image","probeId":"<探针编号>","answer":{"code":"0123","x":0.5,"y":0.25}}' | & $ctl computer.describe --stdin
```

数字（`readable`）与圆心落点（`geometry`）同时命中时返回 `passed: true` 并清理临时图片（有效期约 2 分钟；运行中的 Host 支持 `hostImageProbe` 时也可经 `computer.status` 传入 `"probe": "host_image"`，MCP 对应无句柄 `computer_status`）。

## 2. 打开任务与选择窗口

```powershell
$openId = [guid]::NewGuid().ToString('N')
@{ openRequestId = $openId } | ConvertTo-Json -Compress | & $ctl computer.open --stdin
```

保存好本次 `openRequestId`（跨进程新起 Shell 时凭原 `openRequestId` 可幂等找回已登记任务）。打开任务前请先调用一次无参 `computer.status` 记录初始基线（Host 是否原本已在运行、`childSessionId` 是否原本已存在）。宿主未运行时，`computer.open` 会自动以内存态 `--view-only`（仅查看）拉起并连接宿主；后台静默或自测场景也可先通过 `host.start {"connect":true,"waitReady":true,"viewOnly":true,"hidden":true,"suppressStartup":true}` 静默拉起。

| 参数 | 说明 |
| --- | --- |
| `openRequestId` | 必填，当前任务随机非空字符串（上限 `128` 字符）；相同 ID 可幂等取回任务句柄 |
| `allowedExecutables` | 可选，非空绝对 EXE 路径数组；省略时默认允许操作整个子桌面（含任务栏、系统托盘与任意应用） |
| `defaultTransport` | 默认 `"sendInput"`；可选 `"rdp"` 发送扫描码与绝对鼠标（Unicode 文本使用 `sendInput`，侧键、横滚轮与相对移动也可选 `rdp`） |
| `inputMethod` | 默认 `"plainLayout"`（任务期间自动锁定纯英文键盘布局，关闭或回收时自动还原原输入法）；传 `"preserve"` 保留当前输入法 |
| `timeoutSeconds` | 连接等待预算，默认 `60`（范围 `5..180`），独立于 CLI `--timeout` |
| `idleSeconds` | 空闲自动回收秒数，默认 `900`（范围 `30..86400`），仅在无在途操作、无持键且未处于人工接管时计时 |

当返回 `state: "ready"` 并取得 `computerId` 后即可开始操作（若已有其他客户端占用，会返回 `error.code: "busy"`，请勿强行中断他人任务）：

```powershell
'{"openRequestId":"<打开编号>"}' | & $ctl computer.status --stdin
'{"computerId":"<任务>","scope":"windows","maxResults":32}' | & $ctl computer.observe --stdin
```

`scope: "windows"` 枚举可见允许窗口（支持 `processId`、`titleContains`、`maxResults: 1..128`），不会改变焦点。若目标程序尚未启动，先通过 `computer.act` 调用 `process.launch`，再重新列窗并选窗：

```powershell
'{"computerId":"<任务>","operationId":"select-1","method":"window.select","params":{"windowId":"<窗口>"},"after":{"mode":"auto"}}' | & $ctl computer.act --stdin
```

`window.select` 会还原并聚焦目标窗口；附带 `after` 且 `after.status == "ok"` 时，可直接从 `result.after` 取 `observationId` 及 `tree` / `image` 进入下一步。

### 任务期自动防干扰托管

`computer.open` 在任务存活期间自动启用两项内存态保护，无需手工修改持久化 `settings.set`：

1. **查看窗内存态防误触**：活动托管任务运行期间（`takeoverActive: false` 且未暂停），Host 自动在内存中关闭查看窗的人工键鼠转发，并在工具栏上同步勾选且锁定「仅查看」按钮（`viewerProtected: true`），不改写磁盘上的 `viewOnly` 持久设置；经 `computer.open` 冷启动宿主时同样默认以 `--view-only` 启动。暂停、关闭任务或点击「暂停并接管」时自动放行。
2. **输入法锁定与自动还原**：默认锁定 `inputMethod: "plainLayout"` 防止中文输入法拦截快捷键或算式，并通过 `inputMethodGuard`（`requested`、`previous`、`effective`、`locked`、`status`、`restoration`）公开实际状态；`computer.close` 时自动恢复原输入法（若用户在接管期主动切换了输入法，则保持用户选择 `preserved`）。

### 子会话进程核查与短命令行捕获

主子会话共享同一文件系统，常规文件读写与计算可直接在主会话 Shell 完成。排查跨会话浏览器单实例冲突或查询子会话应用分组时：

```powershell
$status = & $ctl computer.status | ConvertFrom-Json
$childSessionId = $status.result.childSessionId
@{ sessionId = $childSessionId } | ConvertTo-Json -Compress | & $ctl application.list --stdin
Get-Process | Where-Object SessionId -eq $childSessionId | Select-Object ProcessName, Id, SessionId
```

如需在子会话内运行短命令行并直接读取标准输出，可在 `process.launch` 传入 `"captureOutput": true` 与 `"waitSeconds": 10`（`1..45` 秒），自动解码 UTF-8 / UTF-16LE / 本地代码页并返回 `stdout`、`stderr`、`exitCode`、`outputTruncated` 与 `streamsComplete`：

```powershell
& $ctl computer.act --json '{"computerId":"<任务>","operationId":"cmd-ver","method":"process.launch","params":{"executable":"C:\\Windows\\System32\\cmd.exe","arguments":"/d /c ver","captureOutput":true,"waitSeconds":10}}'
```

若仅需在就绪子会话运行命令而不涉及 GUI 操作，也可直接调用 [Host `process.launch`](interfaces.zh-CN.md)，无需开启托管 Worker。

## 3. 观察全子桌面或已选窗口

```powershell
& $ctl computer.observe --json '{"computerId":"<任务>","scope":"desktop","maxWidth":1280}'
& $ctl computer.observe --json '{"computerId":"<任务>","mode":"tree","selector":{"automationId":"EnablePreview"}}'
& $ctl computer.observe --json '{"computerId":"<任务>","mode":"image","clientOnly":true,"maxWidth":1440}'
```

- **`scope: "desktop"`（全子桌面观察）**：无需先执行 `window.select`，直接单次裁剪缩放整个子桌面屏幕（支持 `crop` 与 `maxWidth`/`maxHeight`），并在前后焦点一致时绑定当前 `foregroundWindow` 作为键盘初始接收者；适合任务栏、开始菜单、系统托盘、跨窗口拖拽及非标准浮层。
- **`scope: "selected"`（默认，已选窗口观察）**：读取选定窗口的批量缓存 UIA 控件树（默认 `filter: "interactive"` 自动剪枝空容器，扫描上限 4096 节点，返回最多 128 个交互节点、默认深度 14，支持同会话跨进程 WebView2 / XAML Islands 子控件；`filter: "all"` 上限 64 节点、默认深度 4；带 `selector` 查找上限 256 项、深度 `0..16`）或窗口截图，并同时提供 `truncated` 与完备标记 `complete`。

| `mode` | 读取行为 |
| --- | --- |
| `auto` | 默认先读 UIA 树；当主工作区缺少交互语义（如仅暴露标题栏/菜单栏外壳）、树被截断，或显式请求 `clientOnly` / `crop` 时自动补图 |
| `tree` | 仅读取 UIA 控件树 |
| `image` | 仅返回当前截图与几何信息，适合画布、视频与自绘界面 |
| `both` | 依次采集控件树与截图（单通道可恢复异常记录在 `degraded` 中） |

**观察引用时效**：仅最近一次成功返回的目标观察（`observationId`）可用于后续动作，有效期约 2 分钟；重新观察、执行动作、切换窗口、暂停、取消或人工接管均会使旧观察失效。调用方不要自行构造内部 `captureId` 或跨截图套用旧坐标。

### 控件树与选择器

- `tree` 顶层在支持 `treeFocusDigest` 时提供 `focusedElement` 与 `selectedText`（最多 `512` 字符）；不带 `selector` 且传入 `includeDocumentText: true` 时按需读取 `documentText`（最多 `4096` 字符）与 `documentTextTruncated`。密码框自动隐藏名称、值、选区与正文。
- `selector` 支持精确区分大小写的 `automationId`、`name`、`controlType`（整数）、`className`、递归 `ancestor` 及最外层零基 `index`。多匹配返回 `ambiguous_element`，扫描未完备返回 `element_search_incomplete`；同名菜单项与静态标签可通过附加 `className`（例如 `{"name":"保存","className":"MenuFlyoutItem"}`）精确区分。

### 图像、局部裁剪与坐标空间

`source: "screen"` 默认截取子桌面可见区域（包含同线程关联菜单与弹出层）；`source: "window"` 使用 WGC 截取独立窗口帧（不含关联弹窗）。`clientOnly: true` 限定客户区，`crop: {x,y,width,height}` 按**子会话物理屏幕坐标**指定裁剪框，`maxWidth`/`maxHeight` 只等比缩小不放大。

| `params.coordinateSpace` | 坐标含义 |
| --- | --- |
| `image_pixels` | 默认。以交付主图左上角为 `(0,0)` 的整数像素坐标；若模型宿主对图片做了二次等比缩放，可同时传入实际审阅尺寸 `viewWidth` 与 `viewHeight` 由底座精确反算 |
| `image_fraction` | 相对交付主图宽高的 `[0, 1)` 归一化小数（按 `floor(x × sourceRect.width)` 映射回源区域像素） |
| `client_pixels` | 从目标窗口原始客户区左上角起算的整数物理像素（点须落在本次截图覆盖范围内） |
| `normalized_1000` | 客户区闭区间 `0..1000` 归一化坐标（兼容经典 `computer` 工具集） |

```powershell
'{"computerId":"<任务>","operationId":"canvas-1","observationId":"<观察>","method":"input.click","params":{"x":400,"y":225,"coordinateSpace":"image_pixels","viewWidth":800,"viewHeight":450,"button":"left"},"after":{"mode":"image"}}' | & $ctl computer.act --stdin
```

CLI 默认将观察图片写入 `%LOCALAPPDATA%\AlongDesk\computer\<computerId>\`（约 2 分钟过期，关闭任务时清理）；也可在 `computer.observe` 传 `exportPath` 原子导出到指定 PNG 文件。

### 差分、标注与前后对比帧

```powershell
'{"computerId":"<任务>","mode":"both","diffFrom":"<上一观察>","annotate":true,"keyframes":true}' | & $ctl computer.observe --stdin
```

- `diffFrom`：与同一窗口仍在有效期内的上一观察对比。`tree.format: "delta"` 仅输出新增和变化节点（配合 `diff.tree` 的 `added / changed / moved / removedPreviousIndices`）；`diff.image` 在同源同尺寸下逐像素计算 `changedPixels` 与 `changedBounds`。
- `annotate: true`：额外生成带编号框的只读 `annotatedImage`（`labels` 映射至当次 `elementId`）。
- `keyframes: true`：生成左旧右新的只读对比拼图 `comparison`。所有动作坐标仍以当次未标注主图为准。

## 4. 提交单步动作或复合 `steps` 并核验回执

`computer.act` 必填 `computerId`、`operationId`，以及二选一的动作负载：
- **单步动作**：`method` + `params`；
- **复合动作序列**：`steps`（`1..16` 个 `{method, params, expect?}`，可选 `stepDelayMs: 0..2000`，默认 `40` 毫秒），支持在批内直接编排 `window.wait`（批内默认 `requireForeground: true`）与非破坏性 `element.wait`（保留当次观察的既有 `elementId`）。
  - 在 `scope: "desktop"` 下，Worker 通过三态接收者模型（`anchored` / `pending` / `unknown`）追踪键盘焦点，点击窗口后支持 150ms 有界激活收敛与重锚定；在 `scope: "desktop"` 与 `scope: "selected"` 下，`steps[].window.wait` 命中前台模态窗或文件对话框后均可自动锚定并交接焦点继续输入（`scope: "selected"` 下模态窗关闭后还会自动恢复原父窗口选中状态，无需因 `modal_active` 拆成多轮往返）；若出现未声明的意外焦点偏离，键盘输入立即以 `focus_changed` 停机。
  - 中途取消、接管或报错时，回执完整保留 `stepResults`、`completedSteps`、`haltedAtStep`、`haltStepDispatch` 与 `notSentFromStep`；顶层 `dispatch` 仅按实际产生副作用的步骤聚合。

每个新动作必须使用新的 `operationId`（相同 `operationId` + 相同请求体幂等返回在途或已完成回执；参数不同返回 `operation_conflict`）。

### 示例一：前置 `expect` + 后置 `after.check` 状态切换

```json
{
  "computerId": "<任务>",
  "operationId": "preview-on-1",
  "observationId": "<观察>",
  "method": "element.toggle",
  "params": { "elementId": "<控件>" },
  "expect": { "toggleState": "off" },
  "after": {
    "mode": "tree",
    "selector": { "automationId": "EnablePreview" },
    "check": { "toggleState": "on" }
  }
}
```

若执行点检测到开关在观察后已变为开启，Worker 返回 `dispatch: "not_sent"` 与 `result.alreadySatisfied: true`，避免误将其切回关闭。

### 示例二：触发按钮并等待新窗口出现

```json
{
  "computerId": "<任务>",
  "operationId": "open-report-1",
  "observationId": "<观察>",
  "method": "element.invoke",
  "params": { "elementId": "<打开报告按钮>" },
  "after": {
    "scope": "windows",
    "titleContains": "报告",
    "wait": { "method": "window.wait", "params": { "titleContains": "报告", "timeoutSeconds": 10 } },
    "check": { "titleContains": "报告" },
    "requireChange": true
  }
}
```

`after.waitResult` 记录等待命中，`after.windows` 返回最新窗口列表；`requireChange: true` 会对照动作前基线，确保并非此前早已存在的同名窗口，随后再用返回的 `windowId` 明确选窗。

### 支持的动作与前置条件

| `method` | 参数要点与观察要求 |
| --- | --- |
| `process.launch` | 无需观察。传 `executable` 绝对路径。外部应用默认以普通权限启动，将 `params.elevated` 设为 `true` 请求管理员权限。随包 DemoApp 必须开启此项。其他可选参数包括 `arguments`、`workingDirectory`、`profileName`、`profileRedirectTemp`、`redirectUserProfile`、`allowExistingInstance`、`captureOutput`、`waitSeconds` |
| `window.select` | 无需观察。传入枚举所得 `windowId` 切换并聚焦目标窗口 |
| `window.set` | 需有效观察。传 `state: "normal" \| "minimized" \| "maximized"` 或 `bounds: {x,y,width,height}` |
| `element.invoke / setValue / toggle / select / expand / collapse` | 需当次树中的 `elementId` 及对应 Pattern。`setValue` 传 `value`（编辑框替换文本，`ComboBox` 支持按选项名直接匹配选中）；`expand / collapse` 展开或折叠下拉框与树节点 |
| `input.type / press` | 需有效观察与正确焦点。`type` 传 `text` 注入 Unicode；`press` 传 `key`（如 `CTRL+S`）或 `scanCode`/`extended` |
| `input.click / hover / scroll` | 需含主图的观察与 `x, y`。`click` 可带 `button`、`count`、`durationMs`；`scroll` 传 `delta`（`+120` 向上一格） |
| `input.move / drag` | 需含主图的观察。`move` 传 `x, y`、`path` 或 `mode: "relative", dx, dy`；`drag` 传起点 `x, y` 加 `endX, endY` 或 `path`（`1..128` 点） |
| `input.keyDown / mouseDown` | 需有效观察（鼠标还需主图与坐标）。租约 `holdMs` 默认 `10000`（`1..120000`）；持有期可用新 `operationId` 加 `renew: true` 续期而不重发按下 |
| `input.keyUp / mouseUp` | 无需观察。释放当前任务实际持有的按键或鼠标键 |

完整键名与传输细节见[输入接口](input.zh-CN.md)。

### 输入期间的界面变化

例如在电子表格中编辑单元格：先确认当前单元格原值，发送 `F2` 进入编辑态，重新观察光标与选区后再用新 `observationId` 调用 `input.type`，提交后核对回读值。

- **批量低延迟文本注入**：`input.type` 在默认 `intervalMs: 0` 时将连续 UTF-16 字符分块批量注入 `SendInput`（遇到换行与制表符自动分段），在校验前台窗口、几何与可选 `expect.focused` 的同时大幅降低长文本耗时。
- **弹层容忍与模态焦点交接**：托管模式下，同线程关联弹层（如下拉列表 `ComboLBox`、工具提示动画）弹出或收起不会误报 `window_changed` / `stale_capture`；每次指针点击仍通过实时 `WindowFromPoint` 校验目标窗口或关联弹出面，被其他窗口遮挡时返回 `window_occluded`。若独立模态对话框成为前台窗口，可在同一 `steps` 批内用 `window.wait` 自动交接焦点并在对话框关闭后恢复父窗口。
- **`expect` 执行前断言**：
  - `expect.focused`（或 `steps[i].expect.focused`）：适用于 `input.type / press / keyDown`，可指定 `automationId`、`name`、`nameContains`、`controlType`、`className`、`editable` 中一项或多项（不匹配返回 `focus_changed` 且该步 `not_sent`）。
  - `expect.receiver`：`{windowId?, processId?, titleContains?, className?}` 核对实际接收窗口；键盘动作另可指定 `focusedElementId`。
  - UIA 写操作断言：可核对目标控件 `name`、`automationId`、`className`、`controlType`、`enabled`、`focused`、`value`、`selected`、`toggleState`。

### 后置观察与回执解读

`after` 支持与 `computer.observe` 相同的读取参数，并可附加 `wait`（`window.wait` 或 `element.wait`）、`check` 与 `requireChange: true`。当动作前 UIA 树因 `filter: "interactive"` 剪枝导致 `complete: false` 时，Host 会自动调用 Worker 非破坏性 `element.check` 在未剪枝原始树上核实基线，避免剪枝引发假阳性变化；若基线仍无法完备确认，则如实返回 `verification: "unknown"`（附 `verificationReason: "baseline_incomplete"`）。

每次调用返回 `ok: true` 后，请分别检查以下回执字段（通过 `computer.status` 查询时位于 `result.receipt`）：

| 字段 | 含义与处理建议 |
| --- | --- |
| `state` | `running`（仍在执行）或 `finished`（当前动作已结算） |
| `dispatch` | `not_sent`（未发出副作用输入）、`dispatched`（已派发）、`partial`（部分步骤或字符已发出）、`unknown`（在途结果待确认） |
| `result / error` | 单步结果或复合批处理进度（`totalSteps`、`completedSteps`、`haltedAtStep`、`haltStepDispatch`、`notSentFromStep`、`stepResults`）与错误信息 |
| `after.status` | `skipped`、`ok` 或 `error`（后置观察失败不会抹去已派发动作的真实结果） |
| `verification` | `matched`、`unmatched` 或 `unknown`（结合 `matchedBefore`、`matchedAfter` 与 `verificationReason` 判断状态变化） |
| `next` | 下一步建议：`computer.status`、`inspect_before_retry`、`check_result` 或 `continue` |

## 5. 超时恢复、人工接管与关闭任务

```powershell
'{"computerId":"<任务>","operationId":"preview-on-1"}' | & $ctl computer.status --stdin
'{"computerId":"<任务>","action":"cancel","operationId":"preview-on-1"}' | & $ctl computer.control --stdin
'{"computerId":"<任务>","action":"pause"}' | & $ctl computer.control --stdin
'{"computerId":"<任务>","action":"resume"}' | & $ctl computer.control --stdin
'{"computerId":"<任务>"}' | & $ctl computer.close --stdin
```

- **响应超时或中断**：先凭原 `operationId` 调用 `computer.status` 查回执，切勿为拿回图而盲目重发点击或输入；`dispatch: "dispatched"` 且 `after.status: "error"` 时仅需重新调用 `computer.observe`；`dispatch: "partial"` 时先观察当前文本/界面，仅补齐缺失部分。
- **人工接管**：调用 `pause` 释放输入并等待用户操作；人工接管期间不要强行 `resume`，待用户完成后再恢复、重新列窗与观察。
- **关闭任务与按基线完整回收**：完成工作后先调用 `computer.close`，确认 `state: "closed"`、`stopped: true`、`inputReleased: true`、`applicationsPreserved: true`（关闭自动化不会注销子会话或杀死业务程序）。Host 内存保留最近 16 条已完成动作回执。
  - 若任务开始前用户已打开子桌面（或需要保留子桌面程序供用户继续查看），执行完 `computer.close` 即可结束，不要注销用户会话。
  - 仅在任务获准清理临时桌面时，用 `session.status` 核对 `sessionRoute`、`childSessionId` 和 `sessionGeneration`。先 `session.logoff`，确认登录结束后再退出由本任务启动的 Host。Full 存活时 `host.quit` 返回 `full_session_active`。`system.inspect` 的 RDP 子会话字段不能证明 Full 已注销。

## 6. MCP 托管入口（`--toolset agent`）

启动 `alongdesk-mcp.exe --toolset agent` 可通过标准 stdio MCP 使用 10 个工具。其中 6 个托管工具为 `computer_open`、`computer_status`、`computer_observe`、`computer_act`、`computer_control`、`computer_close`。JSON 参数与上述 CLI 一致。返回的首个 `content` 块为 JSON 文本，存在截图时主图位于第一个 `type: "image"` 块，其后可选跟随标注图与前后对比拼图。

Host 另提供独立于任务的 `recording_sources`、`recording_start`、`recording_status` 和 `recording_stop`。断开 MCP 连接时会自动回收其持有的托管任务。Worker 退出后录制仍会继续，可调用 `recording_stop` 完成封尾并取得文件路径。详见[录制工具](mcp-computer-use.zh-CN.md#所有工具集均可使用的录制功能)。

## 7. 常见错误速查

| 错误码 | 处理方式 |
| --- | --- |
| `host_not_running / not_ready / version_mismatch` | 检查同包版本、宿主交互桌面（`host.start`）与子会话就绪状态 |
| `busy / paused / computer_unavailable / session_changed` | 查询当前占用与接管状态，核对 `computerId` 与会话实例，不强行抢占既有任务 |
| `stale_observation / stale_capture / stale_element / image_required` | 重新调用 `computer.observe` 获取最新树或主图（指针操作需 `mode: "image"` 或 `"both"`） |
| `focus_changed / window_changed / modal_active / window_occluded` | 重新列窗核查弹窗、遮挡与焦点，明确重选窗口或在批内通过 `window.wait` 交接模态窗 |
| `outside_observation / invalid_request` | 核对 `coordinateSpace`、`viewWidth/viewHeight`、裁剪区域与参数类型 |
| `precondition_failed / ambiguous_element / element_search_incomplete` | 观察最新控件状态，补充 `ancestor` / `className` / `automationId` 缩小选择器范围 |
| `capture_too_large / invalid_capture / attachment_unavailable / attachment_expired` | 缩小截图区域或限制 `maxWidth`，检查临时目录读写权限与观察有效期 |
| `timeout / operation_conflict / receipt_unavailable` | 凭原 `operationId` 与当前界面实际状态核实结果后再决定下一步 |
