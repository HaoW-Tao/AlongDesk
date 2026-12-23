# 伴随桌面

[English](README.md) · **简体中文** · [使用指南](docs/usage.zh-CN.md) · [两种会话与旧项目升级](docs/session-routes.zh-CN.md)

两条路线共用支持等比缩放、裁切和五键鼠标的 GPU 预览。Full 可在线更改分辨率和刷新率。横向滚轮与可选的 Ctrl+Alt+M 相对鼠标操作见[使用指南](docs/usage.zh-CN.md)。

AlongDesk 0.9.1 提供两种第二桌面。**「连接桌面」默认使用 RDP 子会话**，沿用 0.9.0 的设置、凭据和自动化接口。旧项目可继续通过 `alongdeskctl.exe`、SDK 或 MCP 操作这条路线。

`AlongDesk.exe --full` 在同一个双语 Host 中选择 [Full](HeadlessSession/README.zh-CN.md)，加 `--connect` 才登录。默认仍为 `rdp`。两条路线共用登录凭据。Full 支持 GPU 预览和人工接管。两条路线均支持 Worker 自动化、MCP 和 Computer Use。Full 登录可能中断主桌面声音。

连接 Full 时，[跨会话音频路由](HeadlessSession/docs/audio-relay.zh-CN.md) 自动接入主桌面已有和新开的兼容共享播放流。Full 默认整体静音。两边分别在 Windows 音量合成器中调节 **AlongDesk · 主桌面** 和 **AlongDesk · Full**，各应用音量照常调节，音箱总音量共享。首次安装和更新会短暂重启 Windows Audio。`Open.ps1 -KeepFullAudio` 让 Full 启动时出声，`-NativeMainAudio` 跳过转播。

下次启用音频路由连接 Full 时，AlongDesk 会将插件迁移到当前默认播放设备，保留第三方音效。设备和组件匹配时跳过服务重启。安装、迁移、重置和卸载会短暂中断播放和录音。重置或卸载前请退出 Full，再使用设置页或本机管理员终端操作。

## RDP 画面选项

在「设置 → RDP 帧缓冲区重定向」中可选「系统默认」「开启」「关闭」。系统默认不读写该可选属性。改动在下次连接时应用，状态栏和 [Host 接口](docs/interfaces.zh-CN.md)会显示控件读回值或回退情况。

