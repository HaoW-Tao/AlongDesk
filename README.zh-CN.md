# 伴随桌面 AlongDesk

[English](README.md) · **简体中文** · [使用指南](docs/usage.zh-CN.md) · [会话路线](docs/session-routes.zh-CN.md)

AlongDesk 是运行在同一台 Windows 电脑上的伴随桌面，也是通用的**后台 Computer Use 底座**。Windows 原生会话隔离让后台应用拥有自己的光标、键盘状态和前台窗口。AI Agent 通过 CLI、Skill、MCP 或 SDK 操作桌面软件时，你可以继续在主桌面使用物理键鼠，保留当前窗口焦点。两边共用已安装的软件和文件，无需维护虚拟机镜像或重装应用。你可以随时打开窗口、画中画或半透明穿透悬浮窗查看进度，再用热键暂停并接管。

## 一个 Host，两条会话路线

每个 `AlongDesk.exe` 宿主一次管理一个伴随桌面。两条路线共享设置、当前用户的 DPAPI 凭据库、GPU 预览引擎、Worker 执行器、CLI、SDK、MCP 工具和 Computer Use 协议。

| 路线 | 适用场景 | Windows 机制 |
| --- | --- | --- |
| `rdp`（默认） | 兼容性最广，建议先试。本地空密码账户可直连。可用原生 RDP 画面或启用 GPU 共享纹理。 | `WTSEnableChildSessions` 与 RDP ActiveX 控件 |
| `full`（可选） | 在支持的系统上使用高刷低延迟预览。需要 Windows 密码。可在线调整分辨率并请求 60、120、144、240 或 333 Hz，以 Windows 回读的实际模式为准。 | 实验接口 `EXPERIMENTAL_WTSCreateHeadlessSession` 创建独立无头交互会话，GPU 预览显示画面 |

Full 在核显与独显之间自动协商适配器。默认的 WinPcmFork [跨会话音频路由](HeadlessSession/docs/audio-relay.zh-CN.md)为两个桌面分别提供混音器条目，Full 初始静音。确认注销后，Host 复查主桌面播放状态，持续静音时可自动恢复。切换耳机或音箱后，插件在下次启用路由连接时自动迁移并保留第三方音效。安装、迁移和恢复可能短暂中断播放与录音。选择 `fullAudioMode:"native"` 可跳过路由。`session.status.fullAudioRebindRequired` 为 true 时，默认播放设备已切换。请保存工作并注销 Full，再启用路由新建登录。仅断开后重新附着会沿用原设备。

## 相比前代版本（v0.9.0）的演进

0.9.0 基线（`928e6e6`）使用 RDP 子桌面。0.9.1 在同一宿主中加入 Full。两条路线共用设置、DPAPI 凭据、GPU 预览、Worker、CLI、SDK、MCP 和 Computer Use 接口。

| 领域 | 0.9.1 的变化 |
| --- | --- |
| 预览 | `AlongDesk.Preview.dll` 提供 WGC、DXGI 和 DXGI 同步显示。子端上报显示器的 `AdapterLUID`，两端协商共同可用的显卡，共享失败时逐级回退。用 `viewer.benchmark` 实测帧率与延迟。RDP 新增省电模式和 FBR 控制，Full 可在线请求分辨率和 60～333 Hz 刷新率。部分驱动每次登录只提供一种模式，切换后请核对 `display.modeMatched` 和实际读数。 |
| 音频 | Full 提供独立混音器条目，初始静音，确认注销后复查并按需恢复主桌面声音。切换默认设备后，下次启用路由时自动迁移插件，音频服务只需重启一次。`audioPlugin.status` 用 `legacyInstalled:true` 标记旧插件，新建路由登录、重置或卸载时会清理旧版。 |
| 输入 | `ViewportTransform` 将点击位置对齐等比居中画面或裁切区域。两条路线均支持五键（`left/right/middle/x1/x2`）和横向滚轮，覆盖宿主转发。按 Ctrl+Alt+M 切换 3D 视角相对鼠标，Esc 释放。 |
| 连接恢复 | Host 按需创建 ActiveX，隔离运行期异常，冷启动遇到 516 时自动重试一次。看守进程保护临时 LSA 策略变更。可用双语非模态诊断面板、`diagnostic.check`、`diagnostic.repair`、`diagnostic.restore` 或随包的 `AlongDesk-环境诊断与修复.cmd` 排障。 |

既有客户端可省略 `route`，默认仍为 RDP。协议保持 `protocolVersion: "0.9"`、`computerProtocol: 1` 和 `ADFRM001` v1。MCP 保留原有 agent 6 个和 all 27 个工具。

## Windows 会话在哪里分叉

```text
Windows 电脑 · 同一用户账户 · 共用文件、用户配置与已安装软件
├─ 主会话 · WinSta0\Default
│  ├─ 你的前台应用与物理键鼠
│  └─ AlongDesk.exe · 预览、设置和人工接管
└─ 伴随会话 · rdp 或 full · 自己的 WinSta0\Default
   ├─ 独立的前台窗口、光标与键盘布局
   └─ 应用与 alongdesk-worker.exe · 观察和执行
```

会话隔离的是交互环境。应用仍有当前账户的文件和网络访问权限。单实例应用可通过 `profileName` 或独立浏览器数据目录避免串到主桌面。详见[安全边界](SECURITY.zh-CN.md)。

## 后台通用 Computer Use

