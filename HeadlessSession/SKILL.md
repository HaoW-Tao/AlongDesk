---
name: alongdesk-full-session
description: Understand and operate the experimental AlongDesk Full Headless Session viewer, its capture choices and session lifetime when live operation is requested.
---

# AlongDesk Full Headless Session

[English](#english) · [简体中文](#简体中文)

## English

Use `computer_open` (agent) or `desktop_host_start` (all) with `"route":"full"`. Verify `sessionRoute`. Use `viewer.hide` to keep automation active. On Full the `rdp` transport uses Seat with `effectiveTransport:"sendInput"`. Check `inputReleased` before manual takeover.

`--route full` and `--full` select Full without saving the route. `--route rdp` selects RDP. An existing Host shows its window. Sign out the current desktop before switching (`session_route_busy`). `session.disconnect` keeps Full signed in. A subsequent `session.connect` reattaches. `viewer.hide`, `viewer.show`, PiP, ghost and crop only change the viewer. `session.logoff` closes all applications. During Full operation `host.quit` returns `full_session_active`. If sign-out cannot be verified, check Windows sessions before retrying (`full_logoff_unconfirmed`).

Use `settings.set` to save `sessionRoute` (`rdp` or `full`), `fullRefreshHz` (60, 120, 144, 240 or 333, default 144), `fullCaptureMode` (`auto`, `dxgi`, `dxgiSync`, `wgc`), `fullAudioMode` (`relay` or `native`), `fullKeepAudio` (false) and `fullRecoverAudioOnExit` (true). Auto tries DXGI then WGC. Full applies `desktopWidth`, `desktopHeight` and `fullRefreshHz` when saved on a ready desktop or on the next login. For a runtime change use `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`. Omit `live` to defer it until the next connection. Windows can retain a different mode. `session.status.fullDisplay` reports actual `width`, `height`, `refreshHz`, `originX`, `originY` and `orientation`. The last exit measurement is in `fullAudioStatus`.

Full requires a Windows password (`full_password_required` for blank accounts). Both routes use `%LOCALAPPDATA%\AlongDesk\session-credential.dat`. If absent, Host imports a usable `HeadlessSession\Private\<SID>.dat` with current-user DPAPI and removes the migrated copy. New Full passwords are saved after the authenticated Seat handshake when requested.

Run `dotnet build AlongDesk.sln -c Release`, `dotnet run --project tests/Smoke -c Release` and `pwsh -File tests/Check-Diagnostics.ps1` from the repository root. `HeadlessSession\build.cmd` builds the native payload. `alongdesk-worker.exe --check-full-support` checks console eligibility and exports without starting a login. Live display, input, audio and sign-out require separate validation.

## 简体中文

在 `computer_open`（agent）或 `desktop_host_start`（all）中传 `"route":"full"`，并核对 `sessionRoute`。使用 `viewer.hide` 保持自动化运行。Full 下 `rdp` 传输由 Seat 执行，返回 `effectiveTransport:"sendInput"`。人工接管前检查 `inputReleased`。

`--route full` 与 `--full` 临时选择 Full，`--route rdp` 选择 RDP。已有 Host 时唤醒原窗口。需先注销当前桌面才能切换路线（`session_route_busy`）。`session.disconnect` 保留 Full 登录，`session.connect` 可重新附着。`viewer.hide`、`viewer.show`、画中画、穿透和裁切只影响预览。`session.logoff` 会关闭所有应用。Full 存活时 `host.quit` 返回 `full_session_active`。未确认注销（`full_logoff_unconfirmed`）时，请先检查 Windows 会话。

通过 `settings.set` 保存 `sessionRoute`（`rdp` 或 `full`）、`fullRefreshHz`（60、120、144、240、333，默认 144）、`fullCaptureMode`（`auto`、`dxgi`、`dxgiSync`、`wgc`）、`fullAudioMode`（`relay` 或 `native`）、`fullKeepAudio`（默认 false）和 `fullRecoverAudioOnExit`（默认 true）。自动模式先尝试 DXGI，失败后使用 WGC。Full 在就绪时保存设置会立即应用 `desktopWidth`、`desktopHeight` 和 `fullRefreshHz`，未连接时用于下次登录。临时调整用 `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`，省略 `live` 则等下次连接。Windows 可能保留其他显示模式。`session.status.fullDisplay` 返回实际的 `width`、`height`、`refreshHz`、`originX`、`originY` 和 `orientation`。`fullAudioStatus` 返回上次退出时的测量状态。

Full 需要 Windows 密码，空密码账户会收到 `full_password_required`，可切回 RDP。两条路线共用 `%LOCALAPPDATA%\AlongDesk\session-credential.dat`。主凭据缺失时，Host 用当前用户 DPAPI 导入可用的 `HeadlessSession\Private\<SID>.dat`，成功后删除旧副本。新输入的 Full 密码仅在可信 Seat 握手后按选择保存。

在仓库根目录运行 `dotnet build AlongDesk.sln -c Release`、`dotnet run --project tests/Smoke -c Release` 和 `pwsh -File tests/Check-Diagnostics.ps1`。`HeadlessSession\build.cmd` 编译原生组件。`alongdesk-worker.exe --check-full-support` 只检查控制台和实验性导出。显示、输入、音频和注销需另行实机验收。

## Display and pointer control / 显示与鼠标控制

- Full supports `display.set` with `live:true` and `refreshHz` (60/120/144/240/333). Check `session.status.fullDisplay`, then observe again. Preview rebuilds preserve the login. Check `preview.cpuFallback` for limited-rate WGC transfer. `viewer.benchmark` compares three Full modes or five RDP modes. Keep automation idle during comparison.
- Use `button` (`left/right/middle/x1/x2`) and `horizontal:true` for extended mouse input. Keep the transport consistent through a hold. Only enable `viewer.set {"relativeMouse":true}` for requested human control of a focused, interactive GPU preview. Esc or Ctrl+Alt+M releases the cursor.
- Full 支持 `display.set` 在线传 `live:true` 和 `refreshHz`（60/120/144/240/333）。核对 `session.status.fullDisplay` 后重新观察。重建预览保留登录。`preview.cpuFallback` 表示限帧的 WGC 内存传输。`viewer.benchmark` 在 Full 测三档，在 RDP 测五档，测试期间停止自动化。
- 鼠标键用 `button`（`left/right/middle/x1/x2`），横滚用 `horizontal:true`。按住期间保持通道一致。仅应用户明确的人工操作要求，在可交互且聚焦的 GPU 预览上用 `viewer.set {"relativeMouse":true}` 打开相对鼠标。按 Esc 或 Ctrl+Alt+M 释放光标。

## Local checks / 本机检查

- Read `session.status.sessionRoute` before acting. Specify `route` only when requested. On Full, `transport:"rdp"` returns `effectiveTransport:"sendInput"` through Seat. Use capture pixels, excluding preview bars. Verify the batch receipt before retrying.
- WinPcmFork handles Full relay. `audioPlugin.status` reports `legacyInstalled:true` and `ready:false` for either old plugin. The next routed login, reset or uninstall cleans it up. When `session.status.fullAudioRebindRequired` is true, the default output changed. Save work and sign out of Full before a new routed login. Disconnecting and reattaching keeps the old device. Never run standalone recovery during Full.
- Use `diagnostic.check` or `audioPlugin.status` for a requested read-only check. Do not run repairs as preflight. Local changes require administrator privileges and explicit confirmation. Confirm sharing impact and any interruption to audio. Preserve existing sessions and close only the automation task unless sign-out was authorized.
- 操作前读取 `session.status.sessionRoute`，按需指定 `route`。Full 下 `transport:"rdp"` 通过 Seat 返回 `effectiveTransport:"sendInput"`。坐标按截图像素计算，排除预览黑边。重试前核实批次回执。
- Full 使用 WinPcmFork 路由。检测到任一旧插件时，`audioPlugin.status` 返回 `legacyInstalled:true` 和 `ready:false`，下次新建路由登录、重置或卸载时会清理旧版。`session.status.fullAudioRebindRequired` 为 true 时，默认播放设备已切换。请保存工作并注销 Full，再启用路由新建登录。仅断开后重新附着会沿用原设备。Full 存活时禁止执行独立恢复命令。
- 按需用 `diagnostic.check` 或 `audioPlugin.status` 只读检查，避免在启动前执行修复。本机写操作需要管理员权限和明确确认，先核对共享影响和音频中断风险。保留已有会话，未经授权注销时只关闭自动化任务。