**工具栏 → [画面对比](docs/usage.zh-CN.md#画面对比)** 在 Full 轮测 WGC 和两种 DXGI，在 RDP 还测试原生 RDP 和省电模式。约 20 秒后分别标出最高可见帧率和最低 P95 延迟。可选择任一有效结果应用。

Full 自动使用 GPU 预览。**RDP GPU 共享纹理预览**默认关闭。勾选后可在 WGC、DXGI 低延迟、DXGI 同步显示和 WGC 仅查看省电之间切换。省电模式在无人接管且没有 Worker 时请求暂停原生画面。RDP 在人工使用侧键、横滚轮或相对移动时按需启动子桌面输入助手。可另选连接帧间隔，非默认值短暂影响机器上同时连接的远程会话。详见[实测和限制](docs/rdp-child-session.zh-CN.md)。

并排保留原版时用 `AlongDesk.exe --portable` 启动，单独保存偏好并跳过安装登记及按需任务同步。`--preview-test` 使用临时测试配置。各版本共用单实例和管道，切换前核对当前 Host。

## RDP 子会话原理

AlongDesk 基于 Windows 原生子会话（Child Sessions）机制，在同一台电脑上建立独立的第二交互桌面，并将其呈现在一个普通窗口中。

它在 Windows 系统层级中的分叉位置如下：

```text
物理机与 Windows 内核
└── 同一 Windows 用户账户（共享文件系统、已安装程序、用户目录）
    │
    ├── 主会话 (Session 1) ── 绑定物理显示器与物理键鼠
    │   └── 默认桌面 (WinSta0\Default)
    │       └── 主桌面进程与窗口（日常使用；Win+Tab 虚拟桌面也同在这一层，共用焦点与光标）
    │
    └── 子会话 (Child Session) ── AlongDesk 从这一层分叉，画面呈现在主桌面的窗口内
        └── 独立默认桌面 (WinSta0\Default) ── 独立的前台焦点、光标位置与键盘布局
            └── 子桌面进程与窗口（后台软件、自动化脚本与 Computer Use 操作）
```

- **相比虚拟机 / Windows Sandbox**：分叉点在操作系统与账户层之下，无需维护系统镜像、不重装软件，本地文件直接互通；
- **相比 `Win + Tab` 虚拟桌面或同会话隐藏桌面**：分叉点在会话（Session）层，拥有独立的会话 ID 与输入队列，后台点击、打字不会抢占物理光标与活动窗口。

子桌面窗口可随时打开查看或人工接管，也可切换为画中画、半透明穿透悬浮窗，或收起至系统托盘在后台持续运行。

## 后台通用 Computer Use

AlongDesk 内置完整的 Windows 桌面感知与执行层，使各类 AI Agent 无需额外的 Computer Use 插件，即可在后台独立桌面中操作任意 Windows 软件：

- **语义与视觉双模观察**：优先读取经过剪枝的 UI Automation（UIA）控件树、焦点状态与文档正文（支持常规桌面应用及 WebView2 / XAML 界面），降低纯视觉截图开销；对自绘画布、游戏或任务栏/托盘等场景，提供单窗口（WGC）与全子桌面截图及多坐标系映射。
- **跨模态连续执行**：支持在单次请求中编排控件操作、文本批量输入、快捷键与坐标点击/拖拽的复合序列（`steps`），可在批内等待新弹出的模态框或系统原生「打开 / 另存为」文件对话框并平滑交接焦点。
- **后台隔离与随时接管**：任务执行期间自动隔离查看窗误触并按需锁定纯英文键盘布局，避免输入法候选框干扰快捷键，结束后自动恢复原状；用户可随时通过界面或热键暂停自动化并人工接管桌面。

## 开始使用

1. 环境要求：**Windows 10 或 Windows 11（x64）**。发行包内置 .NET 10 桌面运行时，将 `AlongDesk-0.9.1-win-x64.zip` 完整解压并保留同目录的 `runtime` 文件夹即可。
2. 右键 `AlongDesk.exe`，选择「以管理员身份运行」（从受限终端或隔离桌面环境启动时，可执行 `alongdeskctl.exe host.start`）。
3. 点击「连接桌面」。本地无密码账户将直接建立连接；使用密码或 Windows Hello PIN 的账户首次连接时需输入一次系统密码（默认通过 Windows DPAPI 在本机加密保存，后续可直接连接，也可随时在设置中清除）。状态显示「已就绪」后即可使用。
4. 通过子桌面开始菜单或工具栏「启动程序…」运行所需应用。若不希望系统开机自启程序在子桌面中重复运行，可在连接前开启「设置 → 新建子桌面时跳过登录自启动」。

## 会话控制

- **隐藏窗口**：收起至系统托盘并保持显示连接，子桌面应用与自动化继续运行；双击托盘图标可重新打开。
- **断开（保留应用）**：关闭显示连接并停止自动化执行器，已打开的程序继续在子会话后台运行。
- **结束子桌面**：注销子会话并关闭其中所有程序（执行前请先保存工作）。

分辨率、画中画/穿透模式、音频重定向、剪贴板共享与输入法设置详见[使用指南](docs/usage.zh-CN.md)。

连接失败时，从工具栏或托盘打开[诊断与修复](docs/diagnostics.zh-CN.md)。也可用 `alongdeskctl diagnostic.check` 在 Host 未运行时只读检查。修复前请确认共享影响。

## 接入方式

- **命令行与 Agent Skill（`alongdeskctl.exe`）**：将包内的 [SKILL.md](SKILL.md)（或 `skills/alongdesk/`）提供给支持本地命令调用的 Agent（如 Claude Code、Codex、Antigravity 等），即可跨进程驱动子桌面完成观察、执行与状态恢复，零额外配置。详见[通用 Agent 接入](docs/computer-agent.zh-CN.md)。
- **MCP Server（`alongdesk-mcp.exe`）**：通过标准 stdio 接入支持 MCP 的客户端。推荐使用 `--toolset agent`（6 个托管工具，单次调用即可执行动作并附带截图返回），同时兼容包含 27 个细分工具的完整模式。详见 [MCP 与 Computer Use](docs/mcp-computer-use.zh-CN.md)。
- **C# 与 Python 开发接口**：包内提供 `sdk/AlongDesk.Client.dll`、直连管道桥 `alongdeskctl worker.bridge` 及 Python 客户端 `examples/alongdesk_client.py`。针对高频视觉与排障场景，支持按需开启 WGC 共享内存视频流、动作回放记录与子会话静音音频采样。详见 [C# 客户端与示例](docs/client-quickstart.zh-CN.md) 及 [Worker 接口说明](docs/executor-interface.zh-CN.md)。

常规网页任务建议优先使用主会话的浏览器工具；确需在子桌面启动浏览器（例如无值守操作 Windows 原生文件对话框）时，由于主子会话共用用户目录，请指定独立的 `--user-data-dir` 或通过 `profileName` 隔离配置目录，避免浏览器单实例机制将窗口合并回主桌面。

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

在 Windows x64 环境下使用 PowerShell 7 与 **.NET SDK 10.0.x**、Visual Studio C++ x64 工具与 Windows SDK，于仓库根目录执行：

```powershell
dotnet build .\AlongDesk.sln -c Release
.\scripts\package.ps1
```

构建产物输出至 `artifacts/` 目录，详见[构建与发布说明](docs/release.zh-CN.md)。

## 许可证

项目源码采用 [GPL-3.0-only](LICENSE) 许可证，第三方组件与安全边界说明见 [THIRD_PARTY.zh-CN.md](THIRD_PARTY.zh-CN.md) 与 [SECURITY.zh-CN.md](SECURITY.zh-CN.md)。
