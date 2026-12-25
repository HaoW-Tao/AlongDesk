# AlongDesk · 伴随桌面

### 让后台程序拥有自己的前台。

**一台 Windows 电脑，两个互不抢焦点的独立桌面——把后台交给 AI 与自动化，把鼠标、键盘和当前窗口留给自己。**

[![Release](https://img.shields.io/github/v/release/HaoW-Tao/AlongDesk?label=Release)](https://github.com/HaoW-Tao/AlongDesk/releases)
[![Stars](https://img.shields.io/github/stars/HaoW-Tao/AlongDesk?style=flat&label=Stars&color=EAB308)](https://github.com/HaoW-Tao/AlongDesk/stargazers)
![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4)
![Architecture](https://img.shields.io/badge/Driverless-Zero%20Injection-2EA043)
![Agent Ready](https://img.shields.io/badge/AI%20Agent-MCP%20%C2%B7%20Skill%20%C2%B7%20SDK-7C3AED)
[![License](https://img.shields.io/badge/License-GPL--3.0-blue)](LICENSE)

[English](README.md) · **简体中文** · [下载 Windows 开箱即用包](https://github.com/HaoW-Tao/AlongDesk/releases) · [实测性能](#实机性能对比突破原生-rdp-瓶颈) · [底层架构深潜](#架构设计与底层原理点击展开) · [快速开始](#快速开始) · [接入 AI Agent](#接入-ai-agent-与代码) · [使用指南](docs/usage.zh-CN.md)

AlongDesk 在同一 Windows 用户账户下，直接从操作系统的**会话（Session）层**分叉出第二个完整交互桌面。两个桌面天然共用本机已安装的软件、登录态与本地文件，免维护虚拟机镜像、免重复配环境；同时伴随桌面拥有独立的鼠标光标、键盘队列与前台窗口焦点，结合**多方案跨会话 D3D11 GPU 共享纹理直传**、**独立全功能键鼠（含 3D 相对鼠标与输入法隔离）**、**内置后台通用 Computer Use 运行时**以及 `full` 路线下的自研 **[WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) 混音前分桌面音频引擎**，让后台任务全速运转的同时，你的主桌面全程零抢焦、零打断：

| 🖥️ 主桌面 · `Session 1`（你的日常前台） | ⚡ 伴随桌面 · `Session N`（独立的后台前台） |
| :--- | :--- |
| **物理键鼠与焦点完全归你**：正常写代码、开会、聊微信、全屏打游戏，输入法与剪贴板互不串扰 | **拥有自己的前台与光标**：独立焦点、五键鼠标、双轴滚轮、`Ctrl+Alt+M` 3D 相对鼠标与纯英文键盘锁 |
| **四种查看姿态随时切**：普通窗口 / 置顶画中画（PiP） / **半透明鼠标穿透悬浮窗（Ghost）** / 收进托盘 | **隐藏也不停渲染**：即使查看窗彻底收起，内部软件与 3D 画面仍保持完整 DWM 合成与 GPU 硬件加速 |
| **一键人工接管**：需要输验证码或确认时点工具栏**「暂停并接管」**，处理完一键恢复自动化 | **原生 AI Computer Use**：毫秒级读取剪枝 UIA 控件树 + 按需视觉截图 + 原生文件弹窗交接 + 幂等回执 |

---

## 为什么选择 AlongDesk？

在 Windows 上跑 AI Agent 的 Computer Use、桌面 GUI 自动化或挂机流水线，传统路线往往两头受堵：直接在本机跑会抢走物理鼠标和当前活动窗口，电脑没法同时干活；开虚拟机或 Windows Sandbox 动辄吃掉数 GB 内存，所有软件、登录态和本地文件都要重装搬运；至于系统自带的 `Win + Tab` 虚拟桌面，本质仍处于同一个 Windows 会话内，后台点一下照样让主桌面瞬间失焦。

| 关键特性 | `Win + Tab` 虚拟桌面 | 传统后台消息 / 进程注入 | 虚拟机 / Sandbox | 修改 `termsrv.dll` 等方案 | **AlongDesk** |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **独立的光标、键盘队列与前台窗口焦点** | ❌ 共用焦点与光标 | ⚠️ 最小化易停渲染或丢输入 | ✅ | ✅ | **✅ 原生会话级隔离** |
| **直接使用本机已装软件、配置与本地文件** | ✅ | ✅ | ❌ 需重装与同步文件 | ✅ | **✅ 零重装、同账户直通** |
| **运行开销（免跑第二套客户机操作系统）** | 极低 | 极低 | ❌ 数 GB 内存起步 | 低 | **✅ 轻量宿主（空闲 `20 MiB`）** |
| **高分高刷跨会话画面预览（突破 60 Hz）** | — | — | ⚠️ 视显卡直通而定 | ❌ 受限于 RDP 图形栈 | **✅ WGC / DXGI + D3D11 共享纹理** |
| **主/副桌面独立音频控制（互不抢声失声）** | ❌ | ❌ | ✅ | ⚠️ 仅基础重定向 | **✅ 自研 [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork)（[`full` 路线](#4-分桌面独立音频路由full-路线)）** |
| **内置 AI Computer Use（MCP / Skill / SDK）** | ❌ | ❌ | ❌ 需自行搭桥 | ❌ | **✅ UIA 语义 + 视觉 + 回执 + 接管** |
| **零内核驱动、零 DLL 注入、零改系统文件** | ✅ | ❌ 易触发防护或导致崩溃 | ✅ | ❌ 系统更新易失效 | **✅ 纯系统原生机制** |
| **操作系统与账户级强安全沙箱边界** | ❌ | ❌ | ✅ | ❌ | ❌ *共用当前账户权限* |

---

## 核心优势

### 1. 一个宿主，两条原生会话路线（`rdp` + `full`）

单个 `AlongDesk.exe` 宿主统一抽象并管理两条 Windows 原生会话后端。两条路线**均支持下拉选择常用预设或手动自定义分辨率（宽 `640–8192`、高 `480–8192`，覆盖 16:9 / 16:10 / 21:9 / `5K` / `8K`）与刷新率（`Hz`）**，且完全共用设置、本机 DPAPI 加密凭据、跨会话 GPU 预览引擎、Worker 执行器、CLI、SDK、MCP 工具名与 Computer Use 协议（详见[会话路线与升级说明](docs/session-routes.zh-CN.md)）：

| 路线 | 定位与适用场景 | 底层机制与运行特性 |
| :--- | :--- | :--- |
| **`rdp`**（默认） | 兼容性最广，开箱首选 | 基于 `WTSEnableChildSessions` 与按需创建的 RDP ActiveX。支持**本地空密码账户直连**；按所选或自定义刷新率（`Hz`）自动配置连接节奏并在就绪后还原，随时在原生画面、GPU 共享纹理预览与 `Eco` 仅查看省电模式间无损切换。 |
| **`full`**（可选） | 原生无头高刷显示与分桌面独立混音 | 基于 `EXPERIMENTAL_WTSCreateHeadlessSession`、Session 0 临时服务 Broker 与会话内可信 Seat，彻底脱离 RDP 控件。支持预设与自定义分辨率、刷新率（实际模式以 Windows 显示回读为准），默认启用分桌面独立音频路由。 |

### 2. 多方案、高性能跨会话画面传输

- **WGC + DXGI 双主力采集与多级平滑回退**：同时提供 **WGC（`Windows Graphics Capture`）** 与 **DXGI 桌面复制**（含 HLSL 着色器硬件鼠标指针合成）两套 GPU 采集链路，可与下游游戏工具或视觉脚本的窗口级 WGC 采集并行共存；同时保留 `rdp` 原生画面兜底、`Eco` 仅查看省电模式（请求暂停后台冗余原生输出）以及 `full` 自动多级协商（`同显卡 DXGI` → `WGC GPU` → `CPU 共享内存` 兼容回退）。
- **D3D11 跨会话共享纹理零编码直传**：伴随会话采集到的桌面纹理在显存内经 Keyed-Mutex 跨会话共享纹理直接移交主会话交换链呈现，省去整帧 CPU 内存回读与视频编解码流水线（`2K 240Hz` 实测从采集取帧到主端 `Present` 提交前合计仅 **`0.221 ms`**）。
- **多显卡协商、自适应呈现与无软件帧率上限**：在核显 + 独显或多独显机器上自动协商两端共同可用的 `AdapterLUID`；不透明 RDP WGC 查看窗根据所在物理显示器刷新率与供帧速度自动切换同步/立即提交。分辨率与刷新率不设人为软件白名单，吞吐上限仅取决于硬件与系统显示调度。

### 3. 独立全功能键鼠、3D 相对鼠标与输入法隔离

- **独立光标焦点与智能视口映射**：伴随桌面维护独立的活动窗口、光标坐标与按键按下状态；等比智能缩放、1:1 原始像素及局部裁切视口自动对齐点击与拖拽坐标。
- **五键鼠标、双轴滚轮与 3D 相对鼠标捕获**：双路线完整支持五键鼠标（`left/right/middle/x1/x2`）、纵横双轴滚轮以及 `sendInput` / `rdp` 扫描码输入通道。聚焦可交互 GPU 预览后按 **`Ctrl+Alt+M`** 即可锁定本地光标并直传未缩放相对位移，流畅操控 3D 游戏或建模软件视角（按 **`Esc`** 或失焦立即释放）。
- **任务期英文键盘锁定与防误触接管**：自动化任务期默认将伴随桌面锁定为纯英文键盘布局（关闭任务自动还原），杜绝中文输入法候选框拦截快捷键，同时主桌面照常输入中文；任务运行中自动启用查看窗点击保护防误触，随时点工具栏**「暂停并接管」**（或启用可选全局热键，预设 `Ctrl+Shift+Space`）暂停并人工接管。

### 4. 分桌面独立音频路由（`full` 路线）

Windows 原生机制在创建 `full` 无头交互会话时会将主控制台音频策略增益清零，导致主桌面物理失声。AlongDesk 集成了自研的 MIT 开源混音前音频分叉引擎 **[WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork)**（零虚拟声卡驱动、零目标进程 DLL 注入，挂载于 `audiodg.exe` 共享模式 SFX 链最前端并经 Session 0 同源时钟零漂移转播）：

- **双桌面独立混音条**：在主桌面与 Full 桌面的 Windows 原生音量合成器中分别提供 **`AlongDesk · 主桌面`** 与 **`AlongDesk · Full`** 独立总控，同时完整保留各应用原有独立音量条与第三方声卡音效。
- **默认静音、设备热迁与自动恢复**：Full 启动默认整体静音以免后台突然出声（首次安装或更新音频组件时会短暂重启一次 `Windows Audio`）；切换耳机或音箱后在下次路由登录时自动单次迁移绑定；确认注销后自动探测主桌面输出并在持续无声时按依赖恢复音频服务（详见 [Full 跨会话音频路由](HeadlessSession/docs/audio-relay.zh-CN.md)）。

### 5. 面向实战的后台通用 Computer Use

- **UIA 控件树语义优先 + 按需视觉截图**：优先读取批量预取并剪枝空容器后的 UI Automation 控件树（支持 Win32、WPF、WinForms、WebView2 与 XAML），毫秒级定位读写控件、大幅节省视觉 Token；遇到自绘画布、系统托盘或游戏画面再按需截取单窗口或全桌面图像。
- **单次复合 `steps`、原生文件框交接与断点回执**：单次请求可串联 1～16 步「快捷键唤出菜单 → 等待 Windows 原生『打开/另存为』模态框 → 校验焦点并极速注入路径 → 回车确认」，自动完成模态框焦点交接；通信超时可凭 `operationId` 查询 `dispatch` 真实执行回执，防止盲目重放副作用点击。
- **跳过开机自启与单应用配置沙盒**：新建伴随桌面时可临时跳过常规系统开机自启项（就绪后自动恢复），并支持按 `profileName` 为同款软件注入独立 `AppData` / `Temp` 目录，实现主/副桌面同账户隔离多开。

### 6. 引导式环境诊断与可控修复

工具栏与托盘内置中英双语非模态**诊断与修复中心**，覆盖 RDP 服务链、LSA 来宾映射、Microsoft 账户 `Windows Hello` 登录限制、Full 服务启动阶段、显卡传输降级（如提示为何落入约 30 FPS 内存传输回退）及音频端点变更等连接与运行期状态。每项系统级修复在用户确认前均清晰列出故障根因、影响范围以及是否支持回滚与恢复方式，绝不静默篡改登录策略，并由独立进程 `--watch-policy` 看守临时策略还原；同时支持离线 `alongdeskctl.exe diagnostic.check`、脱敏诊断包导出与随包单文件 `AlongDesk-环境诊断与修复.cmd`（详见[日志与诊断修复](docs/diagnostics.zh-CN.md)）。

---

## 实机性能对比：突破原生 RDP 瓶颈

> **v1.0.0 统一实测基准**：Windows 11 Pro 25H2 (`26200.9711`) · Ryzen 7 9800X3D · GeForce RTX 5070 Ti · 64 GB RAM · 主屏 `3840×2160 @ 240 Hz` · 主桌面预览视口 `1280×720`。伴随桌面运行逐帧唯一编号的 D3D11 全屏动态场景，每档连续采样 **30 秒**，在主/副桌面合成输出端分别读回帧号逐帧配对去重（以下展示**主屏真实可见不同帧 FPS** 与**伴随桌面合成 → 主桌面合成的跨会话延迟中位数**）。

### 同机同场景：AlongDesk 跨会话 GPU 方案 vs 传统原生 RDP

传统原生 RDP 图形栈在高分辨率与高刷新率下会触发严重跳帧（`4K 240Hz` 下可见帧率跌至 `85.1 FPS`）；切换为 AlongDesk 的跨会话 GPU 共享纹理方案后，无论是默认 `rdp` 路线还是 `full` 无头路线，均可稳定跑满目标高刷，并将跨会话传输延迟压入 **1～3 毫秒**量级：

| 伴随桌面显示档位 | 传统原生 RDP 画面 | AlongDesk `rdp` · WGC（稳态满帧） | AlongDesk `rdp` · DXGI（超低延迟） | AlongDesk `full` · 无头 GPU（WGC） |
| :--- | :---: | :---: | :---: | :---: |
| **`1920×1080 @ 144 Hz`** | 91.4 FPS · `5.13 ms` | **143.9 FPS** · `1.85 ms` | **139.9 FPS** · `2.56 ms` | **144.0 FPS · `1.16 ms`** |
| **`1920×1080 @ 240 Hz`** | 105.8 FPS · `5.15 ms` | **237.2 FPS** · `5.03 ms` | **234.6 FPS · `2.28 ms`** | **239.0 FPS · `2.62 ms`** |
| **`2560×1440 @ 165 Hz`** | 90.8 FPS · `6.63 ms` | **164.7 FPS** · `2.57 ms` | **161.9 FPS** · `2.82 ms` | **165.0 FPS · `1.48 ms`** |
| **`2560×1440 @ 240 Hz`** | 102.1 FPS · `6.01 ms` | **239.9 FPS** · `5.34 ms` | **232.6 FPS · `3.19 ms`** | **238.7 FPS · `1.96 ms`** |
| **`3840×2160 @ 120 Hz`** | 70.3 FPS · `11.33 ms` | **119.9 FPS** · `3.72 ms` | **117.8 FPS · `2.32 ms`** | **120.0 FPS · `1.02 ms`** |
| **`3840×2160 @ 240 Hz`** | 85.1 FPS · `9.46 ms` | **240.0 FPS** · `8.40 ms` | **234.3 FPS · `2.41 ms`** | **238.7 FPS · `2.07 ms`** |

- **全矩阵满帧覆盖 + 自由自定义无上限**：在 `720p@60Hz` 至 `4K@240Hz`（涵盖 16:9 主流屏、16:10 笔记本屏及 `3440×1440` 21:9 带鱼屏）的双路线各 **40 组**完整测试中，两条路线均在 **39 / 40 组**中达到 **99% 以上**目标可见帧率；同时支持任意自定义宽高与 `Hz`——实测非标自定义 **`3008×1692 @ 421 Hz`**（输出 `~420 FPS`）与极限 **`8K (7680×4320) @ 480 Hz`**（`full` 连续 40 秒伴随桌面实测合成 **`479.0 FPS`**，主屏 `240Hz` 满帧接收 **`239.9 FPS`**）均稳定跑通。
- **`0.221 ms` 极速内部搬运**：在 `2K 240Hz` 1,628 帧逐阶段硬件计时中，AlongDesk 自身的「采集取帧 → GPU 复制 → 跨会话共享纹理交接（仅 **`0.076 ms`**）→ 主端 `Present` 提交前准备」中位总耗时仅 **`0.221 ms`**（仅占双端 240Hz 刷新合成周期的约 **2.5%**）。
- **轻量常驻与按需省电**：未连接空闲态 Host 私有工作集仅 **`20.1 MiB`**；`2K 240Hz` 满载预览期间 AlongDesk 自身进程组仅占 **`117～271 MiB` RAM / `115～189 MiB` VRAM**；`rdp` 后台挂机切入 `Eco` 仅查看省电模式后，同场 `4K 240Hz` 整机 GPU 占用可直接从 **`29.4%` 降至 `6.0%`**。

<details>
<summary><b>📊 点击展开：RDP / Full 分路线全方案横向数据、资源占用明细与本机一键复验命令</b></summary>

#### 1. `rdp` 路线五种预览方案综合表现（9 个代表性 16:9 档位均值 / 中位数）

| 评价维度 | 原生 RDP | **WGC GPU（默认推荐）** | **DXGI 低延迟（操控推荐）** | DXGI 同步显示 | Eco 仅查看省电 |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **9 档平均可见帧率达成率** | 66.3% | **99.8%** | 97.9% | 95.9% | 18.4%（主动降频） |
| **最低一秒帧率达成率均值** | 60.3% | **98.8%** | 93.8% | 93.8% | 17.7% |
| **跨会话延迟（P50 / P95）** | 6.01 / 13.56 ms | 3.72 / 5.17 ms | **2.74 / 4.94 ms** | 3.65 / 5.76 ms | —（暂停原生输出） |
| **源提交至主屏全程（P50 / P95）** | 13.97 / 18.10 ms | 12.46 / 13.65 ms | **9.73 / 12.27 ms** | 18.71 / 21.00 ms | 33.59 / 36.45 ms |
| **最佳适用场景** | 无可用共享 GPU 时的兼容兜底 | 日常监看、办公与满帧平滑显示 | 实时键鼠操作、3D 游戏或下游并行窗口 WGC 捕获 | 固定同步排队对照 | 纯后台低功耗挂机盯屏 |

#### 2. `full` 路线三种 GPU 方案综合表现（9 个代表性 16:9 档位均值 / 中位数）

| 评价维度 | **自动模式（实际优选 DXGI 低延迟）** | **WGC GPU** | DXGI 同步显示 |
| :--- | :---: | :---: | :---: |
| **9 档平均可见帧率达成率** | 99.2% | **99.8%** | **99.9%** |
| **最低一秒帧率达成率均值** | 95.0% | 97.8% | **98.9%** |
| **跨会话延迟（P50 / P95）** | **1.21 / 4.33 ms** | **1.20 / 4.36 ms** | 3.65 / 5.09 ms |
| **源提交至主屏全程（P50 / P95）** | 8.97 / **11.66 ms** | **8.66** / 11.79 ms | 10.93 / 12.73 ms |
| **最佳适用场景** | 默认首选（优先同卡 DXGI，失败自动回退 WGC / 内存传输） | 高分高刷稳定满帧预览 | 同步呈现节奏对照 |

#### 3. AlongDesk 自身进程组内存与专用显存占用（中位数）

| 运行状态 / 显示档位 | `rdp` 路线（RAM / 专用 VRAM） | `full` 路线（RAM / 专用 VRAM） | 口径说明 |
| :--- | :---: | :---: | :--- |
| **Host 未连接空闲态** | **20.1 MiB** / `0 MiB` | **20.1 MiB** / `0 MiB` | 仅打开管理窗口、未启动伴随会话 |
| **`1920×1080 @ 144 Hz` 动态预览** | 222–226 MiB / 113–130 MiB | **76–81 MiB** / **76–84 MiB** | Host + 采集/Seat + 辅助进程私有工作集之和 |
| **`2560×1440 @ 240 Hz` 动态预览** | 263–271 MiB / 174–189 MiB | **117–119 MiB** / **115–130 MiB** | 若计入伴随桌面 Windows 系统进程，总内存约 `1.3 GiB` |
| **`3840×2160 @ 240 Hz` 动态预览** | 306–311 MiB / 309–404 MiB | **126–168 MiB** / **216–248 MiB** | 4K 240Hz 连续满载预览 |

#### 4. 在你的电脑上一键复验

连接就绪、伴随桌面空闲且查看窗完整可见时，点击工具栏 **「画面对比」** 或在终端执行以下命令，即可在本机实测各预览档位（RDP 五档 / Full 三档）的真实可见帧率与 P95 延迟（内置对比使用 GDI 滚动测试源，无需安装额外工具）：

```powershell
.\alongdeskctl.exe viewer.benchmark --params '{"fps":144}' --timeout 75
```

更多历史实验细节见 [RDP 子会话与 GPU 预览实测](docs/rdp-child-session.zh-CN.md) 与 [Full 测试与音频实测](HeadlessSession/docs/testing.zh-CN.md)。

</details>

---

## 架构设计与底层原理（点击展开）

AlongDesk 将系统分叉点精准卡在**同一 Windows 用户账户之下、桌面与输入队列之上**，并采用「`AlongDesk` 管会话/显示/输入/自动化 + `WinPcmFork` 管混音前跨会话音频 + 下游 Agent/工具管业务策略」的清晰分层：

```text
同一台 Windows 电脑 · 同一用户账户（直接共用本地文件、登录态与已装软件）
│
├── 主会话 · WinSta0\Default（你的日常桌面）
│   ├── 物理键鼠与当前前台工作（全程零抢焦、零打断）
│   └── AlongDesk.exe 查看窗 ◄──────┐  普通窗 / 画中画 / 穿透窗 / 托盘
│                                   │
│                     [ WGC / DXGI 多方案桌面采集 ]
│                     [ 跨会话 D3D11 GPU 共享纹理 ]
│                     [ 多显卡 LUID 协商与呈现调度 ]
│                                   │
└── 伴随会话 · 独立的 WinSta0\Default ─┘  可选 rdp 子会话 / full 无头
    ├── 独立前台、光标、五键 / 3D 相对鼠标与任务期英文键盘锁定
    ├── 自研 WinPcmFork 同源时钟音频路由（full，双桌面独立音量条）
    └── alongdesk-worker.exe ◄── MCP / CLI Skill / 120FPS 窗口帧流
```

点击下方任意模块，展开查看完整的跨会话拓扑图、逐帧耗时链路与底层工程拆解：

<details>
<summary><b>🧩 1. 全局跨会话进程拓扑与 <code>alongdesk-worker.exe</code> 单二进制五角色解耦</b></summary>

AlongDesk 横跨 **主桌面会话（Session 1）**、**系统服务会话（Session 0）**、**伴随桌面会话（Session N）** 与 **Windows 音频引擎进程（`audiodg.exe`）** 四个系统边界协同工作：

```mermaid
flowchart TB
    subgraph External["外部接入层"]
        USER["人工查看与键鼠接管"]
        AGENT["AI Agent · MCP / CLI Skill"]
        SDK["下游程序 · C# SDK / Python"]
    end

    subgraph MainSession["主桌面 · Session 1"]
        HOST["AlongDesk.exe · 统一管理宿主"]
        COORD["SessionCoordinator · 双路线会话协调"]
        COMP["ComputerSessions · 托管任务状态机"]
        VIEW["GpuPreview · D3D11 交换链查看器"]
        SPK["DesktopSpeaker · 音频路由控制器"]
    end

    subgraph ServiceSession["系统服务 · Session 0"]
        BROKER["FullBroker.exe · Full 临时服务"]
        RX["WinPcmFork 同源时钟接收流"]
    end

    subgraph CompanionSession["伴随桌面 · Session N"]
        SEAT["Full Seat · 会话常驻控制"]
        CAP["PreviewCapture · WGC / DXGI 采集"]
        WORK["WorkerLoop · UIA / 输入 / 帧流执行器"]
        APPS["浏览器 / 游戏 / 桌面业务软件"]
    end

    subgraph AudioGraph["Windows 音频引擎 · audiodg.exe"]
        APO["WinPcmForkEffect.dll · SFX 混音前分叉"]
    end

    USER --> HOST
    AGENT --> HOST
    SDK --> HOST
    SDK -.->|"双管道直连 / 120FPS 共享内存"| WORK

    HOST --> COORD
    HOST --> COMP
    HOST --> VIEW
    HOST --> SPK

    COORD -->|"WTSEnableChildSessions"| APPS
    COORD --> BROKER
    BROKER -->|"WTSCreateHeadlessSession"| SEAT
    BROKER --> RX

    SEAT --> APPS
    COMP --> WORK
    WORK --> APPS
    APPS --> CAP
    CAP -->|"跨会话 D3D11 Keyed-Mutex 共享纹理"| VIEW

    SPK --> APO
    RX --> APO
    APPS --> APO
```

为了保证**断开预览或停止 AI 自动化时绝不误杀伴随桌面内正在运行的软件与音频路由**，`alongdesk-worker.exe` 按启动参数拆分为 **5 种独立生命周期角色**：

| 启动角色 | 驻留位置 | 独立生命周期 | 核心职责 |
| :--- | :--- | :--- | :--- |
| **`--full-seat`** | 伴随桌面（`full`） | 随 Full 登录全程常驻 | 绑定管道 PID/SessionId/登录时间握手，负责显示模式请求、混音同步、人工输入与批次回执 |
| **`--rdp-preview`** | 伴随桌面 | 仅在开启 GPU 查看窗期间运行 | 执行 WGC / DXGI 桌面帧抓取并写入跨会话 D3D11 共享纹理；隐藏窗口即刻停采省电 |
| **`--pointer-seat`** | 伴随桌面（`rdp`） | 按需随扩展鼠标激活 | 补齐传统 RDP 控件缺失的 X1/X2 侧键、横向滚轮与未缩放 3D 相对鼠标位移注入 |
| **`--launch-helper`** | 伴随桌面 | 单次启动瞬态进程 | 处理环境变量注入、`profileName` 目录沙盒重定向与跨会话应用拉起 |
| **常规 `WorkerLoop`** | 伴随桌面 | 仅在自动化任务期间运行 | 提供动作/控制双命名管道、剪枝 UIA 树、窗口截图、`ADFRM001` 120FPS 帧流与静音音频采样 |

</details>

<details>
<summary><b>🔀 2. 双会话构建引擎：<code>rdp</code> 子会话与 <code>full</code> 无头会话的统一抽象及崩溃自愈租约</b></summary>

上层 `SessionCoordinator` 通过统一的 `ISessionBackend` 接口屏蔽底层差异，使所有 CLI、SDK、MCP 工具与 GPU 查看器无需关心伴随桌面由哪条机制创建：

```mermaid
flowchart LR
    API["统一接口 · CLI / MCP / SDK / UI"] --> CO["SessionCoordinator"]
    CO --> RDP["RdpSessionBackend"]
    CO --> FULL["FullSessionBackend"]

    RDP --> R1["临时刷新率与空密码策略租约"]
    R1 --> R2["WTSEnableChildSessions + ActiveX"]
    R2 --> DESK["独立的伴随交互桌面 (独立 WinSta0)"]

    FULL --> F1["FullHost.dll + 受保护运行目录"]
    F1 --> F2["Session 0 FullBroker.exe"]
    F2 --> F3["EXPERIMENTAL_WTSCreateHeadlessSession"]
    F3 --> F4["可信 Full Seat 握手"]
    F4 --> DESK
```

- **`rdp` 路线的无残留临时租约设计**：当用户指定高刷新率（如 `144` / `240` / `480 Hz`）或使用本地空密码账户直连时，Host 仅在建立连接瞬间临时写入 `DisplayRefreshRate` / `DWMFRAMEINTERVAL`（`max(1, 1000 / hz)` ms）或空密码登录策略，**连接就绪、失败或超时后立即恢复原值**，同时配备 20 秒超时计时器、启动恢复日志与独立进程 `--watch-policy` 看守——哪怕宿主进程被强制结束，系统注册表策略也会自动还原。
- **`full` 路线的零 RDP 栈与可信运行目录**：Host 在受 ACL 保护的 `%ProgramData%\AlongDesk\FullRuns\Full-<guid>` 中部署固定原生载荷并拉起临时 `FullBroker.exe`，创建原生无头会话并在新桌面启动 `--full-seat`，通过核验命名管道对端 PID、会话 ID 与登录时间戳完成双向可信绑定，彻底绕开全部 RDP 图形与输入控件。

</details>

<details>
<summary><b>⚡ 3. 跨会话 GPU 图形管线与 <code>0.221 ms</code> 逐帧生命周期拆解</b></summary>

AlongDesk 在内部将**「给人看的跨会话高刷查看窗」**与**「给 AI / OpenCV 用的高频窗口视觉流」**彻底拆成互不阻塞的独立通道：

```mermaid
flowchart LR
    SCENE["伴随桌面 DWM / 目标应用窗口"]

    SCENE -->|"桌面级 WGC / DXGI"| CAP["PreviewCapture (AlongDesk.Preview.dll)"]
    CAP -->|"同 LUID GPU CopyResource"| SHARED["跨会话 D3D11 Keyed-Mutex 共享纹理"]
    CAP -.->|"无共享 GPU 时 ~30FPS 兜底"| SHM_FALL["跨会话共享内存回退"]
    SHARED --> SWAP["Host DXGI 交换链 (自适应 / 立即呈现)"]
    SHM_FALL --> SWAP

    SCENE -->|"兼容兜底"| AX["原生 RDP ActiveX 控件"]

    SCENE -->|"窗口级 CreateForWindow"| FSTREAM["Worker FrameStreamService"]
    FSTREAM -->|"ADFRM001 v1 双缓冲共享内存 (1-120 FPS)"| CV["Python numpy / OpenCV / C# SDK"]
```

- **一帧画面跨越两个 Windows 会话到底花多少时间？**（基于 `2560×1440 @ 240 Hz` DXGI 低延迟模式 `1,628` 帧硬件时间戳逐段实测中位数）：

```text
T0 伴随桌面源应用提交新帧
 │  ├─ 伴随桌面自身刷新与 DWM 合成等待 ....... 4.305 ms (随子桌面 Hz)
T1 伴随桌面合成输出就绪
 │  ├─ [AlongDesk] DXGI / WGC 捕获桌面纹理 ... 0.038 ms ┐
 │  ├─ [AlongDesk] GPU 复制指令提交共享纹理 .. 0.010 ms │ 内部搬运合计
 │  ├─ [AlongDesk] 跨会话 Keyed-Mutex 交接 ... 0.076 ms │ 仅 0.221 ms
 │  └─ [AlongDesk] 主端复制、裁切与提交准备 .. 0.081 ms ┘ (全链路 ~2.5%)
T2 主端调用交换链 Present(0)
 │  └─ 主桌面 DWM 选帧合成与 240Hz 刷新等待 .. 4.328 ms (最快 1.023 ms)
T3 主桌面合成图像更新完成
```

- **为什么高负载下不会积压历史旧帧？** 跨会话共享纹理采用单槽最新帧交接 + 采集端 `8 ms` 写锁超时跳帧机制，配合低延迟模式 `Present(0)` + `SetMaximumFrameLatency(1)`：一旦主桌面短暂繁忙，采集端自动释放当前帧并在下一拍直接抓取 Windows 合并后的最新桌面状态，绝不让用户看到几秒前的积压画面。不透明 RDP WGC 查看窗另内置 `PreviewPacing` 自适应控制器（供帧达主屏刷新率 `97%` 时同步平滑呈现，低于 `85%` 或偶发阻塞时秒切立即呈现，跨显示器拖动自动重配）。

</details>

<details>
<summary><b>🔊 4. 破局无头会话失声：自研 <code>WinPcmFork</code> 混音前音频分叉架构（<code>full</code> 路线）</b></summary>

- **Windows 原生痛点**：当系统通过无头会话创建第二个交互登录时，Windows 音频服务会将活动控制台焦点切走，把主桌面的音频策略增益直接清零——不装内核虚拟声卡驱动或不注入应用进程，传统方案几乎无解。
- **AlongDesk × WinPcmFork 零驱动解法**：自研子模块 [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) 将轻量级音效组件 `WinPcmForkEffect.dll` 透明挂载在 `audiodg.exe` **共享模式 SFX 音效链最前端**（早于第三方声卡空间音效与硬件端点混音），配合 `AudioSrv ETW` 会话流身份关联与 Session 0 同源时钟接收流，在音频引擎内部直接完成跨会话转播与三级独立控音：

```text
主桌面应用（音乐 / 浏览器 / 会议）     Full 桌面应用（游戏 / 网页 / 提示音）
             │                                       │
             ▼                                       ▼
  audiodg.exe · WinPcmForkEffect          audiodg.exe · WinPcmForkEffect
  ├─ 保留主桌面各应用独立音量条           ├─ 施加「AlongDesk · Full」总增益
  ├─ 施加「AlongDesk · 主桌面」增益       └─ 保留 Full 内各应用独立音量条
  └─ 混音前零漂移分叉 ─► Session 0 同源时钟接收流 ┐
                                                  ▼
                              第三方声卡音效 & 物理扬声器 / 耳机总音量
```

- **主机侧与会话内零 PCM 搬运开销**：全部 PCM 音频帧始终留在 Windows 音频引擎内部流转，Host（`DesktopSpeaker`）与 `Full Seat` 之间仅通过命名管道同步音量百分比、静音状态与默认播放设备变更标记（`fullAudioRebindRequired`），共调用 11 个原生 `WPF_*` 接口，并在确认注销后通过 `probe` 静音探测自动守护主桌面声音恢复。

</details>

<details>
<summary><b>🤖 5. 双模式 Computer Use 引擎、动作/控制双管道与会话生命周期状态机</b></summary>

AlongDesk 同时满足**「无状态 CLI / MCP Agent 逐步调用」**与**「高频 C# / Python 程序持久直连」**两类自动化需求，并在底层通过双管道避免长耗时动作阻塞紧急暂停：

```mermaid
flowchart TB
    subgraph AgentMode["托管模式 · 面向 AI Agent"]
        MCP_CLI["alongdesk-mcp (6 工具) / alongdeskctl computer.*"]
        HOST_CS["Host ComputerSessions · 跨调用持久化上下文与幂等回执表"]
    end

    subgraph DirectMode["直连模式 · 面向高频脚本与工具箱"]
        SDK_PY["AlongDesk.Client (.NET 10) / Python worker.bridge"]
    end

    MCP_CLI --> HOST_CS
    HOST_CS --> WC["WorkerClient"]
    SDK_PY --> WC

    WC -->|"动作管道 Action Pipe"| LOOP["伴随桌面 WorkerLoop"]
    WC -->|"独立控制管道 Control Pipe (抢占暂停 / 取消 / 释放键鼠)"| LOOP

    LOOP --> UIA["批量预取剪枝 UIA 控件树"]
    LOOP --> STEP["1-16 步复合 steps + 原生文件弹窗焦点交接"]
    LOOP --> IME["任务期纯英文键盘锁定 (plainLayout) + 内存态防误触盾"]
```

- **为什么暂停、隐藏、断开互不干扰？** 会话状态机严格区分**查看器状态**、**自动化 Worker 状态**与**Windows 登录会话状态**：

| 用户或 Agent 操作 | 伴随桌面登录态 | 桌面内已打开的软件 | 自动化 Worker | `full` 独立音频路由 |
| :--- | :---: | :---: | :---: | :---: |
| **隐藏查看窗到托盘 / 切穿透悬浮窗** | ✅ 保留 | ✅ 继续运行与 GPU 渲染 | ✅ 全速继续 | ✅ 保留 |
| **点击「暂停并接管」** | ✅ 保留 | ✅ 保留（开放人工键鼠） | ⏸️ 暂停并释放已按住键鼠 | ✅ 保留 |
| **停止自动化 / `computer.close`** | ✅ 保留 | ✅ 保留 | ⏹️ 停止并还原输入法锁 | ✅ 保留 |
| **断开连接（`session.disconnect`）** | ✅ 保留后台登录 | ✅ 保留现场，约 `0.5s` 重连附着 | ⏹️ 停止 | ✅ 保留原设备绑定 |
| **结束桌面（`session.logoff`）** | 🔴 注销会话 | 🔴 全部关闭 | ⏹️ 停止 | 🔄 解绑并复查主桌面声音 |

</details>

---

## 典型并行场景

- **AI Agent 后台全自动干活，前台专心写代码**：让 Claude Desktop、Codex、Cursor、Claude Code、DeepSeek Harness 或 Antigravity 在伴随桌面内操控浏览器、企业客户端与本地 Office/专业软件，自动完成跨软件填表、原生文件框上传下载与 GUI 回归测试，彻底告别物理鼠标被 AI 抢着乱跑。
- **游戏 / 视觉自动化工具箱免置顶满帧运行**：下游 Python / C# 视觉工具通过 `ADFRM001` 共享内存以最高 `120 FPS` 零闪烁读取目标窗口画面并注入五键/扫描码输入；伴随桌面即使完全收进系统托盘，3D 游戏客户端依然保持前台焦点与完整 GPU 帧率。
- **耗时 GUI 工作流同机双开盯屏**：将视频导出、3D 渲染、大批量客户端导出或需要保持窗口激活的软件丢进伴随桌面，主桌面切一个半透明鼠标穿透小窗（`Ghost`）挂在屏幕角落实时瞄进度，遇到弹窗随时一键暂停接管。

---

## 快速开始

1. **解压即用**：在 **Windows 10 或 Windows 11（x64）** 上完整解压 `AlongDesk-1.0.0-win-x64.zip`，保留可执行文件同目录的 .NET 10 `runtime/` 文件夹（零额外运行时安装）。
2. **启动并连接**：右键 `AlongDesk.exe` 选择**「以管理员身份运行」**，点击**「连接桌面」**即可使用默认 `rdp` 路线（连接后可在设置或工具栏开启 **GPU 共享纹理预览** 获得高刷低延迟画面）；若需使用 `full` 路线，可执行 `AlongDesk.exe --full`（附加 `--connect` 自动登录；从受限终端拉起可执行 `alongdeskctl.exe host.start`）。
3. **登录与运行应用**：本地空密码账户在 `rdp` 路线下直接连接；有密码账户（`full` 路线需非空账户密码，Windows Hello PIN 不能代替账户密码）输入一次密码后，可选择在登录成功后经本机 Windows DPAPI 加密保存。状态变为**「已就绪」**后，点击工具栏**「启动程序…」**或使用伴随桌面开始菜单打开任意软件。

### 日常查看与会话控制速查

| 操作 / 快捷键 | 作用 |
| :--- | :--- |
| **窗口 / 画中画 / 穿透悬浮窗** | 在标准窗口、置顶小窗（PiP）与**半透明鼠标穿透悬浮窗（Ghost）**间即时切换 |
| **`Ctrl+Alt+M`（`Esc` 释放）** | 在聚焦且可交互的 GPU 预览窗内开启/退出 3D 视角未缩放相对鼠标捕获 |
| **暂停并接管（工具栏 / 可选热键）** | 点击工具栏**「暂停并接管」**（或在设置中启用全局热键，预设 `Ctrl+Shift+Space`）立即暂停自动化、释放键鼠并人工操作 |
| **隐藏到托盘 / 断开连接 / 结束桌面** | 隐藏托盘保持一切全速运行；断开连接停止 Worker 但保留后台已开软件；结束桌面正式注销伴随会话 |

更多预设/自定义分辨率与刷新率、启动项抑制、输入法策略及音频说明详见[使用指南](docs/usage.zh-CN.md)。

---

## 接入 AI Agent 与代码

`rdp` 与 `full` 两条会话路线完全共用同一套工具名与协议（打开或连接时可选传 `"route": "full"`；省略则沿用当前路线，新安装默认 `"rdp"`）：

### 1. MCP Server（Claude Desktop / Cursor / Windsurf / Cline 等）

随包内置零外部依赖的 `alongdesk-mcp.exe`。通用 Agent 推荐使用 `--toolset agent`（收敛为 `computer_open / status / observe / act / control / close` 6 个托管工具，单次动作直接返回执行回执与后置截图；默认 `--toolset all` 暴露全部 27 个细分工具）：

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

### 2. CLI 与 Agent Skill（Codex / DeepSeek Harness / Claude Code / Antigravity 等）

无需常驻 MCP：直接让支持本地命令的 Agent 读取 [SKILL.md](SKILL.md)（随包镜像于 `skills/alongdesk/`，内置 Codex `agents/openai.yaml`），或运行一键部署脚本自动注册到本机各 Agent 全局技能目录：

```powershell
# 一键部署到 Codex / DeepSeek Harness / Claude Code / Antigravity 全局技能目录（源码目录用 .\scripts\install-skill.ps1）
pwsh -NoProfile -File .\skills\alongdesk\install-skill.ps1 -Target all

.\alongdeskctl.exe computer.describe
.\alongdeskctl.exe computer.status
.\alongdeskctl.exe computer.open --json '{"openRequestId":"task-01"}'
```

### 3. Python 与 C#（.NET 10）高频视觉流与类型化 SDK

- **Python**：使用 `examples/alongdesk_client.py` 配合 `alongdeskctl.exe worker.bridge` 持久管道桥接，内置 `AlongDeskFrameReader` 可读取最高 **120 FPS** 的 `ADFRM001` 窗口级共享内存视频流（零编码直转 `numpy` / OpenCV），并支持离线飞行记录回放包与伴随会话静音音频采样。
- **C# (.NET 10)**：直接引用 `sdk/AlongDesk.Client.dll` 强类型客户端，完整可运行示例见 `examples/QuickStart/` 与[客户端快速上手](docs/client-quickstart.zh-CN.md)。

---

## 架构原则与能力边界

- **零驱动、零注入、后台完整渲染**：不安装内核驱动、不向目标进程注入 DLL、不修改 `termsrv.dll` 等系统文件；伴随桌面即使彻底隐藏到托盘，内部窗口依然保持完整的 DWM 与 GPU 硬件加速渲染。
- **交互隔离而非安全沙箱**：两个桌面运行在同一 Windows 用户账户下，共用文件系统与网络权限，不构成不可信恶意代码的安全隔离边界（详见[安全边界](SECURITY.zh-CN.md)）。对于 Chrome / Edge 等全局单实例软件，在伴随桌面启动时请配合 `profileName` 或独立 `--user-data-dir`，避免窗口合并回主桌面。
- **系统机制边界**：受 Windows 原生会话机制约束，同一宿主/账户同一时刻运行一个伴随桌面；`full` 路线依赖 Windows 实验性无头会话导出且需非空账户密码，在不支持的系统版本或空密码本地账户上可直接使用默认 `rdp` 路线。

---

## 文档导航

<details>
<summary><b>📚 点击展开：完整中英文技术文档与接口参考索引（11 篇）</b></summary>

| 文档 | 内容范围 |
| :--- | :--- |
| [使用指南](docs/usage.zh-CN.md) | 安装、连接、预设与自定义分辨率/刷新率、画中画/穿透模式、相对鼠标、输入法与音频 |
| [会话路线与升级说明](docs/session-routes.zh-CN.md) | `rdp` 与 `full` 机制对比、显示模式请求、双桌面混音与 `0.9.0` 升级指南 |
| [通用 Agent 接入](docs/computer-agent.zh-CN.md) | 使用 `alongdeskctl` 跨进程操作伴随桌面的托管协议、复合 `steps` 与中断恢复 |
| [MCP 与 Computer Use](docs/mcp-computer-use.zh-CN.md) | `alongdesk-mcp.exe` 启动参数、客户端配置模板与 `agent` / `all` 工具集 |
| [Host 与命令行接口](docs/interfaces.zh-CN.md) | 会话生命周期、GPU 预览与画面对比、配置沙盒、诊断修复及 JSON RPC 参考 |
| [Worker 与扩展能力](docs/executor-interface.zh-CN.md) | 直连管道、120 FPS 共享内存窗口视频流、飞行记录回放包与静音音频采样 |
| [键鼠、输入法与输入通道](docs/input.zh-CN.md) | `sendInput` 与 `rdp` 扫描码通道、五键/横滚轮、相对位移与键盘布局锁定 |
| [C# 客户端与示例](docs/client-quickstart.zh-CN.md) | `AlongDesk.Client` 类型化 SDK 与随包可运行示例说明 |
| [RDP 子会话与 GPU 预览实测](docs/rdp-child-session.zh-CN.md) | RDP 兼容路线、WGC 自适应提交节奏、FBR 与多档位帧率/功耗测量记录 |
| [日志与诊断修复](docs/diagnostics.zh-CN.md) | 连接与运行期结构化诊断、引导式可控修复、策略还原看守与脱敏诊断包导出 |
| [应用场景与双桌面协作](docs/scenarios.zh-CN.md) | 典型人机并行流水线模式与系统边界说明 |

</details>

<details>
<summary><b>🛠️ 点击展开：从源码离线构建与打包命令</b></summary>

环境要求：Windows x64、PowerShell 7、稳定版 .NET SDK 10.0.x、Visual Studio C++ x64 生成工具、Windows SDK 10.0.26100.0 以及带 CTest 的 CMake 3.21+。构建前请先初始化固定版本的 `third_party/WinPcmFork` 子模块，在仓库根目录执行以下[构建与发布](docs/release.zh-CN.md)命令：

```powershell
git submodule update --init --recursive
.\native\build.cmd
.\HeadlessSession\build.cmd --native-only
dotnet build .\AlongDesk.sln -c Release
.\scripts\package.ps1 -OutputDirectory .\artifacts\release
```

</details>

---

## 支持与许可证

如果 AlongDesk 帮你把物理鼠标、键盘和主桌面焦点从后台任务手里解放了出来，欢迎在右上角点一颗 **Star ⭐** 支持项目持续演进，也欢迎分享给正在折腾 Windows AI Agent、Computer Use 或桌面自动化的开发者。

项目源码采用 [GPL-3.0-only](LICENSE) 许可证开源（自研跨会话混音前音频子模块 [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) 采用 MIT 许可证独立开源）。第三方组件声明与安全边界说明见 [THIRD_PARTY.zh-CN.md](THIRD_PARTY.zh-CN.md) 与 [SECURITY.zh-CN.md](SECURITY.zh-CN.md)。
