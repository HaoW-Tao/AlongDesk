# 命令行与 JSON 接口

[English](interfaces.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [Worker 接口说明](executor-interface.zh-CN.md) · [命名约定](interface-naming.zh-CN.md)

## 屏幕与键鼠同步录制

以下四个 Host 方法从主会话调用，支持 `alongdeskctl` 直连、`worker.bridge` 和[客户端 SDK](client-quickstart.zh-CN.md)。Host 在已就绪的 RDP 或 Full 子会话中以管理员身份枚举录制源和执行采集。每个 Host 同时管理一条录制，采集进程独立运行。子会话 PATH 需要能找到本机的 `ffmpeg.exe` 与 `ffprobe.exe`。原有 Worker 步骤记录器 `recorder.*` 仍独立工作。

| 方法 | 请求与结果 |
| --- | --- |
| `recording.sources` | 返回 `desktop` 和 `windows[]`。可见且未最小化的顶层窗口包含 `windowId`、`title`、`processId`、`executable`、`bounds`、`clientBounds`。窗口 ID 可与 Worker 通用。 |
| `recording.start` | 所有参数都可省略。`target` 默认为 `"desktop"`，也可传窗口 ID。`fps` 默认 60，支持整数 1–240。`maxHeight` 默认 0 表示原始尺寸，或传正偶数作为上限。等比缩小、宽高取偶数，小画面不放大。`captureCursor` 默认 true。`outputDirectory` 默认 `%LOCALAPPDATA%\AlongDesk\recordings`。`note` 为可选备注。首帧到达后返回录制快照。 |
| `recording.status` | 返回 `active`、当前录制 `current`、本次 Host 最近完成的录制 `last` 及 `error`。快照包含 `status`、`durationSeconds`、`frames`、`repeats`、`events`。 |
| `recording.stop` | 等待编码结束，建立 SQLite 索引并核对行数，再校验逐包 PTS 和总帧数。返回完成快照，含 `directory` 和文件名到绝对路径的 `files` 映射。 |

```powershell
.\alongdeskctl.exe recording.sources
.\alongdeskctl.exe recording.start --json '{"fps":37,"maxHeight":720,"captureCursor":false,"note":"复盘"}'
.\alongdeskctl.exe recording.status
.\alongdeskctl.exe recording.stop
```

Host 在断开、注销或退出前完成录制收尾。关面板、隐藏查看窗、暂停接管或关闭自动化客户端都不会结束录制。源关闭或尺寸改变时自动收尾，`reason` 为 `source_closed` 或 `source_resized`。重复开始返回 `recording_active`，无活动录制时停止返回 `recording_inactive`。

`recording.stop` 返回 `status:"completed"` 表示视频和索引核验通过。`focus` 可能只记录初始状态。两者都不能证明键鼠事件完整，需对照实际操作逐条核验 `inputs.jsonl` 中的按放顺序、数量和来源。

### 文件与时钟

每次录制创建独立时间戳目录。WGC 采集子会话整屏或窗口，以首帧对应的 QPC 时刻为原点。D3D11 在 GPU 上把 BGRA 转为 NV12。FFmpeg 首选 `h264_nvenc`，编码探测失败时使用 `libx264` 和 YUV 4:2:0，输出无文字叠加的恒帧率 H.264 视频。

- `video.mp4` 保存视频。`session.json` 包含 `schema`、`note`、`mode`、`target`、`fps`、`captureCursor`、`sourceSize`、`videoSize`、`encoder`、`firstFrameQpcNs`、`stopQpcNs`、`frames`、`repeats`、`events`、`status`。
- `frames.csv` 列为 `frame_id,pts_ns,capture_ns,repeat`。帧号从 0 开始，时间以相对首帧的纳秒数表示。静止时重复最近可用画面。每帧覆盖半开区间 `[pts_ns, end_ns)`，最后一帧截止于停止时刻。
- `inputs.jsonl` 每行含 `id`、`t_ns`、`frame_id`、`source`、`action`，并按需记录键码、扫描码、按钮、滚轮、位移与坐标。`x,y` 为视频像素，`screen_x,screen_y` 为子桌面屏幕像素，`inside` 表示是否在源内。整屏仅记录子会话输入。单窗要求目标或其同进程所属弹窗位于前台。失焦写 `blur`，清空按住状态并暂停输入记录，重获前台写 `focus`，期间画面继续。
- `manual` 表示查看器人工操作及接管，`automation` 表示 Worker 自动化（含 RDP、Seat 和 Unicode），`session` 表示会话内事件。原生 RDP 不带逐事件来源标签，采集端按 Host 分发记录匹配，未匹配的原生输入根据查看器是否可交互归类。输入日志可能包含键入内容。
- `actions.jsonl` 按帧记录 `before`、累计 `dx,dy`、`cursor_end` 与状态变化 `actions`。`recording.db` 包含 SQLite 的 `frames` 和 `events` 表及事件索引 `(frame_id,id)`。可用 `SELECT source,action,t_ns FROM events WHERE frame_id=42 ORDER BY id;` 查询。
- `transcript.md` 按时间聚合动作。将 `review.html` 与 `review.js` 和视频放在一起，直接打开网页即可[离线回看](usage.zh-CN.md)。

### 显示与鼠标控制

Full 的 `display.set` 接受 `width` 640–8192、`height` 480–8192 和任意正整数 `refreshHz`（支持常用预设或自定义 `Hz`）。`live:true` 时 Seat 向系统请求该模式并回读。请对照 `display.actualWidth`、`actualHeight`、`actualRefreshHz`（及 `display.modeMatched`）和请求值。调整时仅重建预览，`sessionGeneration` 不变，Worker 持续运行。坐标操作前重新观察。

GPU 预览将桌面或裁切区域等比居中并留黑边，`smartSizing:false` 时按原始像素显示。子端识别本会话显示器，Host 优先使用同一硬件 LUID，随后尝试双方可用显卡上的 WGC。共享纹理均不可用时 Full 可用限帧的 WGC 内存传输，显式指定 Full DXGI 档则直接报错。RDP 可回退 ActiveX。检查 `preview.previewGeneration`、`cpuFallback`、`fallback` 和 `path`，Full 无画面时为 `none`。内部握手与 `ADFRM001` 独立。

Full 登录存活时，`session.status.display.modeMatched` 比较请求的宽、高和刷新率与 Windows 回读值，其他情况为 null。即使 `display.set` 调用成功，该字段仍可能为 false。部分系统在一次登录期间只提供一种显示模式，应继续使用实际尺寸。可先保存偏好，在下次新登录时尝试其他模式。断开后重新附着会沿用原登录。

GPU 首帧后，`preview.outputLuid`、`captureLuid` 和 `viewerLuid` 分别标识显示器所属、采集和渲染适配器，值为 16 位十六进制字符串，不可用时为 null。仅在同一次系统启动内比较。核对 `path:"gpu"`、非空的 `activeMode` 和大于零的 `presentedFrames`。`session.full_exit` 事件在收到 Broker 结果时通过 `data.result.confirmed` 标明注销是否确认，`data.audio` 为主桌面声音检查结果。

`viewer.set {"relativeMouse":true}` 要求可交互的 GPU 预览已聚焦并显示首帧。`viewer.get.relativeMouse` 默认 false。按 Esc 或 Ctrl+Alt+M 释放光标。见[人工操作](usage.zh-CN.md)。

适用 AlongDesk 1.0.1（`protocolVersion: "0.9"`）。Host、Worker、CLI、MCP 与 Client SDK 须使用同一版本配套构建。本文说明 Host RPC 与 `alongdeskctl`；Worker 方法见[执行器接口](executor-interface.zh-CN.md)，命名规则见[命名约定](interface-naming.zh-CN.md)。

`host.capabilities.sessionRoutes` 列出两条路线。`session.status.sessionGeneration` 标识一次登录，重建预览不会改变它。指定会话时可随 `sessionId` 传入该值，防止 Windows 编号复用（`session_changed`）。请把原应用记录完整传给 `application.terminate`。Host 进程令牌绑定本次登录。应用管理排除 Seat 及 Full 受保护运行目录。RDP 指针助手和 Full Seat 均在各自子会话内以管理员身份运行。计划任务未能启动 AlongDesk 辅助进程时，Full Seat 可在同一子会话内以相同权限代为启动。

`session.status.sessionRoute` 返回当前选择的 `rdp`（默认）或 `full`。`host.start`、`session.connect` 和 `computer.open` 均可传 `route`，省略时沿用当前路线。`host.capabilities.fullSession` 返回 `installed`、`supported`（控制台与 Windows 导出）和 `automation:true`。开始自动化前请核对路线。[两种会话](session-routes.zh-CN.md)

`--route full` 与 `--full` 临时选择 Full，`--route rdp` 选择 RDP。已有 Host 时唤醒原窗口。需先注销当前桌面才能切换路线（`session_route_busy`）。`session.disconnect` 保留 Full 登录，`session.connect` 可重新附着。`viewer.hide`、`viewer.show`、画中画、穿透和裁切只影响预览。`session.logoff` 会关闭所有应用。Full 存活时 `host.quit` 返回 `full_session_active`。未确认注销（`full_logoff_unconfirmed`）时，请先检查 Windows 会话。

通过 `settings.set` 保存 `sessionRoute`（`rdp` 或 `full`）、`fullRefreshHz`（常用预设或自定义正整数 `Hz`，默认 `144`）、`rdpRefreshHz`（`0` 为系统默认，或常用预设/自定义正整数 `Hz`）、`fullCaptureMode`（`auto`、`dxgi`、`dxgiSync`、`wgc`）、`fullAudioMode`（`relay` 或 `native`）、`fullKeepAudio`（默认 false）和 `fullRecoverAudioOnExit`（默认 true）。自动模式先尝试 DXGI，失败后使用 WGC。Full 在未连接时将 `desktopWidth`、`desktopHeight` 和 `fullRefreshHz` 用于下次登录，已就绪时保存会请求在线调整。运行期请求也可用 `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`，省略 `live` 则等下次连接。部分系统在单次登录期内可能保留当前显示模式（`display.modeMatched: false`）。`session.status.fullDisplay` 返回实际的 `width`、`height`、`refreshHz`、`originX`、`originY` 和 `orientation`。`fullAudioStatus` 返回上次退出时的测量状态。

Full 需要 Windows 密码，空密码账户会收到 `full_password_required`，可切回 RDP。两条路线共用 `%LOCALAPPDATA%\AlongDesk\session-credential.dat`。主凭据缺失时，Host 用当前用户 DPAPI 导入可用的 `HeadlessSession\Private\<SID>.dat`，成功后删除旧副本。新输入的 Full 密码仅在可信 Seat 握手后按选择保存。

[主桌面声音检查](../HeadlessSession/README.zh-CN.md#主桌面声音)使用 WinPcmFork 的 `probe --json`。Host 恢复前须确认注销并重新检查是否仍有 Full 会话。`fullAudioStatus:"deferred"` 表示会话检查未放行恢复。独立工具本身不检查 Full 会话。两条路线下，Worker 的 `audio.status` 和 `audio.sample` 仍使用 Worker 所在会话的默认播放端点，采样前请核对 `available`。

## 调用方式

```powershell
alongdeskctl [--host-session ID] METHOD [--params JSON | --json JSON | --params-file FILE | --stdin] [--timeout SECONDS]
```

`--host-session` 默认为调用进程所在会话，从子会话调用时须显式指定主会话编号。`--timeout` 范围 `1..300` 秒（启动方法默认 `60` 秒，其余默认 `30` 秒）。启动请求超时后会发送取消并等待 Host 确认（发送后最多 65 秒），取消仅撤销尚未提交的启动；其余方法到期停止客户端等待，已完成的操作保留。

输出为单行 UTF-8 JSON；退出码 `0` 表示调用成功，`1` 表示接口或传输错误。`--help` 显示命令摘要。

命名管道为 `AlongDesk-<Windows 用户 SID>-<主会话编号>`，每次连接发送一行无 BOM UTF-8 JSON（单行上限 `262144` 字符，内部换行转义），读取一行响应后关闭。协议实现在 `src/Shared/Protocol.cs`。同一连接可追加 `cancel\n` 请求取消未完成操作（连接断开亦触发取消），每个连接只处理一个请求。

请求：

```json
{"id":"request-1","method":"session.status","params":{}}
```

成功响应（示意）：

```json
{"id":"request-1","ok":true,"result":{"state":"ready","ready":true},"error":null}
```

失败响应：

```json
{"id":"request-2","ok":false,"result":null,"error":{"code":"not_ready","message":"子会话尚未就绪，请读取 session.status。"}}
```

`id` 用于关联响应，`params` 必须为 JSON 对象（无参传 `{}`）。Host 以管理员身份运行，同一 Windows 账户下的 CLI 和 MCP 客户端继承调用方权限。管道按当前登录用户的 SID 设置 DACL，服务端通过 [GetNamedPipeClientSessionId](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getnamedpipeclientsessionid) 校验真实会话编号，仅接受主会话与当前子会话（会话与查看窗控制仅限主会话调用）。

## 会话与程序接口

### 跨进程 Agent 托管接口

`computer.describe` 由 CLI 离线处理；`host.capabilities.computerProtocol` 与本地 `result.computerProtocol` 均为 `1`，并通过四级 `computerFeatures`（离线 `describe`、无句柄 `status`、会话 `open`/`status`）协商生效能力。`computer.open/status/observe/act/control/close` 由主会话经 `alongdeskctl` 或 `alongdesk-mcp --toolset agent` 调用，Host 按管道会话、调用进程身份与当前 Worker 核实归属。托管响应单行上限扩展至 4 Mi 字符，图片通过文件路径或 MCP 图片块传递。调用方需核对 `state`、`dispatch`、`after.status`、`verification`（含 `matchedBefore`/`matchedAfter`）与 `error`，完整说明见[通用 Agent 接入](computer-agent.zh-CN.md)。

已有 `AlongDeskClient`、`worker.bridge` 或经典 MCP 工具集正在驱动子会话时，不应同时开启新的托管任务。

### 本地诊断包

本地 CLI 提供 `diagnostic.check`、`diagnostic.repair`（`action`、`confirm:true`，经典模式另传 `mode`）与 `diagnostic.restore`（`confirm:true`）。修复和还原需管理员权限，详见[连接诊断](diagnostics.zh-CN.md)。Host 停机时未执行的请求可能返回 `host_stopping`，连接关闭则返回 `host_not_running`。请先核对已有进程再决定是否重发启动请求。

`computer.describe.diagnostics` 列出本机操作、路线、语言和 `repairActions`。`diagnostic.check` 接受 `{route?,language?,includeRuntime?}`。路线可为 `"rdp"` 或 `"full"`，语言可为 `"zh-CN"`（默认）或 `"en"`。默认最多用 1.5 秒读取已运行的 Host，失败后离线检查。`includeRuntime:false` 跳过管道访问。`issues[].remediations[]` 提供可用性、影响、回滚方式与调用参数。修复动作增加 `passwordless`、`startupRestore`、`retryNative`、`retryRdp`。登录方式还原需传 `action:"passwordless"`，省略动作还原经典策略。API 错误可含 `diagnosticCode` 和 `diagnosticStage`。

`audioPlugin.status` 可返回 `attached`、`registered`、`hashesMatch`、`issueCode`。已确认的重置或卸载可追加 `verify:true`，在 `installed` 外获取 `verified`、`verification`。

`host.capabilities.connectFullAudioMode:true` 表示 `session.connect` 可传 `{"route":"full","fullAudioMode":"native"}` 或选择 `"relay"`，仅覆盖单次登录，不改偏好。已登录 Full 需要先注销才能变更音频模式。

下次启用音频路由连接 Full 时，AlongDesk 会将插件迁移到当前默认播放设备，保留第三方音效。设备和组件匹配时跳过服务重启。安装、迁移、重置和卸载会短暂中断播放和录音。重置或卸载前请退出 Full，再使用设置页或本机管理员终端操作。

`audioPlugin.status` 只读返回 `installed`、`ready`、`busy`、`defaultMatches`、`enhancementsEnabled`、`version`、`legacy` 和 `legacyInstalled`。`installed` 表示 WinPcmFork 安装状态，安装记录版本为 1。尚未安装时，`version` 和 `defaultMatches` 为 null。检测到 WindowsSessionAudio 或 AlongDeskAudio 时，两项旧版标记均为 true，`ready` 为 false。

`audioPlugin.reset` 将 WinPcmFork 安装或迁移到默认设备，`audioPlugin.uninstall` 卸载插件。两者均先清理旧版，要求本机管理员 CLI 传 `{"confirm":true}`。路由运行时返回 `busy`，成功时返回 `installed`。可用 `buildDirectory` 指定可信的音频组件目录。安装工具比较源文件哈希，组件与配置未变时跳过重装，兼容 `ifNeeded:true`。旧调用方仍可传正整数 `capacity`，当前 WinPcmFork 路由表固定为 1024 项。这些本地命令不接受 `--host-session`。

`alongdeskctl diagnostic.export --params '{"outputPath":"C:\\Temp\\AlongDesk.diagnostic.zip"}'` 在本机离线生成脱敏诊断包（父目录须存在，不覆盖已有文件，无需 Host 运行，不接受 `--host-session`）。详见[诊断字段与脱敏说明](diagnostics.zh-CN.md)。

### 能力探测与本机环境

- `alongdeskctl host.capabilities` 返回 Host 版本、协议版本、Host/Worker 方法列表、CLI 本地方法、队列限制、会话状态与 `rdpInput`（`IMsRdpInputSink` 键盘、鼠标、绝对移动、竖向滚轮探测状态；传输参数见[输入接口](input.zh-CN.md)）。
- `input.forward` 为 Worker → Host 内部接口，用于转发每批 `1..20` 个 `key/move/button/wheel` RDP 事件并在暂停或退出时回收持键状态。
- `alongdeskctl system.inspect` 不连接 Host、不创建 COM 控件、不修改系统，离线返回本机 Windows 版本/EditionID、架构、当前会话、管理员权限、RDP COM 注册、Child Session 开关与活动子会话编号（不接受 `--host-session`）。

| method | params | 返回语义 |
| --- | --- | --- |
| `session.status` | `{}` | 宿主实例、主/子会话、连接与就绪状态、查看窗、分辨率与启动项恢复状态 |
| `host.start` | `{"route":"full","connect":false,"hidden":true,"waitReady":false}` | CLI 本机命令：检测或通过交互式计划任务将 `AlongDesk.exe` 拉起至 `WinSta0\Default`（逃逸隔离桌面与 Job Object） |
| `worker.bridge` | `--allow-any-exe` / `--default-transport` / `--input-method` | CLI 常驻 stdio JSON-RPC 桥，供 Python 或非 .NET 进程经 Worker 直连管道低延迟调用 |
| `inputMethod.list` | `{"sessionId":42}` | 列出子桌面键盘布局、TSF 文字服务及当前活动项 |
| `inputMethod.set` | `sessionId,id[,locked:true,scope:"session"\|"worker",clear:false]` | 激活或锁定指定输入法（支持 `"plainLayout"` 按需加载美式英文布局，或 `"none"`/`clear:true` 解除）；无需暂停 Worker，仅要求当前无未释放输入 |
| `viewer.get` / `viewer.set` | `mode:"normal"\|"pip"\|"ghost", opacity, clickThrough, crop, clearCrop, bounds, visible, topMost, takeover, relativeMouse, summonToCurrentDesktop` | 查询或切换查看窗模式、透明鼠标穿透悬浮窗、局部裁切与暂停接管 |
| `viewer.benchmark` | `fps?, modes?` | 在可见且空闲的子桌面上[对比画面](#查看窗画面对比)，命令行超时建议设为 75 秒。 |
| `profile.list` / `profile.delete` | `{"name":"..."}` | 列出或删除按 `profileName` 隔离的应用配置目录 |
| `session.connect` | `[route, fullAudioMode, password, remember:true, prompt:true, clearSavedPassword:false]` | 创建或重连子会话（两条路线共用 DPAPI 凭据，支持 Microsoft 账户。仅 RDP 可使用本地空密码） |
| `settings.get` | `{}` | 当前运行设置、配置文件路径、读取错误及当次应用的启动策略 |
| `settings.set` | 见下文 | 保存设置（启动策略仅影响之后新建的子会话） |
| `session.disconnect` | `{"sessionId":42}` | 断开当前子会话连接，子桌面内程序继续在后台运行。尚未分配子会话编号的连接尝试可传 `{}` 取消。 |
| `session.logoff` | `{"sessionId":42}` | 注销当前子会话并关闭其中所有程序。建议同时传入 `session.status` 返回的 `sessionGeneration`，防止误操作复用同一编号的新会话 |
| `process.launch` | 见下文（可选 `captureOutput:true`、`waitSeconds:1..45` 捕获自动解码的 `stdout`/`stderr`、`outputTruncated` 与 `streamsComplete`） | 在子会话启动程序并返回初始进程身份、状态及可选输出 |
| `process.get` / `process.wait` | `processToken`；`wait` 可传 `timeoutSeconds:1..90` | 查询或等待本 Host 跟踪的进程（超时不终止应用） |
| `worker.status` | `{}` | 当前已登记执行器、所属客户端、暂停状态与 `ownerAlive` |
| `worker.pause` / `worker.resume` / `worker.stop` | `{}` | 控制当前已登记的 Worker；停止后保留应用与子会话 |
| `application.list` | `{"sessionId":42}` | 当前账户子桌面应用快照（按 EXE 路径分组，断开连接时仍可调用） |
| `application.terminate` | `{"sessionId":42,"application":<list返回的一组>}` | 核对进程身份后结束所选子桌面应用组，不影响主桌面进程 |
| `startup.restore` | `{}` | 提前恢复当次抑制的常规启动项或重试遗留恢复（初始化期间返回 `busy`） |
| `host.quit` | `{}` | RDP 断开并退出，Full 存活时返回 `full_session_active` |

注：`42` 仅为示例编号；断开、注销、启动和输入法接口均需传入最新读取的 `childSessionId`，不匹配时返回 `session_changed`。

`inputMethod.list/set` 返回 `{sessionId,activeId,selectedId,foregroundLayout,locked,methods:[{id,name,language,enabled,kind}]}`：
- `"plainLayout"`（或 `"plain"`）：选用子会话已启用的纯英文键盘布局；若尚未加载，助手仅在子会话内调用 `LoadKeyboardLayoutW("00000409", KLF_ACTIVATE)` 按需激活，不改动主桌面或注册表默认设置。
- `"none"`（或 `clear: true`）：解除输入法锁定，`selectedId` 恢复为 `null`、`locked: false`。
- 开启锁定（传 ID 时默认 `locked: true`）后，子会话助手以 400ms 周期并在每次 RDP 按键前核对前台窗口布局（[TSF ActivateProfile](https://learn.microsoft.com/en-us/windows/win32/api/msctf/nf-msctf-itfinputprocessorprofilemgr-activateprofile)、[GetKeyboardLayout](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getkeyboardlayout)）；设为 `scope: "worker"` 时 Worker 退出自动解锁。

`session.status` 主要字段：

| 字段 | 含义 |
| --- | --- |
| `instanceId` | 宿主运行实例编号；宿主重启后改变，旧消息与事件游标不可沿用 |
| `hostProcessId` / `hostSessionId` | 宿主 PID 与主会话编号 |
| `hostDesktop` / `hostDesktopInteractive` | 宿主线程桌面名（正常为 `"Default"` / `true`；在 `exebox-*` 等隔离桌面中为 `false`） |
| `childSessionId` | 子会话编号，未创建时为 `null` |
| `state` | `disconnected`、`connecting`、`initializing`、`ready`、`error` |
| `connected` / `ready` | `connected` 表示 RDP 通道连接中或已连接；`ready: true` 表示子会话登录与初始化完成，可启动程序 |
| `visible` / `viewer` | 查看窗口是否显示及详情 `{mode,visible,fullScreen,topMost,opacity,clickThrough,takeoverActive,viewerProtected,bounds,crop}` |
| `auth` | 当前账户脱敏认证状态 `{accountKind:"local"\|"microsoft"\|"domain",blankPassword,savedCredential,passwordlessRestricted}` |
| `display` | 请求尺寸 `width/height`、实测 `actualWidth/actualHeight` 与 `smartSizing`。Full 另有 `refreshHz`、`actualRefreshHz`、`modeMatched` 和 `pending`。等待应用时不要判定模式失败 |
| `connectionFailure` | 最近失败的 `route`、`stage`、`code` 和可选 `exitCode`、`win32Error`、`hResult`、`seatExitCode`。新连接会刷新证据 |
| `recoveryCode` / `recoveryDomain` | 未完成的恢复动作及所属模块，与 `recoveryError` 配合使用 |
| `fullSessionActive` / `fullSignOutUncertain` | Full 存活或注销尚未确认，禁止主动回退试连 |
| `fullAudioMode` / `appliedFullAudioMode` | 配置模式与当前 Full 登录实际模式。没有生效的登录时后者为 `null` |
| `fullAudioRouter` | 路由缓存 `receiverReady`、`apoConnected`、`rebindRequired` 和 `muted`。未知状态为 `null` |
| `startupPolicy` / `appliedStartupPolicy` | 新建子会话启动项策略（`normal` / `suppress`）及当次实际应用值（重连已有会话时为 `null`） |
| `viewOnly` | 查看窗口是否拦截人工键鼠转发（不影响子会话 Worker） |
| `redirectAudio` / `enableAudioTap` | 扬声器声音开关与静默音频采样开关（`enableAudioTap` 重连生效后改 `redirectAudio` 可即时静音/取消静音宿主进程） |
| `fullAudioRebindRequired` | WinPcmFork 需要新建路由登录才能跟随默认输出时为 `true`，仍绑定默认设备时为 `false`，不可用时为 `null` |
| `appliedRedirectAudio` / `audioReconnectRequired` | 当前连接声音配置与是否需重连生效 |
| `enableFrameBufferRedirection` / `frameBufferRedirection` | 保存的选择及[本次连接的 FBR 状态](#rdp-帧缓冲区重定向) |
| `enableFrameStream` / `inputMethodPolicy` | 是否允许 WGC 共享内存流，以及新子会话默认输入法策略（默认 `"preserve"`） |
| `language` | 宿主界面语言（`zh-CN` 或 `en`） |
| `connectTimeoutSeconds` / `connectionStartedAt` / `connectionTimedOut` | 连接等待提醒阈值（`5..300` 秒，默认 `60`）及当次计时状态 |
| `startupRestoreDue` / `startupSettling` | 常规启动项自动恢复时间（RDP 就绪后 90 秒，Full 就绪后 45 秒）及是否存在待恢复记录 |
| `settingsError` / `lastError` / `recoveryError` | 配置读取错误、最近运行错误与启动项恢复错误 |
| `latestEvent` | 最新状态事件序号 |

`host.start`（`alongdeskctl.exe` 本机命令）接受可选参数 `{"connect":true,"hidden":false,"waitReady":true,"timeoutSeconds":60,"viewOnly":false,"suppressStartup":true}`。当主会话宿主未运行时，管理员 CLI 通过计划任务在主会话的 `WinSta0\Default` 启动 `AlongDesk.exe`，脱离 `exebox-*` 等隔离桌面和命令行 Job Object。

普通权限下，`host.start` 优先使用已有的同账户按需任务，任务不可用时请求 UAC 授权。使用 `allowIsolatedDesktop:true` 直接启动新 Host 时，调用方需要管理员权限。`audioPlugin.status` 和 Full 支持检测会启动需要管理员权限的本机工具，请从管理员终端查询音频插件状态或获取完整诊断结果。

启动请求示例（`process.launch`）：

```json
{
  "sessionId": 42,
  "executable": "C:\\Windows\\System32\\notepad.exe",
  "arguments": "",
  "workingDirectory": "C:\\Windows",
  "profileName": "work-notepad",
  "profileRedirectTemp": true,
  "redirectUserProfile": false
}
```

传入 `profileName`（1～64 个 `[A-Za-z0-9._-]` 字符）且宿主开启 `allowProfileIsolation: true` 时，自动在 `%LOCALAPPDATA%\AlongDesk\profiles\<profileName>` 创建独立的 `AppData\Roaming`、`AppData\Local`、`AppData\LocalLow`、`Temp`、`UserProfile`，并为该子进程注入 `APPDATA`、`LOCALAPPDATA`、`TEMP`/`TMP`、`ALONGDESK_PROFILE`（及可选 `USERPROFILE`），实现同款软件多开与配置目录隔离。可通过 `profile.list` 与 `profile.delete` 管理。

`executable` 为目标 EXE 路径（支持环境变量展开，建议传绝对路径），`arguments` 按原样传给进程，不经 shell 解释。外部应用默认以普通权限启动，传 `elevated:true` 请求管理员权限。`computer.act` 的步骤参数也支持该字段。随包 DemoApp 必须传 `elevated:true`。支持单次 `environment` 覆盖。返回 `processToken`、`processId`、`processStartedAt`、`sessionId`、`state`、`exitCode` 与 `accepted: true`（`applicationReady: false` 表示界面就绪需另行观察）。提交前取消返回 `operation_cancelled`。提交后无法确认返回 `launch_unconfirmed`（先查 `application.list`）。

### 跨桌面实例冲突与应用管理

- `process.launch` 默认检查同一 EXE 路径是否已在当前账户其他交互会话中运行，若是则返回 `application_conflict`；确认目标程序支持多开（或已配独立 `profileName` / `--user-data-dir`）时传 `allowExistingInstance: true`。
- `application.list` 返回按 EXE 分组的 `applications`（含 `name`、`executable`、`processes:[{processId,processStartedAt}]`、`otherSessions`），排除会话 0、Windows 系统目录、Host 与 Worker。
- `application.terminate` 仅限主会话调用，传入当次 `sessionId` 与 `application.list` 返回的整组对象，逐个复核子会话、PID、启动时间、路径与账户后终止进程，返回 `terminatedProcessIds`、`skippedProcessIds`、`failedProcessIds`。若需关闭整个子桌面全部程序，请调用 `session.logoff`。

## 显示与设置接口

### 持久设置与会话等待

向 `settings.set` 传入任意需要更新的字段（未传字段保持原值）：

```json
{
  "sessionRoute": "rdp",
  "fullRefreshHz": 144,
  "fullCaptureMode": "auto",
  "fullAudioMode": "relay",
  "fullKeepAudio": false,
  "fullRecoverAudioOnExit": true,
  "startupPolicy": "normal",
  "viewOnly": false,
  "connectTimeoutSeconds": 60,
  "redirectClipboard": false,
  "redirectAudio": false,
  "enableFrameBufferRedirection": null,
  "gpuPreview": false,
  "gpuPreviewMode": "wgc",
  "rdpRefreshHz": 0,
  "rdpFrameIntervalMs": 0,
  "language": "zh-CN",
  "desktopWidth": 1920,
  "desktopHeight": 1080,
  "smartSizing": true,
  "inputMethodPolicy": "preserve",
  "defaultViewerMode": "normal",
  "ghostOpacityPercent": 78,
  "enableTakeoverHotkey": false,
  "takeoverHotkey": "Ctrl+Shift+Space",
  "allowUnrestrictedWorker": true,
  "enableFrameStream": true,
  "allowProfileIsolation": true,
  "enableFlightRecorder": false,
  "flightRecorderCapacity": 32,
  "enableAudioTap": false,
  "enableOnDemandLaunch": true
}
```

关键字段说明：
- `inputMethodPolicy`：`"preserve"`（默认保留用户日常输入法）、`"plainLayout"`（新建子会话默认锁定英文键盘布局）或具体输入法 ID。
- `defaultViewerMode` / `ghostOpacityPercent`：默认查看模式 `"normal"` / `"pip"` / `"ghost"` 与悬浮不透明度 `20..100`。
- `enableTakeoverHotkey` / `takeoverHotkey`：可选全局接管热键开关与组合键（`enableTakeoverHotkey` 默认 `false`；可选预设 `"Ctrl+Shift+Space"`、`"Ctrl+Alt+Space"`、`"Ctrl+Shift+F12"`），按下即暂停 Worker、唤出查看窗并开放人工输入。
- `allowUnrestrictedWorker`：是否允许 `--allow-any-exe` 免白名单 Worker。
- `enableFrameStream` / `allowProfileIsolation`：是否允许 WGC 共享内存视频流与 `profileName` 目录隔离。
- `enableFlightRecorder` / `flightRecorderCapacity`：Worker 是否默认开启飞行黑匣子及环形缓冲容量（`8..128`）。
- `enableAudioTap`：开启并重连一次后使子会话保持音频输出端点供 `audio.sample` 静默采样；当 `redirectAudio: false` 时自动将主会话 `AlongDesk.exe` 静音，之后切换 `redirectAudio` 无需重连即可实时生效。
- `enableOnDemandLaunch` 默认 `true`，维护同账户无登录触发器的按需任务 `AlongDesk-OnDemand-<SID>`。设为 `false` 立即移除该任务。
- `clearSavedPassword`（可选动作字段）：传 `true` 立即清除当前用户保存的 DPAPI 子会话凭据（`session-credential.dat`）。
- `language`：接受 `zh-CN` 或 `en`，立即更新宿主界面文案，无需重连；程序化调用应始终依赖稳定的 `error.code`。
- `redirectClipboard` / `redirectAudio`：均默认 `false`，在下次连接生效（未开启 `enableAudioTap` 时切换声音需断开等待 `connected: false` 后重连，详见[使用指南](usage.zh-CN.md)与 [AudioRedirectionMode 文档](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings5-audioredirectionmode)）。
- `virtualDesktopSummon`：支持时，`viewer.show`、接管热键及 `viewer.set`（`visible: true`）会将查看窗移至当前 `Win+Tab` 虚拟桌面（`ghost` 点击穿透模式保持无夺焦显示）；可通过 `summonToCurrentDesktop: false` 关闭单次召唤。
- `desktopWidth` / `desktopHeight`：默认 `1920×1080`（宽 `640..8192`，高 `480..8192`），`smartSizing` 默认 `true`；已就绪连接保存新尺寸时会通过 [IMsRdpClient9.UpdateSessionDisplaySettings](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclient9) 动态调整分辨率。
- `alongdeskctl session.wait --timeout 60`：CLI 客户端轮询等待方法（可绑定预期 `instanceId` 与 `sessionId`），不自动创建会话。

### 查看窗画面对比

从主会话运行 `alongdeskctl.exe viewer.benchmark --params '{"fps":144}' --timeout 75`。仅在已连接的空闲子桌面运行。可选 `fps` 为 60、120、144（默认）、240 或 333。可选 `modes` 为不重复的非空数组，RDP 默认 `["rdp","wgc","dxgi","dxgiSync","eco"]`。Full 默认对比 `wgc`、`dxgi`、`dxgiSync`，过滤 `rdp` 和 `eco`，RemoteFX 指标返回 null。每档预热后采样 3 秒，使用同一个连接、分辨率、FBR 和帧间隔。测试中可从 `session.status.preview.benchmarkMode` 查询当前档，隐藏查看窗可取消。需要可见、无遮挡、不透明、无裁切的智能缩放窗口。禁止自动化或手工接管并行。测试期间显示滚动图并临时仅查看，结束恢复原预览。命令不保存设置。

结果含目标帧率、子显示器 Hz、连接偏好、窗口与子桌面尺寸。每个 `results` 项中，`sourceFps` 为实际提交速率，`visibleFps` 按桌面合成中匹配的不同帧号计数，`medianMs` 和 `p95Ms` 统计提交至主桌面合成的毫秒数，`missed` 为读屏合并更新数。仅取样标记条，不保存截图。遮挡、取样失败、回退等会标记 `error`，保留该行并跳过其无效测量值。

`rdpInputFps`、`rdpOutputFps` 和 `serverSkippedFps` 为 RemoteFX 图形输入、输出与服务端跳帧率。图形输入与键鼠无关。计数器不可用或有多个实例时相应列为空。`cpuPercent` 为整机 CPU，`gpuPercent` 为最忙 GPU 引擎的利用率，包含测试工具及其他应用。`highestVisibleFps` 与 `lowestP95Ms` 分别为所有有效结果中的最高可见帧率和最低 P95 延迟，含省电档。无有效数据时对应字段为空。没有帧率门槛，所有并列项均标出。为兼容旧客户端，保留 `recommended` 字段，值为 `null`。用 `settings.set` 显式采用选定模式。

### GPU 预览和 RDP 连接帧间隔

`settings.set` 接受 `gpuPreview` 布尔值、`rdpRefreshHz` 整数（`0` 为系统默认，或任意正整数 `Hz`）以及兼容字段 `rdpFrameIntervalMs`（非负整数，`0` 为系统默认）。前者保存后实时切换；指定正整数 `rdpRefreshHz` 时，连接和重连期间会临时设置机器级 `DisplayRefreshRate` 与 `DWMFRAMEINTERVAL`（`max(1, 1000 / hz)` ms），就绪或退出连接后自动还原。重连保留桌面应用，自动化 Worker 需要重新启动。示例 `{"gpuPreview":true,"rdpRefreshHz":144}`。

可用 `settings.set {"gpuPreview":true,"gpuPreviewMode":"eco","viewOnly":true}` 实时切换。`gpuPreviewMode` 支持 `wgc`（默认）、`dxgi`（立即提交）、`dxgiSync`（同步提交）、`eco`（WGC 仅查看省电）。仅最后一档在仅查看、无 Worker、未接管且输入已释放时请求暂停原生画面。可能降帧或丢失子窗口焦点。退出条件后恢复输出。

`settings.get`、`settings.set` 和 `session.status` 返回 `result.preview`。查看 `gpuRequested`、`gpuPreviewMode`、`path`（`rdp`、`gpu` 或 `none`）、`activeMode`（首帧前及原生路径为 null）、`starting`、`fallback`、`inputReleased`。`rdpPauseRequested` 仅记录控件请求，判断实际停帧需采样 RDP 输出。RDP 路线的 DXGI 出错后优先试 WGC。隐藏时停采，幽灵窗、裁切和关闭智能缩放均可使用 GPU 预览。可订阅 `preview.started`、`preview.dxgiFailed` 和 `preview.fallback`。

`presentedFrames` 是本次 GPU 预览已提交的帧数，`refreshHz` 为子显示器报告值。两者均无法单独证明可见帧率。`rdpFrameIntervalMs` 为偏好，`interval` 包含 `state`（idle/default/requested/fallback）、本次请求 `requested`、是否待恢复 `held` 和 `error`。详见[实测](rdp-child-session.zh-CN.md)。

当 RDP 实际使用普通 WGC 共享纹理预览，且查看窗不透明、未启用幽灵模式时，`preview.pacing` 返回下列状态。从 DXGI 回退到普通 WGC 也适用。其他路径为 null。Host 自动选择，无需修改设置。

| 字段 | 含义 |
| --- | --- |
| `monitorHz` | 查看窗所在显示器的刷新率。无法读取时为 null，并采用立即提交。 |
| `mode` | `synchronized` 跟随显示刷新，排队上限为一帧。`immediate` 立即提交，不主动等刷新。 |
| `submittedFps` | 最近约半秒内每秒成功提交的次数。未完成采样前为 null。内容相同的画面也可能重复计数。 |

### RDP 帧缓冲区重定向

修改前先确认 `session.status` 返回 `result.frameBufferRedirection`。旧版 Host 可能忽略不认识的字段。主会话可传入以下任一值。省略字段会保留原选择，字符串和数字无效。

| `settings.set` 参数 | 下次连接的行为 |
| --- | --- |
| `{"enableFrameBufferRedirection":null}` | 系统默认。旧配置缺少此项也按默认处理，不访问可选属性。 |
| `{"enableFrameBufferRedirection":true}` | 请求 RDP 控件启用重定向。 |
| `{"enableFrameBufferRedirection":false}` | 明确请求 RDP 控件关闭重定向。 |

`settings.get` 和 `settings.set` 在 `result.settings.enableFrameBufferRedirection` 返回偏好，`session.status` 在 `result.enableFrameBufferRedirection` 返回偏好。三者都返回 `result.frameBufferRedirection`。另可从 `host.capabilities` 的 `session` 及 `transport.connected` 事件数据中读取它。连接就绪后请再次查询最终读回值。

```json
{"state":"verified","requested":true,"applied":true,"reconnectRequired":true}
```

上例中本次请求开启，控件读回为开，随后用户改了偏好。`reconnectRequired` 只比较已保存的选择与本次连接请求，无法据此判断设置是否被拒绝，也不会触发自动重连。`requested` 为本次请求，默认或空闲时为 null。`applied` 为连接后实际读回的布尔值，没有可靠读数时为 null。

| `state` | 含义 |
| --- | --- |
| `idle` | 当前没有可报告的连接请求。断开或出错时清空上次状态。 |
| `default` | 本次未指定开关。 |
| `unavailable` | 初次读取失败或返回非布尔值，跳过写入。 |
| `fallback` | 写入失败或连接前无法确认，换用默认设置的新控件。 |
| `pending` | 连接前写入并读回一致，等待连接后确认。 |
| `verified` | 连接后读回与请求一致。 |
| `mismatch` | 连接后读回与请求不符，实际读数见 `applied`。 |
| `unknown` | 连接后读取失败或返回非布尔值。 |

读回只能反映控件属性。实际图形通道、帧率和闪屏还要另行验证。读回不符或未知时继续保留连接，Host 不会为了 FBR 重试登录。详见[操作说明](usage.zh-CN.md#rdp-帧缓冲区重定向)和[验证范围](rdp-child-session.zh-CN.md)。

### 查看窗口与动态分辨率

| method | params | 行为 |
| --- | --- | --- |
| `viewer.get` | `{}` | 查询查看窗 `mode`、可见性、置顶、透明度、鼠标穿透、裁切 `crop`、位置 `bounds`、虚拟桌面状态与接管状态 |
| `viewer.set` | `mode:"normal"\|"pip"\|"ghost"`, `visible`, `summonToCurrentDesktop`, `topMost`, `opacity:0.2..1.0`, `clickThrough`, `bounds`, `crop`, `clearCrop`, `takeover`, `relativeMouse` | 切换标准窗口、画中画置顶小窗或无边框鼠标穿透幽灵窗（`WS_EX_LAYERED \| WS_EX_TRANSPARENT`），支持局部裁切与 `takeover: true/false` 暂停/恢复接管 |
| `viewer.show` | `{}` | 显示并激活宿主查看窗，便于人工接管 |
| `viewer.hide` | `{}` | 隐藏查看窗并保持子会话后台连接（请勿直接向宿主发送外部 `WM_CLOSE`，否则会退出宿主） |
| `display.set` | `{"smartSizing":true}` 或 `{"width":2560,"height":1440,"live":true}` | 调整查看缩放，或在未连接/已连接（`live: true`）状态下修改子会话分辨率 |

## 状态事件（`event.read`）

向 `event.read` 传入 `{"after":0,"waitMs":5000}`，返回 `instanceId`、`events`、`next`、`latest`、`truncated`、`timedOut`，下次调用将 `next` 作为 `after`。宿主内存保留最近 `128` 条事件（单次最多返回 `32` 条，`waitMs` 范围 `0..25000`）。

事件类型包括：`session.state`、`session.changed`、`session.wait_timeout`、`settings.changed`、`transport.connected`、`transport.disconnected`、`display.requested`、`display.changed`、`preview.started`、`preview.fallback`、`viewer.shown`、`viewer.hidden`、`viewer.changed`、`takeover.changed`、`inputMethod.changed`、`audio.muted`、`profile.deleted`、`process.launch_requested`、`startup.active`、`startup.restored`、`startup.restore_failed`、`windows.session_changed`。

## 双向消息（`message.send / receive / ack`）

主子会话之间可通过命名通道交换 JSON 消息（主会话传 `"to": "child"`，子会话传 `"to": "main"`）：

```json
{
  "to": "child",
  "channel": "report-run-001",
  "payload": {"kind":"task","jobId":"job-001","inputPath":"C:\\Work\\input.csv"}
}
```

接收端通过 `message.receive`（`{"channel":"report-run-001","waitMs":1000}`）读取本会话消息，处理完成后调用 `message.ack`（`{"channel":"report-run-001","ids":["<id>"]}`）确认删除。普通队列上限 `256` 条（另有 `32` 条 `control: true` Worker 控制预留槽位），单次最多返回 `8` 条，单条正文上限 `16384` 字符，消息最长保留 2 分钟；大图与批量产物请直接通过共享文件系统路径传递。

## Python 接入示例与常见错误码

需要 Python 3.10+，直接引入仓库内的 `examples/alongdesk_client.py`：

```python
from alongdesk_client import AlongDeskClient, AlongDeskWorkerBridge, AlongDeskFrameReader

# 1. Host 单次控制调用（确保在交互桌面拉起并连接子桌面）
desktop = AlongDeskClient(r"D:\AlongDesk\alongdeskctl.exe", host_session=1)
desktop.call("host.start", hidden=False, connect=True, waitReady=True)

# 2. 常驻 worker.bridge 直连执行器（自动连接 Worker 直连双向命名管道）
with AlongDeskWorkerBridge(
    r"D:\AlongDesk\alongdeskctl.exe",
    host_session=1,
    allow_any_exe=True,
    default_transport="rdp",
    input_method="plainLayout",
) as bridge:
    bridge.call("worker.start")
    windows = bridge.call("window.list")
    bridge.call("window.select", windowId=windows["windows"][0]["windowId"])
    cap = bridge.call("window.capture")
    bridge.call("input.press", key="A", transport="rdp")
```

如需高帧率零拷贝取帧，可配合 `frame.start` 与 `AlongDeskFrameReader`。完整 C# 客户端示例见[客户端快速开始](client-quickstart.zh-CN.md)。

常见错误码：`host_not_running`、`host_desktop_isolated`、`not_ready`、`session_changed`、`no_session`、`parent_only`、`wrong_session`、`busy`、`recovery_required`、`profile_disabled`、`profile_in_use`、`queue_full`、`live_resize_required`、`invalid_request`、`access_denied`、`timeout`、`operation_failed`。当宿主未运行或对应会话管道不存在时立即返回 `host_not_running`（账户/权限不匹配返回 `access_denied`）；`timeout` 表示连接建立后 RPC 执行超出等待时限。
