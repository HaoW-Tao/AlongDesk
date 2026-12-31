# MCP Server 与 Computer Use 接入指南

[English](mcp-computer-use.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [通用 Agent 接入](computer-agent.zh-CN.md) · [Agent 技能说明](../SKILL.md)

使用观察图像中的坐标，排除等比黑边和窗口偏移。`route:"full"` 下旧请求 `transport:"rdp"` 经 Seat 执行（`effectiveTransport:"sendInput"`）。重试前检查回执。`desktop_viewer` 通过 `viewer.set` 开启人工捕获，相当于在聚焦的 GPU 预览按 Ctrl+Alt+M。Esc 退出。

`desktop_click`、`desktop_drag` 和托管鼠标动作支持 `button` 值 `left/right/middle/x1/x2`。横滚用 `horizontal:true`。`computer` 工具支持 `x1_click`、`x2_click`、`mouse_down`、`mouse_up`、`drag`，后三者可指定 `button`。仅应用户明确要求用 `desktop_viewer` 的 `action:"set"` 和 `relativeMouse:true` 打开人工捕获，按 Esc 释放。

`alongdesk-mcp.exe` 使用标准 MCP stdio（JSON-RPC 2.0）通信，与主程序共用发行包内的 `runtime/`。服务同时兼容 `2025-11-25` 初始化握手协议与 `2026-07-28` 无状态逐请求协议。

`agent` 中的 `computer_open` 和 `all` 中的 `desktop_host_start` 均可传 `route`（`rdp` 或 `full`）。操作前检查 `sessionRoute`。两条路线共用工具名。

| 使用场景 | 工具集参数 | 控制范围 |
| --- | --- | --- |
| 让通用 AI Agent 在主会话操作子桌面 | `--toolset agent` | 共 **10 个工具**，其中 6 个用于 Host 托管自动化，4 个用于录制 |
| 沿用细粒度语义或单工具接入 | `all`（默认）、`semantic` 或 `computer` | 分别提供 **31**、**30**、**14** 个工具，均包含相同的 4 个录制工具。当前 MCP 进程直接持有自动化 Worker |

同一时刻一个子桌面仅由一个自动化 Worker 驱动，启动第二个 Worker 会返回 `busy`。录制可以和托管或直连自动化并行。不支持 MCP 的宿主可按 [SKILL.md](../SKILL.md) 与[通用 Agent 接入](computer-agent.zh-CN.md)直接调用 `alongdeskctl.exe`。

## 1. 启动参数（`alongdesk-mcp.exe`）

```powershell
.\alongdesk-mcp.exe [--host-session ID] [--worker PATH] [--allow-exe EXE]... [--allow-any-exe] [--default-transport sendInput|rdp] [--input-method preserve|plainLayout|ID] [--no-lock-input-method] [--toolset all|semantic|computer|agent]
```

| 参数 | 默认值 | 说明 |
| :--- | :--- | :--- |
| `--host-session <id>` | 调用进程当前会话号 | 宿主所在主交互会话编号（须与宿主同 Windows 账户） |
| `--worker <path>` | 自动探测同目录 `alongdesk-worker.exe` | 显式指定 Worker 路径（仅经典工具集使用） |
| `--allow-exe <path>` | — | 可重复传入允许操作的目标 EXE 路径 |
| `--allow-any-exe` | 未传 `--allow-exe` 时默认开启 | 允许操作子会话内任意应用（需宿主开启 `allowUnrestrictedWorker: true`） |
| `--default-transport` | `sendInput` | `sendInput`（常规桌面/Unicode 文字）或 `rdp`（扫描码键鼠与绝对坐标） |
| `--input-method` | `preserve` | 经典工具集启动 Worker 时可选锁定 `plainLayout` 或指定输入法 ID |
| `--no-lock-input-method` | 默认锁定（`true`） | 与 `--input-method` 配合，仅单次切换而不周期重锁 |
| `--toolset` | `all` | `agent`、`all`、`semantic` 或 `computer` |

注：`--toolset agent` 由 Host 统一托管 Worker 生命周期与 `plainLayout` 键盘保护，进程启动时不接受 `--worker`、`--input-method` 或 `--no-lock-input-method`。

## 2. MCP 客户端配置（`mcpServers`）

### 推荐使用托管 Agent 工具集（10 个工具）

可先在本机执行 `alongdeskctl.exe computer.describe` 查看实际程序路径，再按宿主格式配置：

```json
{
  "mcpServers": {
    "alongdesk": {
      "command": "D:\\AlongDesk\\alongdesk-mcp.exe",
      "args": ["--toolset", "agent"]
    }
  }
}
```

### 完整经典工具集（31 个工具）

```json
{
  "mcpServers": {
    "alongdesk": {
      "command": "D:\\AlongDesk\\alongdesk-mcp.exe",
      "args": ["--allow-any-exe"]
    }
  }
}
```

### 游戏 / 扫描码 / 纯英文键盘预设

```json
{
  "mcpServers": {
    "alongdesk-game": {
      "command": "D:\\AlongDesk\\alongdesk-mcp.exe",
      "args": [
        "--allow-any-exe",
        "--default-transport", "rdp",
        "--input-method", "plainLayout"
      ]
    }
  }
}
```

## 3. 使用 `--toolset agent`

| 工具 | 参数与用途 |
| --- | --- |
| `computer_status` | 空参数查询 Host 可用性与 `computerFeatures`，或执行 `probe: "host_image"` / `"image"` 读图探测；传入 `computerId` 或 `openRequestId` 查询任务状态、`inputMethodGuard` 及指定 `operationId` 的回执 |
| `computer_open` | 必填唯一 `openRequestId`；可选 `allowedExecutables`（省略默认开放整个子桌面）、`defaultTransport`、`inputMethod`（默认 `"plainLayout"`，关闭任务自动还原；需中文输入法组词时传 `"preserve"`）、`idleSeconds`（`30..86400`）与 `timeoutSeconds`（`5..180`）。冷启动宿主时自动以 `--view-only` 启动，自动化期间同步锁定查看窗防误触 |
| `computer_observe` | 必填 `computerId`。支持 `scope: "desktop"` 全子桌面抓图、`scope: "windows"` 枚举窗口、以及选窗后 `scope: "selected"`（`mode: "auto"|"tree"|"image"|"both"`）读取剪枝 UIA 控件树或截图，返回 `observationId` |
| `computer_act` | 必填 `computerId` 与唯一 `operationId`，支持单步 `method` + `params` 或复合序列 `steps`（`1..16` 步，支持批内 `window.wait` 模态弹窗平滑交接、`element.wait`、`expect.receiver`、`expect.focused` 与断点回执），配合 `observationId` 与可选 `after` |
| `computer_control` | 传 `computerId` 与 `action: "pause"|"resume"|"cancel"`（取消需附带在途 `operationId`） |
| `computer_close` | 关闭 `computerId`，释放输入、还原原输入法与查看窗状态，保留子桌面运行中的应用；若为临时冷启动测试会话，请继续通过 `alongdeskctl` 先调用 `session.logoff` 再调用 `host.quit` 完整清理 |

### 所有工具集均可使用的录制功能

以下工具直接调用 Host，无须启动 Worker 或传入 `desktopId`、`computerId`。伴随会话就绪后即可枚举录制源和开始录制。录制内容可能包含敏感画面与按键，须经用户授权后使用。

| 工具 | Host RPC | 用法 |
| --- | --- | --- |
| `recording_sources` | `recording.sources` | 传 `{}` 列出整屏源及可见且未最小化的窗口。单窗录制时将返回的 `windowId` 传给 `target`。 |
| `recording_start` | `recording.start` | 传 `{}` 默认以 60 FPS 录制子桌面整屏，保留原始尺寸并录入鼠标指针。可选 `target`（`"desktop"` 或窗口 ID）、整数 `fps`（1–240）、`maxHeight`（0 或正偶数）、`captureCursor`、`outputDirectory` 与 `note`。 |
| `recording_status` | `recording.status` | 传 `{}` 查询活动标记 `active`、`current` 中的实时时长、帧数与事件数，以及最近一次录制摘要 `last`。 |
| `recording_stop` | `recording.stop` | 传 `{}` 完成视频封尾、时间戳与 SQLite 索引校验。检查 `status`，完成后可通过 `files` 打开录制产物和本地复盘页面。 |

单窗失焦时画面继续录制，只有目标窗口或同进程关联弹窗位于前台时才采集输入。输入事件来源分为 `manual`、`automation` 和 `session`。暂停自动化、人工接管或关闭 Worker 均可继续录制。断开、注销子会话或退出 Host 前，Host 会自动停止并完成封尾。独立的 `desktop_recorder` 工具控制 Worker 的内存步骤记录器。

### 读图通路校验

Host 运行时可调用 `computer_status` 并传 `{"probe": "host_image"}`（离线时传 `{"probe": "image"}`）生成带蓝色圆与四位数字的测试 PNG。识别数字与圆心在整图中的相对比例 `(x, y)` 后，再次调用 `computer_status` 传回相同 `probe`、`probeId` 与 `answer: { code, x, y }`，核对 `passed: true`。

### 典型调用序列

```jsonl
{"name":"computer_open","arguments":{"openRequestId":"task-01"}}
{"name":"computer_observe","arguments":{"computerId":"c1","scope":"windows"}}
{"name":"computer_act","arguments":{"computerId":"c1","operationId":"sel-1","method":"window.select","params":{"windowId":"w1"},"after":{"mode":"auto"}}}
{"name":"computer_act","arguments":{"computerId":"c1","operationId":"act-1","observationId":"o1","steps":[{"method":"element.setValue","params":{"elementId":"e1","value":"Enterprise"}},{"method":"input.press","params":{"key":"ENTER"}}],"after":{"mode":"tree"}}}
{"name":"computer_close","arguments":{"computerId":"c1"}}
```

完整动作参数、`expect.focused` / `expect.receiver` 校验、`diffFrom` / `annotate` / `keyframes` 差分对比及中断恢复规则详见[通用 Agent 接入](computer-agent.zh-CN.md)。

## 4. 两代 MCP stdio 协议

- **旧版握手（`2025-11-25`）**：依次发送 `initialize` → `notifications/initialized` → `tools/list` → `tools/call`。
- **现代逐请求协议（`2026-07-28`）**：每条请求直接携带 `_meta` 版本与客户端能力：

```jsonl
{"jsonrpc":"2.0","id":1,"method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}
{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}
```

工具回包的首个 `content` 块为 JSON 文本，产生截图时紧随标准 `image/png` 图片块。发送 `notifications/cancelled` 可取消正在执行的 `computer_act`。关闭 stdin 后会自动清理该连接持有的任务。

## 5. 经典工具集（`all`、`semantic`、`computer`）

1. **检查或拉起宿主**：调用 `desktop_status`；若未启动或 `hostDesktopInteractive: false`，调用 `desktop_host_start`（`{"connect": true, "hidden": false, "waitReady": true}`）。
2. **启动直连 Worker**：调用 `desktop_start`（服务端自动缓存 `desktopId`、`clientBounds` 与最近一次 `captureId`）。
3. **启动或选择窗口**：调用 `desktop_launch`、`desktop_windows` / `desktop_wait_window`，再调用 `desktop_select`（或 `computer` 的 `select_window`）。
4. **交互执行**：
   - **结构化界面**：`desktop_elements`（`list` / `find` / `wait` / `get`）+ `desktop_element_act`（`invoke` / `setValue` / `toggle` / `select` / `expand` / `collapse`，其中 `ComboBox` 支持 `setValue` 直接按文本选定项）。
   - **自绘画布 / 游戏 / DirectX**：统一 `computer` 工具（支持 `screenshot`、`left_click`、`right_click`、`double_click`、`triple_click`、`mouse_move`、`left_click_drag`、`left_mouse_down/up`、`scroll`、`type`、`key`、`hold_key`、`wait`），支持 `image_pixels`、`client_pixels`、`normalized_1000` 坐标与 `observeAfterMs`（`0..5000`）单回合动作后自动回图。
5. **退出清理**：调用 `desktop_stop`（或关闭 stdin）停止 Worker 并释放输入，保留子会话应用。

## 6. 全部 26 个语义化 `desktop_*` 工具

| 工具 | 映射方法 | 说明 |
| :--- | :--- | :--- |
| `desktop_host_start` | `host.start` | 从隔离桌面或无宿主环境拉起交互桌面 Host（`connect`、`hidden`、`viewOnly`、`waitReady`） |
| `desktop_status` | `session.status` | 查询宿主、子会话、查看窗、音频采样与 Worker 状态 |
| `desktop_viewer` | `viewer.get/set/show/hide` | 控制 `normal / pip / ghost` 模式、`opacity`、`clickThrough`、`crop`、`summonToCurrentDesktop`、`takeover`、`relativeMouse` |
| `desktop_input_method` | `inputMethod.list/set` | 查询或锁定子桌面键盘布局/输入法（`plainLayout`、`none`、`locked`、`scope`、`clear`） |
| `desktop_start` / `desktop_stop` | `worker.start/stop` | 启动或停止直连管道 Worker |
| `desktop_pause` / `desktop_resume` | `worker.pause/resume` | 暂停自动化供人工接管或显式恢复 |
| `desktop_windows` / `desktop_wait_window` | `window.list/wait` | 枚举可见窗口或最长等待 90 秒匹配窗口出现 |
| `desktop_select` / `desktop_window_set` | `window.select/set` | 选择并聚焦窗口，或调整 `normal/minimized/maximized` 状态与 `bounds` |
| `desktop_capture` | `window.capture` | 截取 `screen` 或 `window` PNG（可选 `clientOnly: true` 裁切客户区） |
| `desktop_click` / `move` / `drag` / `scroll` | `input.*` | 像素坐标指针操作，自动复用最新 `captureId`，支持 `keepCapture` 与 `transport` |
| `desktop_text` / `key` / `key_hold` | `input.type/press/keyDown/keyUp` | Unicode 文本输入、组合键/扫描码按键与跨调用持键 |
| `desktop_elements` | `element.list/find/wait/get` | 批量缓存 UIA 查询（`selector`、`maxNodes`、`maxDepth`） |
| `desktop_element_act` | `element.invoke/setValue/toggle/select/expand/collapse` | 执行 UIA 控件模式操作 |
| `desktop_clipboard` | `clipboard.get/set` | 读写子会话 Unicode 文本剪贴板 |
| `desktop_launch` | `process.launch` | 启动应用，支持 `profileName` 配置目录隔离、`elevated`、`allowExistingInstance` |
| `desktop_recorder` | `recorder.status/set/clear/export` | 控制动作回放记录器并导出含离线 `viewer.html` 的排障 ZIP |
| `desktop_audio` | `audio.status/sample` | 静默采样检测子会话音频峰值、RMS、频段能量及可选 WAV |
