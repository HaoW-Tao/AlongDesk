# 两种会话与旧项目升级

[English](session-routes.md) · **简体中文** · [首页](../README.zh-CN.md) · [Host 接口](interfaces.zh-CN.md)

## 如何选择

| 项目 | RDP 子会话 | Full 第二桌面（实验） |
| --- | --- | --- |
| 入口 | `AlongDesk.exe` →「连接桌面」，或 `alongdeskctl host.start` 传 `connect:true` | 工具栏「Full 第二桌面（实验）…」、`AlongDesk.exe --full` 或 `HeadlessSession\Open Desktop.cmd` |
| 操作 | 人工、CLI、.NET、Python、Worker、MCP、Computer Use | 独立的简体中文人工接管窗口，尚无 Host 或 Worker 接口 |
| 画面 | 默认原生 ActiveX。可选 WGC、DXGI 低延迟、DXGI 同步显示或仅查看省电 | 同卡共享纹理。自动（DXGI 失败转 WGC）、固定 DXGI 或 WGC。默认 2560 × 1440、144 Hz |
| 登录 | 沿用原 RDP 设置和已存凭据 | 当前控制台账户密码，单独选择是否保存在 `HeadlessSession\Private`。不支持 PIN 或空密码 |
| 断开 | 停止 Worker，重连原子会话后需重新启动 Worker | 断开预览后保留管理进程，在同一管理窗口重连 |
| 结束 | 在 Host 注销子会话 | 从 Full 菜单结束第二桌面。管理进程异常退出也可能触发注销 |

**Full 登录可能导致主桌面失声，注销后仍可能持续。** 创建时使用 Windows 实验接口、管理员权限、临时服务和临时显示设置。两条路线共用账户目录，临时抑制启动项时建议错开登录。结束任一会话前请保存工作。[Full 使用指南](../HeadlessSession/README.zh-CN.md)介绍接管和恢复方法。

用 `HeadlessSession\out\ConsoleAudio.exe check` 可在登录前检测主桌面输出。确认 Full 注销后，管理端默认停止转播并[自动检查和恢复声音](../HeadlessSession/README.zh-CN.md#主桌面声音)。确认仍失声时会重启 Windows Audio 并恢复原有依赖，短暂中断播放和录音。`-SkipAudioCheck` 可关闭。隐藏和断开预览仍保留 Full。RDP 音频行为不变。

连接 Full 时，[跨会话音频路由](../HeadlessSession/docs/audio-relay.zh-CN.md) 自动接入主桌面已有和新开的兼容共享播放流。Full 默认整体静音。两边分别在 Windows 音量合成器中调节 **AlongDesk · 主桌面** 和 **AlongDesk · Full**，各应用音量照常调节，音箱总音量共享。首次安装和更新会短暂重启 Windows Audio。`Open.ps1 -KeepFullAudio` 让 Full 启动时出声，`-NativeMainAudio` 跳过转播。

工具栏只打开 Full 连接页，不自动登录，也不改变 RDP 控制目标。`--full` 单独使用。预选捕获方式和刷新率可运行 `powershell.exe -NoProfile -File .\HeadlessSession\Open.ps1 -Capture WGC -Hz 120 -ViewOnly`。锁定仅查看的实测使用 `-TestMode`。`session.*`、`computer.*` 和 `host.quit` 始终指向 RDP，无法操作或结束 Full。两种路线不会自动互切。

## 从 0.9.0 升级

1. 等自动化结束并退出旧 Host，整目录替换。保留原路径可沿用已有配置。旧 Host 如果仍在运行，可能继续占用同一管道。运行任务前可核对 `host.capabilities.hostVersion` 和 `session.status.sessionRoute`。
2. CLI、Host、Worker、MCP 使用同一发行包。管道协议保持 `0.9`，Computer Use 协议保持 `1`，共享内存帧头保持 `ADFRM001` 第 1 版。现有 .NET 10 与 Python 公共调用方式不变。严格校验返回字段的项目需允许新增字段，锁定构建号的项目需允许 0.9.1。自行打包的副本需单独更新。
3. `host.capabilities.fullSession.installed` 只表示找到 Full 入口，无法据此判断 Windows 能否登录。`automation` 为 false。RDP 新字段和 `viewer.benchmark` 见[接口说明](interfaces.zh-CN.md)。GPU 预览只影响查看窗口，Worker 独立帧流上限仍是 120 FPS。画面对比会临时覆盖子桌面，只适合空闲时运行。
4. 使用定制 Worker 的项目需保留配套版本，迁移前先将专用能力移至下游应用。.NET 8 可调用 CLI 桥接，直接引用 SDK 则需升级到 .NET 10。见[客户端示例](client-quickstart.zh-CN.md)。

普通 RDP 启动继续使用 `%LOCALAPPDATA%\AlongDesk`。Full 数据在专属目录内，后续升级请单独保留本机 `Private`，不要把凭据、日志和运行目录打进发行包。需要回退时先在 Full 菜单结束会话，退出新 Host，再将旧目录整体放回原路径。
