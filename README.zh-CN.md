# AlongDesk

**让后台程序拥有自己的前台。**

[![Release](https://img.shields.io/github/v/release/HaoW-Tao/AlongDesk?label=Release)](https://github.com/HaoW-Tao/AlongDesk/releases)
[![Stars](https://img.shields.io/github/stars/HaoW-Tao/AlongDesk?style=flat&label=Stars&color=EAB308)](https://github.com/HaoW-Tao/AlongDesk/stargazers)
![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4)
![Architecture](https://img.shields.io/badge/Native%20Session-No%20Driver-2EA043)
![Agent Ready](https://img.shields.io/badge/AI%20Agent-MCP%20%C2%B7%20Skill%20%C2%B7%20SDK-7C3AED)
[![License](https://img.shields.io/badge/License-GPL--3.0-blue)](LICENSE)

[English](README.md) · **简体中文** · [下载发行包](https://github.com/HaoW-Tao/AlongDesk/releases) · [系统要求](#系统要求) · [快速开始](#快速开始) · [实测数据](#实测数据) · [接入方式](#接入方式) · [架构解析](#架构解析)

本项目工作在 Windows 会话（Session）层。两个会话共用当前账户已安装的软件、配置和本地文件，同时各自拥有独立的桌面句柄、键鼠输入与前台焦点。

## 后台运行与独立输入

AlongDesk 在同一台电脑上为当前用户创建一个独立的后台 Windows 会话。AI Agent 和自动化程序可以在其中操作应用，你仍可在主会话中正常使用电脑。

两个会话分别维护光标位置、按键状态和前台活动窗口。后台程序执行点击、拖拽、组合键或切换窗口时，主会话的物理键鼠和当前窗口焦点不受干扰。

针对中文输入法可能拦截快捷键的问题，托管自动化任务默认在后台会话中使用英文键盘布局，任务结束后自动恢复。主会话的输入法保持原有设置。

需要处理登录、验证码或其他人工操作时，点击「暂停并接管」即可暂停自动化并释放已按下的键鼠。完成操作后，点击「恢复自动化」继续执行任务。

查看窗支持普通窗口、置顶画中画和半透明穿透悬浮窗。即使将窗口隐藏到系统托盘，后台会话中的应用仍可保持正常的画面合成与 GPU 硬件渲染。

## 两种 Windows 会话路线

AlongDesk 提供标准 RDP 子会话和实验性 Full 无头交互会话。两条路线共用同一套查看窗口、GPU 图像传输通道、自动化执行器与客户端接口。

### RDP · 标准子会话

Windows 提供了基于远程桌面控件的子会话机制，允许当前用户在本机建立第二个交互会话。AlongDesk 将其作为默认路线，兼顾系统兼容性与使用便利性。

RDP 支持本地空密码账户直接连接。连接后可以在原生 RDP 画面、GPU 共享纹理预览和 Eco 省电模式之间切换。

### Full · 原生无头交互会话

Full 基于 Windows 实验性无头会话接口 `EXPERIMENTAL_WTSCreateHeadlessSession` 构建。将该底层接口补齐为具备独立显示、键鼠输入、混音前音频分流与自动化的完整会话环境，在开源项目中仍属少见。

微软公开文档仅提供了有限的函数与参数说明。围绕这一接口，AlongDesk 自行实现了 Session 0 临时服务、会话内可信控制端、显示模式管理与跨会话 GPU 画面直传，打通了**完全脱离 RDP 控件栈的原生交互会话**。

针对无头会话登录导致主控制台失声的问题，AlongDesk 还集成了自研的 [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) 音频引擎。通过系统混音前的音频分流与跨会话转播，主会话和 Full 会话可以分别调节音量。

从身份验证、会话创建到断开重连与注销回收，以上能力均已集成到同一个主程序中。用户可以直接切换会话路线，无需单独部署服务或配置独立的自动化环境。

| 特性 | RDP | Full |
|---|---|---|
| 会话类型 | 标准子会话 | 原生无头会话 |
| RDP 控件 | 使用 | 无需 |
| 本地空密码 | 支持 | 需要密码 |
| GPU 画面直传 | 可选 | 默认启用 |
| 音频 | RDP 重定向 | 分会话混音 |
| 自动化接口 | 完整支持 | 完整支持 |

[会话路线说明](docs/session-routes.zh-CN.md) · [Full 实现与验证](HeadlessSession/docs/design.zh-CN.md) · [跨会话音频路由](HeadlessSession/docs/audio-relay.zh-CN.md)

## 跨会话 GPU 图像传输

原生 RDP 图形通道的画面更新受远程桌面图形栈及其帧率调度影响。针对本机高分辨率、高刷新率预览，AlongDesk 开发了独立的跨会话 GPU 图像传输通道。

后台会话通过 WGC 或 DXGI 桌面复制直接采集 GPU 中的画面纹理，再通过跨会话共享纹理交给主会话显示，省去整帧 CPU 内存回读和视频编解码环节。

即使使用标准 RDP 子会话，也可以独立启用这条 GPU 通道。在核显与独显并存的电脑上，AlongDesk 会自动协商两个会话共同可用的显卡。

| 预览方案 | 适用场景 |
|---|---|
| WGC | 高刷新率、持续流畅预览 |
| DXGI 低延迟 | 实时操控、降低画面延迟 |
| DXGI 同步显示 | 稳定画面更新节奏 |
| Eco 省电 | RDP 后台挂机与低负载监看 |
| 原生 RDP | 兼容性优先 |

两条路线均支持预设及自定义分辨率，覆盖 16:9、16:10、21:9、5K、8K 等显示规格。自定义宽度范围为 640–8192 像素，高度为 480–8192 像素。

刷新率可以自由输入正整数，不受预设档位限制。实际生效的显示模式与可达到的帧率取决于 Windows、显卡、驱动及应用自身的渲染能力。

查看窗支持等比缩放、原始像素显示和局部裁切，并根据画面位置自动换算点击坐标。人工查看与自动化程序的独立窗口采集可以同时运行。

## 录制与回看

点击「录制」可同步保存伴随桌面整屏或指定窗口的画面与键鼠事件。默认原始尺寸、60 FPS、录入指针。录制期间仍可运行自动化或暂停接管。此功能需要本机安装 FFmpeg 与 ffprobe。[面板与离线回看](docs/usage.zh-CN.md) · [录制接口和产物格式](docs/interfaces.zh-CN.md)

如需实机验证，可在 RDP 和 Full 路线下各运行一次 [`--recording-live` 测试](docs/release.zh-CN.md)，对照子会话内以管理员身份运行的测试窗口收到的输入，核验整屏与单窗口录制。测试不抢占主桌面前台。

## 内置后台 Computer Use

AlongDesk 内置面向 AI Agent 和自动化程序的后台执行器，开箱提供 MCP 服务、命令行、多 Agent Skill、Python 与 C# 客户端。

- **界面观察**：优先读取 Windows 应用的控件结构，获取按钮、菜单、输入框和列表等界面信息。遇到自绘画布、游戏或系统托盘时，再按需获取单窗口或整张会话截图。
- **复合操作**：支持在单次请求中连续执行最多 16 个步骤。打开「另存为」窗口、等待文件对话框出现、输入文件名并确认保存，整个过程可以在同一批操作中完成。
- **执行回执**：记录输入发送情况、已完成步骤及后续观察结果。遇到超时、连接中断或意外弹窗时，Agent 可以根据已有记录判断如何继续，避免重复执行。
- **环境与实例隔离**：支持新建会话时临时跳过常规登录自启动项，也可按应用分配独立配置目录，便于浏览器等单实例软件在两个会话中分别运行。

对于计算机视觉和实时识别任务，AlongDesk 还提供最高 120 FPS 的单窗口共享内存帧流。视觉程序可以直接读取连续画面，独立于人工查看使用的 GPU 预览通道。

[通用 Agent 接入](docs/computer-agent.zh-CN.md) · [MCP 服务](docs/mcp-computer-use.zh-CN.md) · [Worker 与扩展能力](docs/executor-interface.zh-CN.md)

## 系统要求

AlongDesk 支持 Windows 10 / 11 x64。发行包内置 .NET 10 桌面运行时。

**主程序、Worker、录制、输入组件及测试均须以管理员身份运行。** `alongdeskctl.exe` 和 `alongdesk-mcp.exe` 继承调用方权限，普通权限的 IDE 和 Python 脚本可直接通过标准输入输出调用。需要管理员权限的本地操作仍要从管理员终端执行。

默认 RDP 路线同时支持本地空密码账户与有密码账户；Full 路线需要 Windows 11 25H2 及非空的 Windows 账户密码。Windows Hello PIN 无法替代账户密码，本机环境可通过主程序内的[诊断与修复](docs/diagnostics.zh-CN.md)检查。

## 快速开始

1. **下载发行包**：从 [Releases](https://github.com/HaoW-Tao/AlongDesk/releases) 下载 Windows x64 版本，完整解压至独立目录，保留随包运行时和配套组件。
2. **建立会话**：以管理员身份运行 `AlongDesk.exe`，点击「连接桌面 · RDP」。首次使用有密码的账户时，按提示输入 Windows 登录密码。
3. **启动应用**：等待后台会话就绪，点击「启动程序…」，或通过后台会话的开始菜单打开应用。

使用 RDP 时，可以打开「设置 / Settings…」，勾选「RDP GPU 共享纹理预览」并保存，启用独立的高刷新率画面传输通道。

本地空密码账户可以直接连接 RDP。建立连接期间，AlongDesk 会按需临时调整本机空密码登录限制，并在登录完成后恢复原策略。

若从隔离终端或 Agent 子进程启动主程序，可执行 `.\alongdeskctl.exe host.start`，将主程序拉起至当前主会话的交互桌面。

<details>
<summary><b>使用 Full 会话</b></summary>

首次连接前，点击「切换到 Full（实验）」，再点击「连接桌面 · Full」。此操作只切换当前路线，需要长期使用时可在设置中保存默认路线。

也可以通过命令行选择 Full。

```powershell
.\AlongDesk.exe --full
```

选择 Full 并自动发起连接。

```powershell
.\AlongDesk.exe --full --connect
```

Full 默认启用跨会话音频路由，后台会话初始静音。首次安装或更新音频组件时，Windows 音频服务可能短暂重启。

如需跳过音频插件，可以在设置中选择原生音频模式。已有后台登录时，请先保存工作并结束当前会话，再切换路线。

</details>

### 常用操作

| 操作 | 效果 |
|---|---|
| 隐藏窗口 | 收起至托盘，保持后台运行 |
| 显示窗口 | 从托盘重新打开查看窗 |
| 暂停并接管 | 暂停自动化并释放键鼠 |
| 允许人工操作 | 解除仅查看限制 |
| 恢复自动化 | 将操作交还给自动化任务 |
| 停止自动化 | 结束任务，保留已打开的应用 |
| 断开（保留应用） | 停止自动化，保留后台登录 |
| 结束子桌面 | 注销后台会话，关闭其中的应用 |

如果暂停后查看窗仍处于仅查看状态，请点击「允许人工操作」。需要快速接管时，可以在设置中启用全局热键 `Ctrl+Shift+Space`。

分辨率、刷新率、启动项抑制、输入法及音频选项见[使用指南](docs/usage.zh-CN.md)。

## 实测数据

以下数据来自 2026 年 12 月 25 日的 AlongDesk v1.0.0 本机测试，共记录 134 组常规画面测试结果。

### 测试环境

| 项目 | 测试配置 |
|---|---|
| 操作系统 | Windows 11 Pro 25H2，Build 26200.9711 |
| 处理器与内存 | Ryzen 7 9800X3D · 64 GB（2 × 32 GB） |
| 显卡与驱动 | GeForce RTX 5070 Ti 16 GB GDDR7 · 616.64 |
| 显示器 | 4K 240Hz 显示器 |
| 采样时间 | 30 秒 |

后台会话运行带逐帧唯一编号的 D3D11 全屏动态场景，在两端合成输出中读取并配对帧号，统计实际画面更新及跨会话延迟。

### 主屏可见帧率

RTX 5070 Ti 16 GB · 4K 240Hz 显示器 · 单位 FPS

| 后台会话设置 | 原生 RDP | RDP WGC | RDP DXGI | Full WGC |
|---|---:|---:|---:|---:|
| 1080p 144 Hz | 91.40 | 143.87 | 139.90 | 143.97 |
| 1080p 240 Hz | 105.77 | 237.17 | 234.57 | 239.03 |
| 1440p 165 Hz | 90.80 | 164.73 | 161.87 | 165.00 |
| 1440p 240 Hz | 102.10 | 239.93 | 232.60 | 238.73 |
| 4K 120 Hz | 70.30 | 119.90 | 117.83 | 120.00 |
| 4K 240 Hz | 85.07 | 239.97 | 234.27 | 238.67 |

后台会话设为 4K 240 Hz 时，原生 RDP 在主屏测得 85.07 FPS。切换至 GPU 共享纹理通道后，RDP WGC 达到 **239.97 FPS**，Full WGC 达到 238.67 FPS。

在覆盖 16:9、16:10 和 21:9 的 40 个分辨率与刷新率组合中，两条路线采用 WGC 时，各有 39 组达到目标刷新率的 99% 以上。

### GPU 利用率与省电模式

在同一张 RTX 5070 Ti 16 GB 上，将后台会话设为 4K 240 Hz，显示器保持 4K 240Hz，对比五种 RDP 预览方案。

| 预览方案 | 主屏可见 FPS | 整卡平均利用率 |
|---|---:|---:|
| 原生 RDP | 85.07 | 41.3% |
| WGC | 239.97 | 29.4% |
| DXGI 低延迟 | 234.27 | 27.6% |
| DXGI 同步显示 | 219.17 | 28.3% |
| Eco 省电 | 32.50 | 6.0% |

需要长时间监看后台进度时，可以选择「WGC · 仅查看省电」。在本次测试中，Eco 将画面更新节奏降至约 32.50 FPS，整卡平均利用率由 WGC 模式下的 **29.4% 降至 6.0%**。

整卡利用率包含测试程序与同时运行的其他应用。Eco 会暂停冗余的原生 RDP 输出，同时影响源程序的实际画面提交节奏。

### 内存与显存占用

在 Ryzen 7 9800X3D、64 GB 内存和 RTX 5070 Ti 16 GB 的测试平台上，主程序以隐藏模式启动、尚未连接后台会话时，24 次采样的私有工作集中位数为 **20.1 MiB**。

连接后统一使用 WGC 预览。下表统计 AlongDesk 相关进程的私有工作集与专用显存中位数，单位均为 MiB。

| 后台会话设置 | RDP 内存 | RDP 显存 | Full 内存 | Full 显存 |
|---|---:|---:|---:|---:|
| 1080p 144 Hz | 222.0 | 129.8 | 81.4 | 83.9 |
| 1440p 240 Hz | 263.3 | 188.7 | 118.9 | 129.8 |
| 4K 240 Hz | 306.0 | 404.4 | 168.3 | 248.0 |

同一平台上，Full 自动模式选择 DXGI 后，1440p 240 Hz 预览的内存和专用显存分别为 116.6 MiB 和 114.8 MiB。

上述数据覆盖主程序及相关采集、执行和辅助进程。后台会话中的 Windows 系统进程与用户应用需要另外占用资源。

<details>
<summary><b>跨会话延迟与传输方案完整对照</b></summary>

使用上述 Ryzen 7 9800X3D、RTX 5070 Ti 16 GB 与 4K 240Hz 显示器平台，选取 9 个 16:9 代表档位对比不同传输方案。

**RDP 子会话**

| 预览方案 | 平均帧率达成率 | 跨会话 P50 | 跨会话 P95 |
|---|---:|---:|---:|
| 原生 RDP | 66.3% | 6.01 ms | 13.56 ms |
| WGC | 99.8% | 3.72 ms | 5.17 ms |
| DXGI 低延迟 | 97.9% | 2.74 ms | 4.94 ms |
| DXGI 同步显示 | 95.9% | 3.65 ms | 5.76 ms |
| Eco 省电 | 18.3% | — | — |

**Full 无头交互会话**

| 预览方案 | 平均帧率达成率 | 跨会话 P50 | 跨会话 P95 |
|---|---:|---:|---:|
| 自动 | 99.2% | 1.21 ms | 4.33 ms |
| WGC | 99.8% | 1.20 ms | 4.36 ms |
| DXGI 同步显示 | 99.9% | 3.65 ms | 5.09 ms |

帧率达成率按各档主屏可见帧率除以目标刷新率计算，再取平均值。延迟列分别取各档对应分位数的中位数。

跨会话延迟从后台会话画面合成完成开始，计时至主会话首次观察到同一帧为止，不包含显示器物理扫描与面板响应。

在 4K 240 Hz 档位，RDP DXGI 低延迟模式的跨会话中位延迟为 2.41 ms，Full WGC 为 2.07 ms。

Eco 暂停原生输出后无法进行相同的后台独立读回，因此未列出跨会话延迟。

</details>

<details>
<summary><b>自定义刷新率与 8K 后台输出测试</b></summary>

使用上述 Windows 11 Pro 25H2、Ryzen 7 9800X3D、RTX 5070 Ti 16 GB 和 64 GB 内存测试平台，将预览窗移至屏幕外，在后台会话的合成输出端独立采样。

| 路线 | 后台会话设置 | 采样时间 | 实际输出 |
|---|---|---:|---:|
| RDP | 3008×1692 @ 421 Hz | 10 秒 | 420.90 FPS |
| Full | 3008×1692 @ 421 Hz | 10 秒 | 418.90 FPS |
| Full | 7680×4320 @ 480 Hz | 40 秒 | 479.00 FPS |

这些结果展示后台会话的自定义显示与高刷新率输出能力。测试机的物理主屏为 4K 240 Hz，主屏可见帧率仍受实际显示链路限制。

</details>

<details>
<summary><b>测试方法与本机复验</b></summary>

常规实验在后台会话运行带唯一帧号的 D3D11 动态场景，同时读取后台会话和主会话的合成输出，并对重复帧进行去重。

两端出现的相同帧按时间戳配对，用于计算跨会话延迟。资源采样分别记录进程私有工作集、GPU 专用显存和 NVIDIA 整卡利用率。

每个常规档位保留一次有效的 30 秒测试结果。独立读回工具可能合并连续更新，因此可见帧数与目标帧数的差额不能全部归因于传输丢帧。

如需比较自己电脑上的预览方案，请在后台会话空闲时打开普通查看窗口，点击「画面对比」，选择测试帧率并点击「开始对比」。

也可以通过命令行运行。

```powershell
.\alongdeskctl.exe viewer.benchmark --params '{"fps":144}' --timeout 75
```

内置画面对比使用滚动测试图案，适用于本机各方案之间的比较，与上述 D3D11 实验采用不同的测试源和采样方式。

测试期间请保持查看窗口完整可见、不透明、无遮挡，并启用等比缩放。

[RDP 子会话与 GPU 预览实测](docs/rdp-child-session.zh-CN.md) · [Full 测试与音频实测](HeadlessSession/docs/testing.zh-CN.md)

</details>

## 接入方式

两条会话路线共用同一套自动化接口。支持 MCP 的客户端可以直接加载随包服务，本地 Agent 可以使用 Skill 和命令行，常驻程序可以通过 Python 或 C# 客户端接入。

### MCP Server

发行包内置标准 stdio MCP 服务。通用 AI Agent 推荐使用 `agent` 工具集，共 10 个工具。其中 6 个管理自动化任务，另外 4 个用于枚举录制源、开始录制、查看进度和停止录制。

将以下配置中的路径替换为实际解压目录。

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

`agent` 模式由 Host 跨调用保存任务上下文，支持执行回执及操作后截图。需要更细粒度控制时，可使用默认的 `all` 工具集，共 31 个工具。

[MCP 配置与工具说明](docs/mcp-computer-use.zh-CN.md)

### Agent Skill 与 CLI

AlongDesk 提供统一的 [SKILL.md](SKILL.md)，支持 Codex、DeepSeek Harness、Claude Code 和 Antigravity。在发行包目录使用 PowerShell 7 安装 Skill：

```powershell
pwsh -NoProfile -File .\skills\alongdesk\install-skill.ps1 -Target all
```

查询当前主机与后台任务状态：

```powershell
.\alongdeskctl.exe computer.status
```

安装脚本会将 Skill 部署至上述 Agent 的用户技能目录。使用源码仓库时，将安装脚本路径替换为 `.\scripts\install-skill.ps1`。

无需安装 Skill 也可以直接使用命令行创建托管任务。

```powershell
.\alongdeskctl.exe computer.open --json '{"openRequestId":"task-01"}'
```

[通用 Agent 接入指南](docs/computer-agent.zh-CN.md) · [Host 与命令行接口](docs/interfaces.zh-CN.md)

### Python 与 C# SDK

Python 客户端位于 `examples/alongdesk_client.py`，支持直连后台执行器、界面观察、键鼠操作、截图和共享内存窗口帧流。图像可以交给 NumPy、OpenCV 等工具继续处理。

C# 客户端基于 .NET 10，发行包提供 `sdk/AlongDesk.Client.dll` 及可运行的示例程序，适用于常驻应用和自动化工具集成。

[Worker 与 Python 接口](docs/executor-interface.zh-CN.md) · [C# 客户端快速上手](docs/client-quickstart.zh-CN.md)

## 方案对比

| 对比项 | 虚拟桌面 | 消息 / 注入 | 虚拟机 | 修改 termsrv.dll | 原生 RDP<br>环回子会话 | AlongDesk |
|---|:---:|:---:|:---:|:---:|:---:|:---:|
| 独立键鼠与焦点 | 否 | 视实现 | 是 | 是 | 是 | 是 |
| 复用本机环境 | 是 | 是 | 需配置 | 是 | 是 | 是 |
| 原生无头会话 | — | — | — | 否 | 否 | Full |
| GPU 纹理直传 | — | — | 视平台 | 需另配 | 否 | 是 |
| 会话音频 | 共用 | 共用 | 独立 | 重定向 | 重定向 | Full 分控 |
| 内置 Computer Use | 否 | 否 | 否 | 否 | 否 | 是 |
| 免装额外驱动 | 是 | 视实现 | 视平台 | 是 | 是 | 是 |
| 免改系统文件 | 是 | 视实现 | 是 | 否 | 是 | 是 |
| 独立系统沙箱 | 否 | 否 | 是 | 否 | 否 | 否 |

Windows 原生 RDP 环回子会话已经具备独立键鼠和前台焦点，也能复用当前账户的软件与文件。AlongDesk 在此基础上提供跨会话 GPU 共享纹理直传、内置自动化和人工接管。选择 Full 还可脱离 RDP 控件栈，分别调节两个会话的音量。

## 架构解析

AlongDesk 负责 Windows 会话管理、跨会话图像传输、键鼠输入与自动化执行。WinPcmFork 负责 Full 路线的音频分流，外部 Agent 和客户端负责具体业务逻辑。

```text
同一台 Windows 电脑 · 当前用户账户
│
├── 主会话
│   ├── 物理键鼠、当前输入法与前台应用
│   ├── AlongDesk.exe · 主程序与查看窗
│   └── AI Agent / MCP / CLI / SDK
│
│       ▲ 画面、界面结构与执行回执
│       │
│       │ WGC / DXGI 画面采集
│       │ D3D11 跨会话 GPU 共享纹理
│       │ 本机通信与输入控制
│       ▼
│
└── 后台会话 · RDP 或 Full
    ├── 独立桌面、键鼠输入队列与前台焦点
    ├── Windows 应用、DWM 合成与 GPU 渲染
    ├── WinPcmFork · Full 跨会话音频路由
    └── alongdesk-worker.exe · 自动化执行器
```

<details>
<summary><b>1. Host、Worker 与会话生命周期</b></summary>

主程序 `AlongDesk.exe` 在主会话中运行，负责登录凭据、连接管理、查看窗口、GPU 预览与托管自动化任务。

`alongdesk-worker.exe` 根据启动参数承担不同职责，包括后台自动化、RDP 画面采集及 Full 会话内控制。各角色按需启动，独立管理通信和退出流程。

```mermaid
flowchart TB
    subgraph MAIN["主会话"]
        USER["用户"]
        CLIENT["AI Agent / MCP / CLI / SDK"]
        HOST["AlongDesk Host"]
        VIEW["GPU 查看窗"]
    end

    subgraph SERVICE["系统服务会话"]
        BROKER["FullBroker"]
    end

    subgraph BACKGROUND["后台会话"]
        SEAT["Full Seat"]
        WORKER["Worker"]
        CAPTURE["画面采集"]
        APP["Windows 应用"]
    end

    USER --> HOST
    CLIENT --> HOST
    HOST -->|"RDP 子会话"| APP
    HOST -->|"Full"| BROKER
    BROKER --> SEAT
    HOST <-->|"本机通信"| WORKER
    WORKER --> APP
    APP --> CAPTURE
    CAPTURE -->|"GPU 共享纹理"| VIEW
```

查看窗口、自动化任务与后台登录会话分别管理生命周期。

| 操作 | 后台登录 | 已打开应用 | 自动化 |
|---|---|---|---|
| 隐藏窗口 | 保留 | 运行 | 运行 |
| 暂停并接管 | 保留 | 运行 | 暂停 |
| 停止自动化 | 保留 | 运行 | 停止 |
| 断开连接 | 保留 | 保留 | 停止 |
| 结束会话 | 注销 | 关闭 | 停止 |

隐藏查看窗时可以停止不必要的预览采集。断开后重新连接可以复用已有登录，结束会话则由 Windows 注销该会话并释放其应用资源。

[Host 与会话接口](docs/interfaces.zh-CN.md)

</details>

<details>
<summary><b>2. RDP 与 Full 会话创建机制</b></summary>

RDP 路线通过 `WTSEnableChildSessions` 启用 Windows 子会话功能，按需创建微软 RDP ActiveX 控件，并通过本机回环地址和 `ConnectToChildSession` 属性建立子会话连接。

Full 路线通过 `FullHost.dll` 动态检查 Windows 无头会话接口，使用受保护的运行目录和独立的临时系统服务完成登录。

```text
主会话 · AlongDesk Host
    │
    ├── 检查系统入口与账户凭据
    ├── 准备受保护的运行目录
    │
    ▼
Session 0 · FullBroker
    │
    ├── 绑定当前活动控制台
    ├── 创建 Full 类型的无头交互会话
    ├── 验证新会话身份
    │
    ▼
后台会话 · Full Seat
    │
    ├── 显示模式与输入控制
    ├── 音频状态与自动化回执
    └── 建立可信通信
```

Host 与 Full Seat 通过命名管道通信，核对进程身份、会话编号和登录时间戳，确保控制请求交给当前登录实例。

断开连接时保留 Full 登录及控制端。结束会话时调用系统停止接口，确认登录实例退出后再执行资源清理及音频恢复。

[Full 实现与验证](HeadlessSession/docs/design.zh-CN.md) · [会话路线说明](docs/session-routes.zh-CN.md)

</details>

<details>
<summary><b>3. GPU 共享纹理管线与 0.221 ms 内部传输实测</b></summary>

人工查看和自动化视觉采集使用独立的图像通道。前者面向整会话预览，后者面向单窗口连续帧读取。

```mermaid
flowchart LR
    SCENE["后台会话图像"]
    SCENE --> CAP["WGC / DXGI"]
    CAP --> GPU["D3D11 共享纹理"]
    GPU --> VIEW["主会话交换链"]
    CAP -.-> MEM["共享内存回退"]
    MEM --> VIEW

    SCENE --> WIN["单窗口 WGC"]
    WIN --> FRAME["共享内存帧流"]
    FRAME --> CV["Python / C# / OpenCV"]
```

采集端与显示端通过 Adapter LUID 匹配共同可用的显卡。后台会话将画面复制到 D3D11 共享纹理，主会话通过键控互斥量取得纹理并提交至交换链。

DXGI 采集支持在 GPU 上合成独立硬件光标。预览采用最新帧交接策略，主端繁忙时可以跳过尚未消费的旧帧。

RDP 的 DXGI 路径失败时可以尝试 WGC，再回退至原生 RDP。Full 自动模式优先尝试 DXGI，其次使用 WGC 共享纹理，必要时使用限帧共享内存传输。

**内部传输分段实测**

在 RTX 5070 Ti 16 GB 与 4K 240Hz 显示器平台上，将后台会话设为 2560×1440 @ 240 Hz，使用 RDP DXGI 低延迟模式。

独立计时实验连续采样 7 秒，获得 1,628 个有效配对帧。

| 处理阶段 | 耗时中位数 |
|---|---:|
| 取得画面纹理 | 0.038 ms |
| 提交共享纹理复制 | 0.010 ms |
| 跨会话纹理交接 | 0.076 ms |
| 主端复制与提交准备 | 0.081 ms |
| 内部传输总耗时 | 0.221 ms |

总耗时按每帧各阶段相加后取中位数，因此与各阶段中位数直接相加存在差异。

该指标覆盖采集取帧至主端调用画面提交接口前的软件处理阶段。会话刷新、Windows 画面合成和主屏显示等待会进一步影响最终可见延迟。

[RDP 与 GPU 预览机制](docs/rdp-child-session.zh-CN.md) · [早期实验记录](docs/rdp-evidence.zh-CN.md)

</details>

<details>
<summary><b>4. WinPcmFork 混音前音频分流</b></summary>

在已验证的 Windows 系统上，Full 登录会触发 Windows 音频服务切换主音频会话，导致原主会话的播放流受到静音策略影响。

[WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) 将音频处理模块接入 Windows 共享模式音频引擎，在端点混音及第三方声卡音效之前分离播放流，并结合系统音频事件识别其所属会话。

```text
主会话应用                      Full 会话应用
    │                              │
    ▼                              ▼
混音前播放流分离                  Full 播放流识别
    │                              │
主会话独立增益                    Full 独立增益
    │                              │
Session 0 同源时钟转播              │
    │                              │
    └──────────────┬───────────────┘
                   ▼
          系统音效与物理输出设备
```

主会话默认保持声音输出，Full 默认静音。两个会话可以分别调节总增益，各应用原有的音量控制仍然有效，扬声器或耳机的物理主音量由两者共享。

音频采样和处理保留在 Windows 音频引擎内完成，无需安装虚拟声卡驱动或向目标应用注入模块。

默认播放设备发生变化后，主程序会报告是否需要重新绑定音频路由。确认 Full 注销后，系统按设置检查主会话声音并在必要时尝试恢复。

[音频路由说明](HeadlessSession/docs/audio-relay.zh-CN.md) · [音频实测与验证](HeadlessSession/docs/testing.zh-CN.md)

</details>

<details>
<summary><b>5. Computer Use 执行器、复合动作与回执</b></summary>

自动化执行器支持托管模式与直连模式。托管模式由 Host 维护任务上下文及近期执行记录，适用于 MCP 和命令行 Agent。直连模式面向持续运行的 Python 与 C# 客户端。

动作执行和控制信号分别使用独立的通信通道，使暂停、取消及输入释放能够独立于普通操作进行处理。

```mermaid
flowchart TB
    AGENT["MCP / CLI"] --> HOST["托管任务与回执"]
    HOST --> ACTION["动作通道"]
    HOST --> CONTROL["控制通道"]
    SDK["Python / C# SDK"] --> ACTION
    SDK --> CONTROL

    ACTION --> WORKER["后台 Worker"]
    CONTROL --> WORKER

    WORKER --> UIA["UI Automation"]
    WORKER --> IMAGE["窗口与会话截图"]
    WORKER --> INPUT["键鼠输入"]
    WORKER --> STREAM["独立窗口帧流"]
```

观察层使用 Windows UI Automation，支持批量预取控件属性、裁剪无关容器以及按需截图。

复合操作支持 1–16 个步骤。批次内的 `window.wait` 可以等待并交接新出现的模态窗口，让后续输入继续作用于新的目标窗口。

操作通过 `operationId` 标识，执行回执分别报告输入发送情况、已完成步骤和后续观察结果。遇到超时或连接中断时，可以查询已有记录再决定是否重试。

独立窗口帧流使用 `ADFRM001` 双缓冲共享内存格式，支持 1–120 FPS，可供外部视觉程序直接读取。

[通用 Agent 协议](docs/computer-agent.zh-CN.md) · [Worker 接口](docs/executor-interface.zh-CN.md) · [输入接口](docs/input.zh-CN.md)

</details>

## 使用边界

AlongDesk 使用 Windows 原生会话和图形能力，无需安装内核驱动、向目标应用注入 DLL 或修改 Windows 远程桌面系统文件。

主会话与后台会话共用同一 Windows 用户账户，具有相同的用户文件访问范围及账户权限。请勿将后台会话作为运行不可信程序的安全沙箱。

部分应用只允许同一账户运行一个实例。对于 Chrome、Edge 等浏览器，建议使用独立的用户配置目录，避免新窗口被已有实例接管。

同一宿主和账户在同一时间管理一个后台登录会话。切换会话路线前，请先保存工作并结束当前后台会话。

[安全说明](SECURITY.zh-CN.md) · [应用场景](docs/scenarios.zh-CN.md) · [诊断与修复](docs/diagnostics.zh-CN.md)

## 文档与构建

<details>
<summary><b>使用指南与技术文档索引</b></summary>

| 使用与配置 | 开发与集成 |
|---|---|
| [使用指南](docs/usage.zh-CN.md) | [通用 Agent 接入](docs/computer-agent.zh-CN.md) |
| [会话路线与升级说明](docs/session-routes.zh-CN.md) | [MCP 与 Computer Use](docs/mcp-computer-use.zh-CN.md) |
| [应用场景](docs/scenarios.zh-CN.md) | [Host 与命令行接口](docs/interfaces.zh-CN.md) |
| [诊断与修复](docs/diagnostics.zh-CN.md) | [Worker 与扩展能力](docs/executor-interface.zh-CN.md) |
| [键鼠与输入法](docs/input.zh-CN.md) | [C# 客户端快速上手](docs/client-quickstart.zh-CN.md) |
| [Full 使用指南](HeadlessSession/README.zh-CN.md) | [接口命名约定](docs/interface-naming.zh-CN.md) |

| 技术实现 | 测试与发布 |
|---|---|
| [RDP 子会话与 GPU 预览](docs/rdp-child-session.zh-CN.md) | [RDP 实验记录](docs/rdp-evidence.zh-CN.md) |
| [Full 实现与验证](HeadlessSession/docs/design.zh-CN.md) | [Full 测试记录](HeadlessSession/docs/testing.zh-CN.md) |
| [跨会话音频路由](HeadlessSession/docs/audio-relay.zh-CN.md) | [构建与发布](docs/release.zh-CN.md) |

</details>

<details>
<summary><b>从源码构建</b></summary>

构建需要 Windows x64、PowerShell 7、.NET SDK 10.0.x 稳定版、Visual Studio C++ x64 生成工具、Windows SDK 10.0.26100.0，以及包含 CTest 的 CMake 3.21 或更高版本。

在仓库根目录初始化 WinPcmFork 子模块。

```powershell
git submodule update --init --recursive
```

构建托管项目。

```powershell
dotnet build .\AlongDesk.sln -c Release
```

打包脚本会编译两套原生组件并生成完整发行包。

```powershell
.\scripts\package.ps1 -OutputDirectory .\artifacts\release
```

详细的构建依赖、原生组件编译与发布校验流程见[构建与发布说明](docs/release.zh-CN.md)。

</details>

## 许可证与致谢

AlongDesk 采用 [GPL-3.0-only](LICENSE) 许可证开源。跨会话音频子模块 [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) 采用 MIT 许可证独立开源。

[第三方声明](THIRD_PARTY.zh-CN.md) · [安全说明](SECURITY.zh-CN.md)

致谢：[LINUX DO](https://linux.do)
