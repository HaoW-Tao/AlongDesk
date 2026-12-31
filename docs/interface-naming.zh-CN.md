# 接口命名约定

[English](interface-naming.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [Host 与命令行接口](interfaces.zh-CN.md) · [Worker 接口说明](executor-interface.zh-CN.md)

## 路线和传输命名

- `host.start`、`session.connect` 和 `computer.open` 接受 `route`（`rdp` 或 `full`）。`sessionRoute` 在设置中是首选路线，在状态中是实际路线。`host.capabilities.sessionRoutes` 列出选项。`fullSession` 返回 `installed`、`supported`、`automation`。Full 登录存活时 `host.quit` 返回 `full_session_active`。
- `rdpRefreshHz`、`fullRefreshHz`、`fullCaptureMode`、`fullAudioMode`、`fullKeepAudio`、`fullRecoverAudioOnExit` 属于 `settings.set`（同时兼容 `rdpFrameIntervalMs`）。`display.set.refreshHz` 请求运行期刷新率（支持预设或自定义正整数 `Hz`）。`viewer.benchmark.fps` 设置内置滚动测试源帧率，Full 排除 RDP 和省电档。`viewer.get` 与 `viewer.set` 提供 `relativeMouse`。
- `transport` 选择输入传输方式。Full 下请求 `transport:"rdp"` 会返回 `effectiveTransport:"sendInput"`。`previewGeneration` 变化时，登录实例的 `sessionGeneration` 保持不变。见[参数与默认值](interfaces.zh-CN.md)。
- `session.status.fullAudioRebindRequired` 反映当前 WinPcmFork 绑定，`fullAudioStatus` 表示上次退出检查结果。`audioPlugin.status.legacyInstalled` 保留别名 `legacy`。
- 本机探针为 `diagnostic.check` 和 `audioPlugin.status`。`diagnostic.repair`、`diagnostic.restore`、`audioPlugin.reset` 和 `audioPlugin.uninstall` 需要本机管理员 CLI 和 `confirm:true`。

- `session.connect.fullAudioMode` 只覆盖一次登录，`session.status.appliedFullAudioMode` 表示实际模式。`display.pending` 区分等待应用和 `modeMatched:false` 的实际偏差。
- API 错误使用 `diagnosticCode` 和 `diagnosticStage`，会话状态使用 `connectionFailure.code` 和 `connectionFailure.stage`，诊断报告使用 `issues[].code` 及 `remediations[].id`。这些标识跨语言稳定。`recoveryCode` 和 `recoveryDomain` 指明未完成的恢复操作。`diagnosticVersion` 单独标识诊断报告版本。

适用 AlongDesk 1.0.1（协议 `0.9`）。命名的目标是让调用方仅凭名称即可判断操作对象与作用范围，避免同义别名。

## 命名规则

1. 方法统一采用 `单数对象.动作`（`singularObject.action`），如 `window.list`、`input.type`。对象按被操作的实体命名，不绑定特定大模型或下游业务名。
2. `viewer` 固定指主桌面中的宿主查看窗口；`window` 固定指子桌面内的目标应用窗口，二者不混用。
3. 枚举集合用 `list`，读取属性用 `get`，修改属性用 `set`，生命周期快照用 `status`，有界轮询等待用 `wait`。
4. 输入动作用 `click`、`hover`、`type`、`press`、`scroll`、`drag`、`move`、`keyDown`、`keyUp`、`mouseDown`、`mouseUp`。`type` 输入确定文本，`press` 发送物理按键或组合键；输入通道通过 `transport`（`"sendInput"` 或 `"rdp"`）选择，不另设 `rdp.*` 或 `hid.*` 方法别名。
5. 请求用 `method` 指定方法，参数统一放在 `params` 对象内，字段使用 `lowerCamelCase`，错误码使用 `snake_case`，响应信封统一为 `id`、`ok`、`result`、`error`。
6. 新增能力优先通过既有方法的明确参数扩展，仅在操作对象或生命周期不同时新增方法。

## 命名空间与接收端

| 对象 | 方法 | 实际接收端 |
| --- | --- | --- |
| `computer` | `describe` | CLI 本地离线能力发现与合成读图探针 |
| `computer` | `open / status / observe / act / control / close` | 主会话 CLI 或 MCP `computer_*` → Host 托管层（见[通用 Agent 接入](computer-agent.zh-CN.md)） |
| `session` | `status / connect / disconnect / logoff` | Host |
| `session` | `wait` | `alongdeskctl` 通过 `session.status` 轮询的辅助方法 |
| `inputMethod` | `list / set` | Host（在当前子桌面内查询或锁定输入法/键盘布局，不改动主桌面默认设置） |
| `viewer` | `show / hide / get / set / benchmark` | Host 查看窗口（`normal / pip / ghost` 模式、裁切、跨虚拟桌面召唤与接管） |
| `recording` | `sources / start / status / stop` | Host 管理的子会话画面与键鼠同步录制 |
| `display` | `set` | Host（调整子会话分辨率或查看缩放） |
| `profile` | `list / delete` | Host 应用隔离配置目录管理 |
| `host` | `capabilities / quit`（`host.start` 为本地命令） | Host（`host.start` 负责将宿主拉起至 `WinSta0\Default` 交互桌面） |
| `worker` | `bridge` | `alongdeskctl worker.bridge` 常驻 stdio JSON-RPC 直连桥 |
| `worker` | `status / pause / resume / cancel / stop` | Host（管理已登记 Worker）或 Worker 直连管道 |
| `worker` | `register / unregister` | 子会话组件向 Host 登记与注销的内部接口 |
| `frame` | `start / status / stop` | Worker WGC 零拷贝共享内存视频流 |
| `recorder` | `status / set / clear / export` | Worker 动作回放记录器 |
| `audio` | `status / sample` | Worker 子会话 WASAPI 静音音频采样 |
| `settings` | `get / set` | Host |
| `process` | `launch / get / wait` | Host 或 Worker 统一进程启动与跟踪 |
| `application` | `list / terminate` | Host 按可执行文件路径分组的子桌面应用管理 |
| `event` | `read` | Host 有界状态事件读取 |
| `message` | `send / receive / ack` | Host 主子会话双向消息队列 |
| `startup` | `restore` | Host 登录启动项恢复 |
| `system` | `inspect` | CLI 本地只读环境检查 |
| `audioPlugin` | `status / reset / uninstall` | 本机 CLI，写入需管理员确认 |
| `diagnostic` | `check / repair / restore / export` | 本地 CLI 检查、管理员确认修复与还原、脱敏诊断包导出 |
| `window` | `list / wait / select / get / set / capture` | Worker |
| `element` | `list / get / find / check / wait` | Worker UIA 控件查询 |
| `element` | `invoke / setValue / toggle / select / expand / collapse` | Worker UIA 控件操作 |
| `clipboard` | `get / set` | Worker 子会话文本剪贴板 |
| `input` | `click / hover / type / press / scroll / drag / move / keyDown / keyUp / mouseDown / mouseUp` | Worker（`input.forward` 为 Worker → Host 内部转发接口，目标为 RDP 或 Full Seat） |

## 产品与运行标识

| 范围 | 唯一名称 |
| --- | --- |
| 品牌名称 | 伴随桌面 / AlongDesk |
| 解决方案与命名空间 | `AlongDesk.sln` / `AlongDesk` |
| 可执行程序 | `AlongDesk.exe` / `alongdeskctl.exe` / `alongdesk-worker.exe` / `alongdesk-mcp.exe` |
| 公共 .NET 客户端 | `AlongDesk.Client.dll`（入口 `AlongDesk.AlongDeskClient`） |
| Python 客户端辅助类 | `examples/alongdesk_client.py` 中的 `AlongDeskClient`、`AlongDeskWorkerBridge`、`AlongDeskFrameReader` |
| Host 命名管道 | `AlongDesk-<用户 SID>-<主会话编号>` |
| Worker 直连管道 | `AlongDesk-Worker-<用户 SID>-<workerId>`（回退中继通道 `alongdesk-<workerId>`） |
| 本地运行数据目录 | `%LOCALAPPDATA%\AlongDesk` |

## 身份与时间字段

- `openRequestId` 与 `operationId`：由调用方生成的幂等标识，分别用于打开托管任务与提交动作。
- `computerId` 与 `observationId`：Host 维护的任务句柄与当前有效观察标识（`captureId` 与 `desktopId` 供底层直连 Worker 调用方使用）。
- `instanceId`：单次 Host 进程运行实例标识。
- `hostSessionId` / `childSessionId` / `sessionId`：Windows 数字会话 ID，须当次动态读取。
- `windowId`：由 `HWND:PID:进程启动Ticks` 组成的复合窗口身份。
- `processToken`：`process.launch` 返回的进程跟踪令牌（`processStartedAt` 为 UTC ticks；`capturedAt`、`deadline`、`releaseAt`、`expiresAt` 为 ISO-8601 UTC 时间戳，租约到期判断采用单调时钟）。
- `elementId`：单轮 UIA 观察生成的控件引用，在写操作、换窗或暂停恢复后自动失效。

时长参数均显式注明单位后缀（如 `timeoutSeconds`、`durationMs`）。类型化 SDK 映射详见 [C# 客户端与示例](client-quickstart.zh-CN.md)。