- **观察**。通过 UI Automation 读取选中窗口的控件，也可截取窗口或整个伴随桌面，识别自绘画布、游戏等界面。
- **执行**。可调用控件、输入 Unicode 文本、发送快捷键、点击与拖拽。批量步骤支持等待与接收窗口校验，执行后可读取回执并重新观察。
- **接管**。使用工具栏或可选的全局快捷键（默认组合 `Ctrl+Shift+Space`）。自动化期间查看窗会防止误触，任务可临时锁定美式键盘布局。

## 画面预览与人工操作

智能缩放将桌面或裁切区域等比居中。预览可选 WGC、DXGI 和 DXGI 同步显示。RDP 还提供原生画面、仅查看省电模式以及下次连接生效的帧缓冲区重定向（FBR）设置。桌面空闲、窗口可见时可运行[画面对比](docs/usage.zh-CN.md#画面对比)，Full 测三档，RDP 测五档。测试源最高可请求 333 FPS，实际可见帧率以测量为准。

支持五键鼠标和纵横滚轮。操作 3D 视角时，等到可交互 GPU 预览出现首帧，聚焦后按 **Ctrl+Alt+M** 开启相对鼠标。按 **Esc** 释放本地光标。失焦或恢复自动化也会退出捕获。部分游戏可能拒绝合成输入。

## 开始使用

1. 在 Windows 10 或 11 x64 上完整解压 `AlongDesk-0.9.1-win-x64.zip`，保留可执行文件旁的 .NET 10 `runtime/`。
2. 以管理员身份运行 `AlongDesk.exe`，点「连接桌面」使用默认路线。`AlongDesk.exe --full` 本次选择 Full，加 `--connect` 自动登录。
3. 如有提示，请输入 Windows 账户密码。Hello PIN 不能代替密码，可自行选择是否保存。状态显示「已就绪」后，通过「启动程序…」或伴随桌面开始菜单打开应用。详见[使用与设置](docs/usage.zh-CN.md)。

## 会话控制

| 操作 | 运行状态 |
| --- | --- |
| 隐藏到托盘 | 应用与自动化继续运行，双击托盘图标返回。 |
| 断开 | 保留登录和应用，停止自动化 Worker。重新连接即可继续查看。 |
| 结束桌面 | 注销并关闭伴随桌面所有应用，请先保存工作。 |
| 退出 Host | RDP 可以保留应用。Full 存活时可选隐藏保留或注销并退出，此时 `host.quit` 返回 `full_session_active`。 |

## 诊断与修复

连接失败后，从工具栏或托盘打开[诊断与修复](docs/diagnostics.zh-CN.md)。关闭 Host 后也可运行 `alongdeskctl.exe diagnostic.check` 或 `audioPlugin.status` 只读检查。确认共享和音频影响后再批准修复。发行包根目录附有独立排障工具 `AlongDesk-环境诊断与修复.cmd`。

## 接入方式

- **CLI 与 Skill** — 从 `alongdeskctl.exe computer.describe` 和 [Agent 操作指南](SKILL.md) 开始，发行包内也提供 `skills/alongdesk/`。
- **MCP 标准输入输出** — `alongdesk-mcp.exe --toolset agent` 提供 6 个托管工具，`--toolset all` 提供 27 个工具。两条路线共用工具名。
- **C# 与 Python** — 使用 `sdk/AlongDesk.Client.dll` 或 `examples/alongdesk_client.py` 和 `worker.bridge`。Worker 还支持共享内存帧流、动作记录与音频采样。

## 文档导航

| 文档 | 内容 |
| :--- | :--- |
| [使用指南](docs/usage.zh-CN.md) | 安装、连接、画中画/穿透模式、输入法、音频与退出流程 |
| [通用 Agent 接入](docs/computer-agent.zh-CN.md) | 使用 `alongdeskctl` 跨进程操作子桌面的流程、参数与状态恢复 |
| [MCP 与 Computer Use](docs/mcp-computer-use.zh-CN.md) | `alongdesk-mcp.exe` 启动参数、客户端配置与工具说明 |
| [Host 与命令行接口](docs/interfaces.zh-CN.md) | 会话管理、窗口控制、配置沙盒与设置接口 |
| [Worker 与扩展能力](docs/executor-interface.zh-CN.md) | 直连管道、共享内存视频流、动作回放记录与静音音频采样 |
| [键鼠、输入法与 RDP](docs/input.zh-CN.md) | `sendInput` 与 `rdp` 扫描码输入通道及键盘布局控制 |
| [C# 客户端与示例](docs/client-quickstart.zh-CN.md) | `AlongDesk.Client` 接口说明与完整示例 |
| [日志与诊断包](docs/diagnostics.zh-CN.md) | 本地日志、脱敏诊断包、单文件环境诊断与修复 |
| [应用场景与双桌面协作](docs/scenarios.zh-CN.md) | 典型流水线模式与系统边界说明 |

## 从源码构建

使用 Windows x64、PowerShell 7、稳定版 .NET SDK 10.0.x、Visual Studio C++ x64 工具、Windows SDK 10.0.26100.0 和带 CTest 的 CMake 3.21 或更高版本。离线构建前先初始化固定版本的 `third_party/WinPcmFork` 子模块。在仓库根目录执行以下[构建与发布](docs/release.zh-CN.md)命令。

```powershell
git submodule update --init --recursive
.\native\build.cmd
.\HeadlessSession\build.cmd --native-only
dotnet build .\AlongDesk.sln -c Release
.\scripts\package.ps1 -OutputDirectory .\artifacts\release
```

## 许可证

项目源码采用 [GPL-3.0-only](LICENSE) 许可证，第三方组件与安全边界说明见 [THIRD_PARTY.zh-CN.md](THIRD_PARTY.zh-CN.md) 与 [SECURITY.zh-CN.md](SECURITY.zh-CN.md)。
