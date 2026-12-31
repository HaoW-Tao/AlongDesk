# 两种会话与旧项目升级

[English](session-routes.md) · **简体中文** · [首页](../README.zh-CN.md) · [Host 接口](interfaces.zh-CN.md)

## 如何选择

`AlongDesk.exe` 每次管理一个伴随登录。两条路线共用设置、凭据、GPU 预览、Worker 和自动化接口。选择路线只改变 Windows 创建和呈现桌面的方式。

| 项目 | `rdp`（默认） | `full`（可选） |
| --- | --- | --- |
| 创建 | `WTSEnableChildSessions` 与 RDP ActiveX | `EXPERIMENTAL_WTSCreateHeadlessSession`、临时 Broker 和会话内 Seat |
| 登录 | 本地空密码可直连，临时策略租约结束后恢复 | 必须使用 Windows 密码，空密码返回 `full_password_required` |
| 显示 | 原生 RDP，或 `gpuPreview:true` 开启 GPU 预览 | 默认 GPU 预览。`fullCaptureMode:"auto"` 优先同显卡 DXGI，再尝试 WGC，必要时限帧内存传输 |
| 音频 | 可选 RDP 重定向和静音采样 | `fullAudioMode:"relay"` 默认分桌面混音，`native` 跳过插件 |
| 启动项抑制 | 可选，就绪后约 90 秒恢复 | 可选，就绪后约 45 秒恢复 |

## 选择、连接与重连

`AlongDesk.exe --route rdp` 和 `AlongDesk.exe --route full` 只影响本次选择。`--full` 等价于 `--route full`。加 `--connect` 才自动登录。已有 Host 时唤醒它。要长期保存，用 `settings.set` 的 `sessionRoute`。

- `host.start`、`session.connect` 和 `computer.open` 可传 `route`。省略则沿用当前路线。先查看 `host.capabilities.sessionRoutes`、`fullSession.installed` 和 `fullSession.supported`。静态探针不能保证登录成功。
- 从 `session.status` 核对 `sessionRoute`、`childSessionId` 和 `sessionGeneration`。隐藏窗口保留自动化。断开会停止 Worker，保留应用和 Full Seat。重连可复用登录，重新启动自动化。在线调整尺寸仅重建预览。
- 路线冲突返回 `session_route_busy`。先保存工作并获得注销授权，再用 `session.logoff` 结束原桌面。Full 存活时 `host.quit` 返回 `full_session_active`。收到 `full_logoff_unconfirmed` 时先检查 Windows 会话。

## 凭据和自动化

两条路线共用 `%LOCALAPPDATA%\AlongDesk\session-credential.dat`。主凭据缺失时，Host 用当前用户 DPAPI 解密可用的旧 `HeadlessSession\Private\<SID>.dat`，按主格式重新加密保存，成功后删除旧文件。首次 Full 登录勾选保存时，等待创建成功和可信 Seat 握手后才保存。Windows Hello PIN 不能替代密码。

单次 Full 登录可向 `session.connect` 传 `{"route":"full","fullAudioMode":"native"}`，也可选 `"relay"`，通过 `appliedFullAudioMode` 核实。已登录的 Full 在注销前保留原音频绑定。[诊断中心](diagnostics.zh-CN.md)的 `retryNative` 会失去两桌面的独立混音，`retryRdp` 会放弃 Full 独立显示。两者均要求 Host 空闲。CLI 试连不写偏好，界面可勾选验证成功后保存默认设置。两条路线均不静默修改 `DevicePasswordLessBuildVersion`，`passwordless` 需确认并可独立还原。

两条路线共用 Worker、CLI 和 SDK 接口。所有 [MCP 工具集](mcp-computer-use.zh-CN.md)均包含 4 个 Host 录制工具。`agent` 共 10 个工具，其中 6 个用于托管自动化，`all` 共 31 个工具。Full 下旧请求 `transport:"rdp"` 经 Seat 执行，返回 `effectiveTransport:"sendInput"` 和批次回执。见[输入契约](input.zh-CN.md)和[通用 Agent 接入](computer-agent.zh-CN.md)。

## 兼容入口与显示设置

`HeadlessSession\Open.ps1` 将参数转给主程序。`Open Desktop.cmd` 选择 Full，`Connect Directly.cmd` 请求自动连接，`View Only Test.cmd` 开启仅查看并抑制启动项。`Play Audio.cmd` 是单文件播放工具。见 [Full 指南](../HeadlessSession/README.zh-CN.md)。

两条路线均支持常用预设与自定义分辨率（宽 `640–8192`、高 `480–8192`，含 5K、8K 等预设）及刷新率（`Hz`）。`rdp` 可设置 `rdpRefreshHz`（`0` 为系统默认，或任意正整数 `Hz`），在连接与重连时生效。Full 可用 `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}` 请求在线调整（`refreshHz` 支持预设或自定义正整数，省略 `live` 则下次连接应用）。部分系统在单次登录期内可能保留原模式（`display.modeMatched: false`），请以 `session.status.fullDisplay` 的实际尺寸、刷新率、原点和方向为准。

## 声音与恢复

主桌面和 Full 在音量合成器中分别显示 **AlongDesk · 主桌面** 和 **AlongDesk · Full**。Full 默认静音，总音量共享。`fullKeepAudio:true` 可保留声音。下次新建路由登录会自动迁移 WinPcmFork 并保留第三方音效。`session.status.fullAudioRebindRequired` 为 true 时，默认播放设备已切换。请保存工作并注销 Full，再启用路由新建登录。仅断开后重新附着会沿用原设备。安装、迁移或恢复可能短暂中断播放和录音。`fullRecoverAudioOnExit:true` 为默认值，确认注销且主桌面持续静音时才尝试恢复。参见[音频路由](../HeadlessSession/docs/audio-relay.zh-CN.md)。

## 从 0.9.0 升级

1. 等自动化结束并退出旧 Host，整目录替换。保留原路径可沿用已有配置。旧 Host 如果仍在运行，可能继续占用同一管道。运行任务前可核对 `host.capabilities.hostVersion` 和 `session.status.sessionRoute`。
2. CLI、Host、Worker、MCP 使用同一发行包。管道协议保持 `0.9`，Computer Use 协议保持 `1`，共享内存帧头保持 `ADFRM001` 第 1 版。现有 .NET 10 与 Python 公共调用方式不变。严格校验返回字段的项目需允许新增字段，锁定构建号的项目需允许 1.0.1。自行打包的副本需单独更新。
3. `host.capabilities.fullSession.installed` 检查原生组件和 Worker，无法据此判断 Windows 能否登录。`automation` 为 true。两条路线的新字段和 `viewer.benchmark` 见[接口说明](interfaces.zh-CN.md)。GPU 预览只影响查看窗口，Worker 独立帧流上限仍是 120 FPS。画面对比会临时覆盖子桌面，只适合空闲时运行。

4. 使用定制 Worker 的项目需保留配套版本，迁移前先将专用能力移至下游应用。.NET 8 可调用 CLI 桥接，直接引用 SDK 则需升级到 .NET 10。见[客户端示例](client-quickstart.zh-CN.md)。
