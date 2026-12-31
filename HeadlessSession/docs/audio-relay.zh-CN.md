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

WinPcmFork 在一个共享播放端点上最多路由 1024 条流。插件协商浮点格式。转播要求相同的音频引擎和采样率，单声道和双声道可映射到接收端前置左右声道。RAW 和独占播放会绕过该音效。受保护内容和硬件卸载尚未验证，流身份匹配依赖 Windows 版本。

Full 静音时，新建且归属未明的流先静音，匹配成功立即按所属桌面处理，最迟到音效初始化后 100 毫秒。期间的样本会丢弃，同一设备上未识别的新流开头可能被截短。已接入的流不增加等待。接入前就开始的播放、超时或无法匹配的流仍可能出声。见[双登录实测](testing.zh-CN.md#系统级-sfx-实测)。

## 安装与退出

`session.status.fullAudioRouter` 缓存 `receiverReady`、`apoConnected`、`rebindRequired` 和 `muted`。默认静音属于正常行为。切换耳机后请保存工作并注销，再新建路由登录。使用 `audioPlugin.status` 检查 `attached`、`registered`、`hashesMatch`、`enhancementsEnabled`。确认 `audioPlugin.reset` 或 `audioPlugin.uninstall` 时可传 `verify:true`，返回 `installed`、`verified`、`verification`。播放和录音可能暂停。单次登录可向 `session.connect` 传 `{"route":"full","fullAudioMode":"native"}`，会失去独立混音。详见[诊断](../../docs/diagnostics.zh-CN.md)。

Host、Worker 和会话 0 的 Broker 使用同一构建的 `WinPcmFork.dll`。`WinPcmForkSetup.exe` 管理 `%ProgramFiles%\WinPcmFork` 下的 `WinPcmForkEffect.dll`、`state.json` 及系统注册信息。控制数据存放在共享内存中，音效空闲时原样放行。一次只运行一个路由器。

1. 用 `alongdeskctl.exe audioPlugin.status` 只读检查。发现 WindowsSessionAudio 或 AlongDeskAudio 旧插件时，返回 `legacyInstalled:true`、`legacy:true` 和 `ready:false`。
2. 启用路由新建 Full 登录或获准执行 `audioPlugin.reset` 时，先从播放端点的音效链移除旧 CLSID，尽可能恢复记录中的原始单音效，再移除旧注册和所属文件。随后 WinPcmFork 在默认设备上安装或迁移。组件和音效匹配时跳过重启。安装和迁移可能短暂中断播放与录音。
3. 路由期间 `session.status.fullAudioRebindRequired:true` 表示默认输出已变更。保存工作后注销 Full，再新建路由登录即可迁移插件。仅断开会保留原绑定。
4. 如需卸载，先注销 Full，使用管理员权限执行 `audioPlugin.uninstall` 并传 `confirm:true`。该操作同时清理旧插件。后续登录选择 `fullAudioMode:"native"` 可跳过安装。

若安装工具退出后 Windows 仍占用旧文件，AlongDesk 会将其改为唯一的备份文件名，安排在下次 Windows 重启时删除该备份，不会强制重启电脑。

64 位 `InstallDesktopAudio.ps1` 脚本复用本机 CLI。`-StageDevice` 保存 `status --json` 返回的设备 ID，`-Uninstall` 卸载插件。兼容旧参数 `-Capacity`，当前构建容量固定。

路由停止后，Host [复查主桌面声音](../README.zh-CN.md#主桌面声音)。只有确认注销、没有残留 Full 会话、持续无声且启用恢复时，才允许恢复服务。结果见 `session.status.fullAudioStatus`。

## 可选的单文件入口

在登录 Full **之前**，双击 `HeadlessSession\Play Audio.cmd` 选择本地音频，或把文件拖到该入口。也可用 64 位 PowerShell 7 运行以下命令。如果终端尚未提权，Windows 会在播放前请求管理员授权。

```powershell
pwsh -NoProfile -File .\HeadlessSession\Audio\Play.ps1 -Media "E:\Music\example.flac"
```

请使用可信的 64 位 Windows FFplay，构建需包含 LADSPA。可用 `-FFplay` 指定 ffplay.exe 的绝对路径，也可通过 PATH 查找。发行包不附带 FFplay。AlongDesk 播放器以管理员权限运行，外部 FFplay 仍使用普通权限。用 `-Log` 可指定尚不存在的日志文件。默认日志在临时目录，文件名为 `AlongDesk-Render-<随机标识>.log`。同名附加 `.err` 记录错误。

启动器为同一管理员账户创建一个临时的非交互式 S4U 计划任务，使用最高权限运行。此任务不保存密码，仅在会话 0 运行音频接收端。FFplay 和媒体路径留在主桌面。该账户需要批处理登录权限。播放结束后，启动器会注销任务并清理临时程序。

听到声音后，再用 `-NativeMainAudio` 登录 Full。这个独立播放器与 Full 默认音频路由分开运行。
