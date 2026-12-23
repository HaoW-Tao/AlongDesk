# AlongDesk 实验版 · Full 第二桌面

[English](README.md) · **简体中文** · [实现与验证边界](docs/design.zh-CN.md) · [Agent 指南](SKILL.md#简体中文)

`AlongDesk.exe --full` 在同一个双语 Host 中选择 [Full](../HeadlessSession/README.zh-CN.md)，加 `--connect` 才登录。默认仍为 `rdp`。两条路线共用登录凭据。Full 支持 GPU 预览和人工接管。两条路线均支持 Worker 自动化、MCP 和 Computer Use。Full 登录可能中断主桌面声音。

`--route full` 与 `--full` 临时选择 Full，`--route rdp` 选择 RDP。已有 Host 时唤醒原窗口。需先注销当前桌面才能切换路线（`session_route_busy`）。`session.disconnect` 保留 Full 登录，`session.connect` 可重新附着。`viewer.hide`、`viewer.show`、画中画、穿透和裁切只影响预览。`session.logoff` 会关闭所有应用。Full 存活时 `host.quit` 返回 `full_session_active`。未确认注销（`full_logoff_unconfirmed`）时，请先检查 Windows 会话。

通过 `settings.set` 保存 `sessionRoute`（`rdp` 或 `full`）、`fullRefreshHz`（60、120、144、240、333，默认 144）、`fullCaptureMode`（`auto`、`dxgi`、`dxgiSync`、`wgc`）、`fullAudioMode`（`relay` 或 `native`）、`fullKeepAudio`（默认 false）和 `fullRecoverAudioOnExit`（默认 true）。自动模式先尝试 DXGI，失败后使用 WGC。Full 在就绪时保存设置会立即应用 `desktopWidth`、`desktopHeight` 和 `fullRefreshHz`，未连接时用于下次登录。临时调整用 `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`，省略 `live` 则等下次连接。Windows 可能保留其他显示模式。`session.status.fullDisplay` 返回实际的 `width`、`height`、`refreshHz`、`originX`、`originY` 和 `orientation`。`fullAudioStatus` 返回上次退出时的测量状态。

Full 需要 Windows 密码，空密码账户会收到 `full_password_required`，可切回 RDP。两条路线共用 `%LOCALAPPDATA%\AlongDesk\session-credential.dat`。主凭据缺失时，Host 用当前用户 DPAPI 导入可用的 `HeadlessSession\Private\<SID>.dat`，成功后删除旧副本。新输入的 Full 密码仅在可信 Seat 握手后按选择保存。

## 主桌面声音

连接 Full 时，[跨会话音频路由](docs/audio-relay.zh-CN.md) 自动接入主桌面已有和新开的兼容共享播放流。Full 默认整体静音。两边分别在 Windows 音量合成器中调节 **AlongDesk · 主桌面** 和 **AlongDesk · Full**，各应用音量照常调节，音箱总音量共享。首次安装和更新会短暂重启 Windows Audio。`Open.ps1 -KeepFullAudio` 让 Full 启动时出声，`-NativeMainAudio` 跳过转播。

下次启用音频路由连接 Full 时，AlongDesk 会将插件迁移到当前默认播放设备，保留第三方音效。设备和组件匹配时跳过服务重启。安装、迁移、重置和卸载会短暂中断播放和录音。重置或卸载前请退出 Full，再使用设置页或本机管理员终端操作。

确认注销后若持续无声，默认恢复 Windows Audio 和之前运行的依赖服务。关闭恢复选项或传 `-SkipAudioCheck` 只测量，不重启。未确认注销时同样只测量。

在本目录运行独立命令，读取标准输出的一行 JSON。`check` 不需要管理员权限。`repair` 需要管理员权限和明确的重启授权。它会先复查，依赖服务需逐个按名称授权。若 `dependents` 列出 `LightingService` 且已同意重启它，可使用下面第二条命令。没有运行中的依赖时省略 `--allow-dependent`。

```powershell
.\out\ConsoleAudio.exe check
.\out\ConsoleAudio.exe repair --allow-dependent LightingService
```

| 退出码 | `status` | 含义 |
| --- | --- | --- |
| 0 | `output` | 默认设备测到信号，其他程序也可能贡献电平。仍需确认物理音箱是否出声 |
| 1 | `silent` | 两次均有测试音信号且设备输出四舍五入到八位小数为零 |
| 2 / 3 | `muted` / `unknown` | 静音、音量为零，或无法判断，跳过重启 |
| 4 | `approvalRequired` | 仍有未授权的运行中依赖，未停止服务 |
| 6 | `deferred` | `repair` 测到失声且仍有 Full 会话，未停止服务。注销后再查 |
| 5 / 64 | `error` / 无输出 | 操作失败，或参数无效 |

`headlessSessionId` 为检测到的无头会话编号，未检测到时为 0。命令行不会安排后台重试。

重启 Windows Audio 会暂时中断整机播放和录音，部分程序可能需要重新打开，华硕灯效可能重新亮起。工具仅停止获准且原先在运行的依赖，按相反顺序尝试恢复。复查 `status`、`appPeak`、`outputPeak`、`restarted` 和 `restoreFailed`。若有服务未恢复，请在系统「服务」中核对。本次恢复不能防止下次登录再次失声。

## 兼容入口与构建

`Open Desktop.cmd` 选择 Full，`Connect Directly.cmd` 请求连接，`View Only Test.cmd` 选择仅查看并抑制启动项。`Open.ps1 -Capture WGC -Hz 120 -ViewOnly` 可临时覆盖设置。`Play Audio.cmd` 仍为独立工具。

在仓库根目录运行 `dotnet build AlongDesk.sln -c Release`、`dotnet run --project tests/Smoke -c Release` 和 `pwsh -File tests/Check-Diagnostics.ps1`。`HeadlessSession\build.cmd` 编译原生组件。`alongdesk-worker.exe --check-full-support` 只检查控制台和实验性导出。显示、输入、音频和注销需另行实机验收。
