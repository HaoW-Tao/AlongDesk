# 两种会话与旧项目升级

[English](session-routes.md) · **简体中文** · [首页](../README.zh-CN.md) · [Host 接口](interfaces.zh-CN.md)

## 如何选择

`host.start`、`session.connect` 和 `computer.open` 可传 `"route":"rdp"` 或 `"route":"full"`。省略时沿用 Host 当前路线，初始默认为 `rdp`。通过 `session.status` 或 `computer.status` 的 `sessionRoute` 核对。遇到 `session_route_busy` 时保留已有登录，注销前先征得所有者同意。 启用启动项抑制后，Host 在 RDP 就绪 90 秒或 Full 就绪 45 秒后还原未被外部修改的启动项。连接失败或注销时提前恢复。统一恢复日志兼容旧 Full 记录。

`AlongDesk.exe --full` 在同一个双语 Host 中选择 [Full](../HeadlessSession/README.zh-CN.md)，加 `--connect` 才登录。默认仍为 `rdp`。两条路线共用登录凭据。Full 支持 GPU 预览和人工接管。两条路线均支持 Worker 自动化、MCP 和 Computer Use。Full 登录可能中断主桌面声音。

`--route full` 与 `--full` 临时选择 Full，`--route rdp` 选择 RDP。已有 Host 时唤醒原窗口。需先注销当前桌面才能切换路线（`session_route_busy`）。`session.disconnect` 保留 Full 登录，`session.connect` 可重新附着。`viewer.hide`、`viewer.show`、画中画、穿透和裁切只影响预览。`session.logoff` 会关闭所有应用。Full 存活时 `host.quit` 返回 `full_session_active`。未确认注销（`full_logoff_unconfirmed`）时，请先检查 Windows 会话。

通过 `settings.set` 保存 `sessionRoute`（`rdp` 或 `full`）、`fullRefreshHz`（60、120、144、240、333，默认 144）、`fullCaptureMode`（`auto`、`dxgi`、`dxgiSync`、`wgc`）、`fullAudioMode`（`relay` 或 `native`）、`fullKeepAudio`（默认 false）和 `fullRecoverAudioOnExit`（默认 true）。自动模式先尝试 DXGI，失败后使用 WGC。Full 在就绪时保存设置会立即应用 `desktopWidth`、`desktopHeight` 和 `fullRefreshHz`，未连接时用于下次登录。临时调整用 `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`，省略 `live` 则等下次连接。Windows 可能保留其他显示模式。`session.status.fullDisplay` 返回实际的 `width`、`height`、`refreshHz`、`originX`、`originY` 和 `orientation`。`fullAudioStatus` 返回上次退出时的测量状态。

Full 需要 Windows 密码，空密码账户会收到 `full_password_required`，可切回 RDP。两条路线共用 `%LOCALAPPDATA%\AlongDesk\session-credential.dat`。主凭据缺失时，Host 用当前用户 DPAPI 导入可用的 `HeadlessSession\Private\<SID>.dat`，成功后删除旧副本。新输入的 Full 密码仅在可信 Seat 握手后按选择保存。

**Full 登录可能导致主桌面失声，注销后仍可能持续。** 创建时使用 Windows 实验接口、管理员权限、临时服务和临时显示设置。两条路线共用账户目录，临时抑制启动项时建议错开登录。结束任一会话前请保存工作。[Full 使用指南](../HeadlessSession/README.zh-CN.md)介绍接管和恢复方法。

用 `HeadlessSession\out\ConsoleAudio.exe check` 可在登录前检测主桌面输出。确认 Full 注销后，管理端默认停止转播并[自动检查和恢复声音](../HeadlessSession/README.zh-CN.md#主桌面声音)。确认仍失声时会重启 Windows Audio 并恢复原有依赖，短暂中断播放和录音。`-SkipAudioCheck` 可关闭。隐藏和断开预览仍保留 Full。RDP 音频行为不变。

连接 Full 时，[跨会话音频路由](../HeadlessSession/docs/audio-relay.zh-CN.md) 自动接入主桌面已有和新开的兼容共享播放流。Full 默认整体静音。两边分别在 Windows 音量合成器中调节 **AlongDesk · 主桌面** 和 **AlongDesk · Full**，各应用音量照常调节，音箱总音量共享。首次安装和更新会短暂重启 Windows Audio。`Open.ps1 -KeepFullAudio` 让 Full 启动时出声，`-NativeMainAudio` 跳过转播。


## 从 0.9.0 升级

1. 等自动化结束并退出旧 Host，整目录替换。保留原路径可沿用已有配置。旧 Host 如果仍在运行，可能继续占用同一管道。运行任务前可核对 `host.capabilities.hostVersion` 和 `session.status.sessionRoute`。
2. CLI、Host、Worker、MCP 使用同一发行包。管道协议保持 `0.9`，Computer Use 协议保持 `1`，共享内存帧头保持 `ADFRM001` 第 1 版。现有 .NET 10 与 Python 公共调用方式不变。严格校验返回字段的项目需允许新增字段，锁定构建号的项目需允许 0.9.1。自行打包的副本需单独更新。
3. `host.capabilities.fullSession.installed` 检查原生组件和 Worker，无法据此判断 Windows 能否登录。`automation` 为 true。RDP 新字段和 `viewer.benchmark` 见[接口说明](interfaces.zh-CN.md)。GPU 预览只影响查看窗口，Worker 独立帧流上限仍是 120 FPS。画面对比会临时覆盖子桌面，只适合空闲时运行。

4. 使用定制 Worker 的项目需保留配套版本，迁移前先将专用能力移至下游应用。.NET 8 可调用 CLI 桥接，直接引用 SDK 则需升级到 .NET 10。见[客户端示例](client-quickstart.zh-CN.md)。
