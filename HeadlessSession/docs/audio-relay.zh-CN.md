# Full 第二桌面音频

[English](audio-relay.md) · **简体中文** · [Full 使用说明](../README.zh-CN.md) · [实测记录](testing.zh-CN.md#系统级-sfx-实测)

## 在 Windows 中调节音量

用 `AlongDesk.exe --full --connect` 连接。在要调节的桌面打开 **设置 → 系统 → 声音 → 音量合成器**。两个桌面各自有一个 AlongDesk 条目，原有应用音量条继续生效。

| 合成器条目 | 控制范围 | 初始状态 |
| --- | --- | --- |
| 主桌面的 **AlongDesk · 主桌面** | 经会话 0 转播的主桌面声音 | 开启，100% |
| 第二桌面的 **AlongDesk · Full** | 已识别的 Full 播放流，包括系统声音 | 静音，解除后 100% |
| 各应用、系统声音 | 本桌面对应的音频会话 | 保留 Windows 设置 |
| 任务栏音箱总音量和静音 | 两边共用的物理输出 | 保持不变 |

要一边听主桌面音乐一边听游戏，在 Full 中解除 **AlongDesk · Full** 的静音。游戏自己的音量和 Full 的整体音量同时生效。只想听游戏时，在主桌面静音 **AlongDesk · 主桌面**。Windows 可能按应用合并条目或显示程序名称。条目只在连接期间存在，隐藏或断开预览后仍然生效。

### 启动选项

- `HeadlessSession\Open.ps1 -KeepFullAudio` 让 Full 初始不静音，应用自己的静音仍然生效。
- `-NativeMainAudio` 跳过安装、转播和桌面整体音量控制。只有这种模式保留旧版的逐应用静音。Full 首次发现归属明确的单进程应用音频会话时静音一次，可手动解除，也可用 `-KeepFullAudio` 跳过。此时 Windows 可能让主桌面失声。
- `-SkipAudioCheck` 跳过确认注销后的[自动恢复](../README.zh-CN.md#主桌面声音)。

## 声音走向

```text
主桌面应用 → 流音效 → 应用音量及静音 × 主桌面整体音量
                         ↓
                    会话 0 播放流 ──────────────────┐
Full 应用 → 流音效 × Full 整体音量 → Windows 应用音量 ─┴→ 音箱总音量 → 设备
```

管理端启动路由并创建主桌面的音量条。临时服务在同一设备上启动会话 0 接收端，确认接通后再登录。服务在等待显示器就绪前告知管理端新会话编号，管理端默认将其整体静音。Full 进程通过已验证身份的预览管道上报本地音量条变化，目标由管理端根据登录身份确定。两端约每 30 毫秒读取一次音量条，这个间隔不用于缓存声音。

管理端用 AudioSrv 事件将音频流关联到进程、登录会话和音频会话实例。启动时按当前音量重新通知系统，以识别已有播放流。一个音频会话可以对应多个播放流。流音效（SFX）在 Windows 对主桌面应用策略增益之前，直接在音频引擎内部转播声音。Full 走原生播放路径，额外乘上桌面整体增益。音频样本不落盘，也不经过控制管道。

### 覆盖范围

当前使用一个共享播放设备，路由表默认可容纳 1024 条流。插件协商浮点格式。转播要求使用相同的音频引擎、采样率和兼容声道布局，支持单声道扩展。RAW 和独占播放会绕过该音效。受保护内容、硬件卸载及连接中切换设备未验证。流身份匹配依赖 Windows 版本。

Full 静音时，新建且归属未明的流先静音，匹配成功立即按所属桌面处理，最迟到音效初始化后 100 毫秒。期间的样本会丢弃，同一设备上未识别的新流开头可能被截短。已接入的流不增加等待。接入前就开始的播放、超时或无法匹配的流仍可能出声。见[双登录实测](testing.zh-CN.md#系统级-sfx-实测)。

## 安装与退出

首次安装及更新会短暂中断 Windows Audio，并恢复原先运行的依赖服务。安装时替换默认音箱上旧版的 AlongDesk 插件，保留原有音效链。插件空闲时原样放行。主控、会话 0 接收端和插件要使用同一版本。`%ProgramFiles%\WindowsSessionAudio` 保存设备配置和控制表，表中只有标识、音量和运行状态。运行期间不要同时启动其他主控。

Host 关闭路由后检测声音。只有确认注销、启用恢复并持续无声时才允许恢复服务。可查 `session.status.fullAudioStatus`。

下次启用音频路由连接 Full 时，AlongDesk 会将插件迁移到当前默认播放设备，保留第三方音效。设备和组件匹配时跳过服务重启。安装、迁移、重置和卸载会短暂中断播放和录音。重置或卸载前请退出 Full，再使用设置页或本机管理员终端操作。

`InstallDesktopAudio.ps1` 支持 64 位 PowerShell 7 和 Windows PowerShell 5.1，复用发行包或本地构建中的 `alongdeskctl.exe`。`-Uninstall` 卸载，`-NativeMainAudio` 可在启动 Full 时跳过安装。`endpoint.json` v2 保留 v1 设备和原始单效果字段。

## 可选的单文件入口

使用单文件入口时，以 `-NativeMainAudio` 连接 Full。

主桌面要持续播放本地音频，可在登录 Full **之前**，双击 `HeadlessSession\Play Audio.cmd` 选择文件，或把文件拖到该入口。也可以从普通用户的 PowerShell 运行以下命令。

```powershell
powershell.exe -NoProfile -File .\HeadlessSession\Audio\Play.ps1 -Media "E:\Music\example.flac"
```

需要可通过 PATH 找到的 64 位 Windows FFplay，构建需包含 LADSPA。发行包不附带 FFplay。可用 `-FFplay` 指定 ffplay.exe 的绝对路径，用 `-Log` 指定尚不存在的日志文件。默认日志在临时目录，文件名为 `AlongDesk-Render-<随机标识>.log`。同名附加 `.err` 记录错误。用户端播放时不要以管理员运行。Windows 会请求提升权限，以创建本次播放用的临时任务。等声音开始后再登录 Full。播放完成会注销临时任务并清理接收端文件。
