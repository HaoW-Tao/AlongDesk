# 测试与证据范围

[English](testing.md) · **简体中文** · [首页](../README.zh-CN.md) · [技术路线](design.zh-CN.md)

在仓库根目录运行 `dotnet build AlongDesk.sln -c Release`、`dotnet run --project tests/Smoke -c Release` 和 `pwsh -File tests/Check-Diagnostics.ps1`。`HeadlessSession\build.cmd` 编译原生组件。`alongdesk-worker.exe --check-full-support` 只检查控制台和实验性导出。显示、输入、音频和注销需另行实机验收。

## 主桌面声音

`HeadlessSession\build.cmd --native-only` 执行转播队列测试及 `out\WinPcmForkBuild` 下的三项 CTest。`WinPcmForkTests`、`WinPcmForkRouterTests` 和 `WinPcmForkSetupTests` 离线验证引擎、路由、安装和主桌面恢复。Smoke 用模拟数据核对原生状态布局、两种旧 CLSID、第三方音效顺序、JSON 响应及恢复条件。这些测试不播放声音，也不操作服务。

[真实输出检查](../README.zh-CN.md#主桌面声音)可在主桌面执行 `out\Audio\WinPcmForkSetup.exe probe --json`，核对端点、音量和峰值。切换设备后检查 `session.status.fullAudioRebindRequired`，再新建登录验证迁移。恢复服务前须确认注销，之后核对受影响的服务和实际播放。

以下测量早于 WinPcmFork 迁移。当前构建需单独进行实机验证。

## 实机音频记录

2026-12-21，Windows 11 26200，重启后仅登录一次 Full。实验室 Station 使用与主线一致的 `EXPERIMENTAL_WTSCreateHeadlessSession` Full V1 参数和本机控制台父会话。登录后只启动音频探针，未启动画面捕获、预览或键鼠操作。两个桌面在同一设备上错峰播放轻声测试音，采集 Windows Audio 策略事件和峰值，未录制音频。ETW 报告丢失事件 0。

| 本机时间 | 观测 |
| --- | --- |
| 22:22:11.303 | Windows 报告会话 2 登录，控制台仍为 1 |
| 22:22:11.306 | `PrimaryConsoleAudioSessionSwitched` 从 1 切至 2，早于创建调用返回约 98 毫秒 |
| 22:22:11.322 | 主桌面探针的 `flPBMPolicyGain` 和 `policyVolume` 从 1 降到 0，`muteStream=False`。主桌面流峰值 0.00128、设备无有效输出。Full 流峰值 0.00256、设备峰值 0.0025616 |
| 22:23:05.102 | 暂停 Full 测试音后重启 Windows Audio，先选中 1，约 2.9 毫秒后再次选中 2 |
| 22:23:26.832 | 会话 2 注销，随后断开，未见切回 1。退出后复测仍失声 |
| 22:23:43.677 | 注销后重启 Windows Audio，选中 1。主桌面策略增益回到 1，测试流与设备峰值均为 0.00128 |

默认设备和 39% 音量未变，音频和依赖灯效服务恢复运行。仅验证了该电脑上的音频切换及注销后恢复。未证明所有 Windows 版本都会触发，未验证物理听感或整合版的完整交互。检测器曾将显示为 `0.00000000` 的极小残值报成有声音。现在要求峰值至少达到八位小数可分辨的最低非零舍入界限，并保留两次确认。

### 同时播放与音频隔离

2026 年 12 月 21 至 22 日，在 Windows 11 专业版 25H2 26200.9711 上又实测了三次 Full 登录。物理控制台始终连接会话 1，三次都发生主音频切换。实验使用原生 Full V1 创建调用，没有启动预览或输入自动化。三次 ETW 均报告丢失事件为零。下表使用同一台机器的性能计数器，以音频切换时刻为零。

| Full 会话 | 登录通知 | 主桌面探针首次策略增益为零 | 创建返回 | Full 探针启动 |
| --- | ---: | ---: | ---: | ---: |
| 3 | −3.023 毫秒 | +0.585 毫秒 | +102.848 毫秒 | +1,967 毫秒 |
| 4 | −5.598 毫秒 | +1.026 毫秒 | +97.910 毫秒 | +1,961 毫秒 |
| 5 | −4.883 毫秒 | +0.986 毫秒 | +115.248 毫秒 | +2,242 毫秒 |

主桌面的普通共享流和 RAW 共享流持续产生 510 Hz 与 870 Hz 标记。从切换后 650 毫秒到请求结束前 200 毫秒，主桌面设备回环的 259 组稳定样本均未检出这两个标记。参考幅度为 0.00075，检出阈值为 0.0001。第二、三轮中，独立的[会话 0 设备回环](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording)也失去了这两个标记，同时能检出自身的 1730 Hz 对照音，以及 Full 播放时的 1290 Hz 标记。没有保存录音。

第二轮在微软 USB Audio、Realtek 和 NVIDIA 三类驱动的四个输出上复现。第三轮中，[AudioStateMonitor](https://learn.microsoft.com/en-us/uwp/api/windows.media.audio.audiostatemonitor.soundlevel) 在主桌面报告 `Muted`，新开的媒体流也一样，第二桌面则报告 `Full`。恢复实验流音量、解除静音、退出通信衰减都没能改变为零的[系统策略增益](https://learn.microsoft.com/en-us/windows/win32/coreaudio/session-volume-controls)。设备峰值可能来自其他会话，不能单凭 `WinPcmForkSetup.exe probe --json` 证明主桌面声音连续。

在此版本上，[Full 创建参数](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/ns-wtsapi32-experimental_headless_session_params)没有保留物理控制台本地音频归属的选项。预览端在创建返回后介入，已错过保持连续播放的时机。三轮都需要在**注销后**恢复 Windows Audio。验证隔离修复时，要让原有流贯穿登录、同时播放和退出，全程不重启服务。上述实验仅覆盖共享播放。

### 系统级 SFX 实测

2026 年 12 月 22 日，Windows 11 26200.9711，EDIFIER Halo Soundbar，默认混音格式 48 kHz 双声道。实验登录程序创建真实 Full 会话，调用主线的安装、流匹配、会话 0 接收、应用静音和注销恢复代码。检测点为会话 0 的设备数字回环，按频率统计电平，未录制原始声音。完整查看器界面和音箱外部声学延迟没有在这项实验中测量。

- 会话 27 验证主桌面已有和新开的共享播放流，以及两边各自的应用静音、音量调整和注销恢复。
- 会话 28 中，原版 FFplay 正常播放。新开的 Windows SoundPlayer 已被识别，但 44.1 kHz 单声道 WAV 没有输出。音效返回格式不支持。改为建议 Windows 采用另一端的兼容格式后，22.05、44.1、48 kHz 的单双声道 WAV 均通过协商。
- 会话 29 中，510 Hz 和 2570 Hz 分别来自登录前的主桌面探针和原版 FFplay。登录后再启动 2150 Hz 探针和 1730 Hz Windows SoundPlayer。Full 的 1290 Hz 初始静音，手动解除后五个频率同时出现在设备输出。主桌面的 870 Hz RAW 对照音在 Full 期间消失。
- 两边分别把应用音量标量从 1 调到 0.5，峰值分别从约 0.000750 降到 0.000375。主桌面探针静音时 Full 仍约为 0.000750。再次静音 Full 后主桌面探针仍约为 0.000750。设备总音量保持 42%。
- 确认注销并停止转播后，原生输出峰值为零。自动恢复重启 Windows Audio 并恢复 LightingService，测试流和输出峰值均为 0.001280。重启使持有旧设备的测试程序收到 `0x88890004`，需要重新打开设备。

### 桌面整体音量实测

第 36、37 号会话由实验登录程序创建，接入主线的 Full 会话进程逻辑、管道身份校验、两侧 Windows 音量条和自动恢复。服务使用同一接收库。通过 Core Audio 调节合成器，未手动操作查看器界面，也没有测量音箱声学输出。一次采样中主桌面匹配 8 条流，Full 匹配 6 条，含控制流，待匹配、溢出及丢事件均为 0。

第 36 号会话中，Full 新开的播放流在识别前短暂出声。第 37 号会话中，音效在初次识别期间暂时静音新建的未知流。前 4 秒，5 个 Full 标记的最高读数从上轮首个窗口中的 195.3 降到 3.3，单位为百万分之一。本次结果无法排除更短的漏音或其他机器上匹配超时的情况。

| 第 37 号会话，线性幅度，单位为百万分之一 | 主桌面 510 Hz | 主桌面新开 2570 Hz | Full 1290 Hz | Full 应用 3910 Hz | Full 系统声音 4730 Hz |
| --- | ---: | ---: | ---: | ---: | ---: |
| Full 静音，0.64 秒 | 750 | 750 | 1.5 | 0.1 | 0.2 |
| 两边同时出声，4.64 秒 | 750 | 750 | 750.2 | 749.9 | 749.8 |
| Full 整体和 3910 Hz 应用增益均为 0.5，8.65 秒 | 750 | 750 | 375 | 187.4 | 374.8 |
| 仅主桌面静音，9.65 秒 | 0 | 0.1 | 375.2 | 187.5 | 375 |
| 两边静音，10.64 秒 | 0 | 0 | 0 | 0 | 0 |
| 主桌面增益 0.5、Full 增益 1，13.65 秒 | 375.1 | 375 | 750.3 | 374.9 | 749.8 |

两边的原版 FFplay 和主桌面两个共享同一音频会话的进程也跟随各自的桌面控制。RAW 对照音在 Full 期间消失。确认注销后，原生播放仍然失声。从收到临时服务退出结果到自动检测、重启 Windows Audio 并复测完成，用时 4.38 秒。LightingService 恢复运行，测试流和设备峰值均为 0.00128，音箱总音量保持 42%。

[部署、选项和限制](audio-relay.zh-CN.md)

## 离线用例

仓库 Smoke 的 `--filter Diagnosis` 覆盖 Broker 退出码矩阵、双语报告脱敏、单次回退条件、运行期告警、管道错误和 Benchmark 后继续读取 Stop 的分发行为。界面使用离屏窗体，不创建真实 Windows 登录。

在仓库根目录运行 `dotnet build AlongDesk.sln -c Release`、`dotnet run --project tests/Smoke -c Release` 和 `pwsh -File tests/Check-Diagnostics.ps1`。`HeadlessSession\build.cmd` 编译原生组件。`alongdesk-worker.exe --check-full-support` 只检查控制台和实验性导出。显示、输入、音频和注销需另行实机验收。

## 实机只读检查

`--route full` 与 `--full` 临时选择 Full，`--route rdp` 选择 RDP。已有 Host 时唤醒原窗口。需先注销当前桌面才能切换路线（`session_route_busy`）。`session.disconnect` 保留 Full 登录，`session.connect` 可重新附着。`viewer.hide`、`viewer.show`、画中画、穿透和裁切只影响预览。`session.logoff` 会关闭所有应用。Full 存活时 `host.quit` 返回 `full_session_active`。未确认注销（`full_logoff_unconfirmed`）时，请先检查 Windows 会话。
