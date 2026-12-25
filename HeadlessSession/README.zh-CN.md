# AlongDesk 实验版 · Full 第二桌面

[English](README.md) · **简体中文** · [实现与验证边界](docs/design.zh-CN.md) · [Agent 指南](SKILL.md)

`AlongDesk.exe --full` 在同一个双语 Host 中选择 [Full](../docs/session-routes.zh-CN.md)，加 `--connect` 才登录。默认仍为 `rdp`。两条路线共用登录凭据。Full 支持 GPU 预览和人工接管。两条路线均支持 Worker 自动化、MCP 和 Computer Use。Full 登录可能中断主桌面声音。

`--route full` 与 `--full` 临时选择 Full，`--route rdp` 选择 RDP。已有 Host 时唤醒原窗口。需先注销当前桌面才能切换路线（`session_route_busy`）。`session.disconnect` 保留 Full 登录，`session.connect` 可重新附着。`viewer.hide`、`viewer.show`、画中画、穿透和裁切只影响预览。`session.logoff` 会关闭所有应用。Full 存活时 `host.quit` 返回 `full_session_active`。未确认注销（`full_logoff_unconfirmed`）时，请先检查 Windows 会话。

通过 `settings.set` 保存 `sessionRoute`（`rdp` 或 `full`）、`fullRefreshHz`（支持常用预设或自定义正整数 `Hz`，默认 `144`）、`fullCaptureMode`（`auto`、`dxgi`、`dxgiSync`、`wgc`）、`fullAudioMode`（`relay` 或 `native`）、`fullKeepAudio`（默认 false）和 `fullRecoverAudioOnExit`（默认 true）。自动模式先尝试 DXGI，失败后使用 WGC。Full 在未连接时将 `desktopWidth`、`desktopHeight` 和 `fullRefreshHz` 用于下次登录，已就绪时保存会向系统请求在线调整。运行期请求也可用 `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`，省略 `live` 则等下次连接。部分系统在单次登录期内可能保留当前显示模式（`display.modeMatched: false`）。`session.status.fullDisplay` 返回实际的 `width`、`height`、`refreshHz`、`originX`、`originY` 和 `orientation`。`fullAudioStatus` 返回上次退出时的测量状态。

Full 需要 Windows 密码，空密码账户会收到 `full_password_required`，可切回 RDP。两条路线共用 `%LOCALAPPDATA%\AlongDesk\session-credential.dat`。主凭据缺失时，Host 用当前用户 DPAPI 导入可用的 `HeadlessSession\Private\<SID>.dat`，成功后删除旧副本。新输入的 Full 密码仅在可信 Seat 握手后按选择保存。

## 主桌面声音

连接 Full 时，[跨会话音频路由](docs/audio-relay.zh-CN.md) 自动接入主桌面已有和新开的兼容共享播放流。Full 默认整体静音。两边分别在 Windows 音量合成器中调节 **AlongDesk · 主桌面** 和 **AlongDesk · Full**，各应用音量照常调节，音箱总音量共享。首次安装和更新会短暂重启 Windows Audio。`Open.ps1 -KeepFullAudio` 让 Full 启动时出声，`-NativeMainAudio` 跳过转播。

旧插件未清理时，`audioPlugin.status` 返回 `legacyInstalled:true`。下次启用路由新建 Full 登录或获准重置时，AlongDesk 先清理旧插件，再将 WinPcmFork 安装到默认设备。获准卸载时会清理新旧两代插件。组件与设备匹配时跳过服务重启。若 `session.status.fullAudioRebindRequired` 为 true，保存工作后注销 Full，下次新建路由登录时跟随新设备。重新附着会保留原路由。

确认注销后若持续无声，默认恢复 Windows Audio 和之前运行的依赖服务。关闭恢复选项或传 `-SkipAudioCheck` 只测量，不重启。未确认注销时同样只测量。

手动测试时，在主桌面运行 `probe`，它会播放轻声测试音并输出一行 JSON。**确认所有 Full 会话均已注销后才能执行 `recover`。** 独立的 WinPcmFork 工具不检查 Full 会话。恢复需要管理员权限和重启音频的授权。按 `dependents` 中获准的服务名逐个传 `--allow-dependent`。下例假设仅有 `LightingService` 在运行且已获准重启。无依赖时省略该选项。

```powershell
.\out\Audio\WinPcmForkSetup.exe probe --json
.\out\Audio\WinPcmForkSetup.exe recover --allow-dependent LightingService --json
```

| 退出码 | `status` | 含义 |
| --- | --- | --- |
| 0 | `output` | 默认设备测到信号，其他程序也可能贡献电平。仍需确认物理音箱是否出声 |
| 1 | `silent` | 两次均有测试音信号且设备输出四舍五入到八位小数为零 |
| 2 / 3 | `muted` / `unknown` | 静音、音量为零，或无法判断，跳过重启 |
| 4 | `approvalRequired` | 仍有未授权的运行中依赖，未停止服务 |
| 5 | `error` | 查看 `error` 中的操作或服务错误 |

Host 在恢复前核对 Broker 结果并枚举 Windows 会话。原登录尚未退出、另有无头会话或枚举失败时，Host 返回 `fullAudioStatus:"deferred"`，不会安排后台重试。

服务重启会中断播放和录音，部分应用需要重新打开。WinPcmFork 按停止顺序的反序尝试恢复获准重启的服务。复查 `status`、`appPeak`、`outputPeak`、`endpoint`、`restarted` 和 `approvalRequired`。若有服务未恢复，请在系统「服务」中核对。

## 兼容入口与构建

`Open Desktop.cmd` 选择 Full，`Connect Directly.cmd` 请求连接，`View Only Test.cmd` 选择仅查看并抑制启动项。`Open.ps1 -Capture WGC -Hz 120 -ViewOnly` 可临时覆盖设置。`Play Audio.cmd` 仍为独立工具。

先用 `git submodule update --init --recursive` 初始化 `third_party/WinPcmFork`。准备 CMake 3.21 或更高版本和 Visual Studio x64 工具，在仓库根目录运行 `HeadlessSession\build.cmd --native-only`。详见[离线用例](docs/testing.zh-CN.md#离线用例)和[发布指南](../docs/release.zh-CN.md)。
