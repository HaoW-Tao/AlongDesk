---
name: alongdesk-full-session
description: Understand and operate the experimental AlongDesk Full Headless Session viewer, its capture choices and session lifetime when live operation is requested.
---

# AlongDesk Full Headless Session

[English](#english) · [简体中文](#简体中文)

## English

Read the [guide](README.md) and [implementation notes](docs/design.md). This optional viewer ships with AlongDesk. Use RDP for automation. The integrated viewer passed offline checks. An isolated Full login reproduced the console audio switch. It exposes no AlongDesk RPC or MCP surface.

- Full [relays compatible shared playback](docs/audio-relay.md) from existing and new console apps. In the Windows volume mixer on each desktop, use **AlongDesk · 主桌面** or **AlongDesk · Full** for that desktop and the usual app entries for individual levels. Full starts muted as a group. The speaker master is shared. Setup and updates briefly restart Windows Audio. Use `Open.ps1 -KeepFullAudio` to start Full unmuted or `-NativeMainAudio` to skip routing.

- On the next routed Full connection, AlongDesk moves its effect to the current default output, preserving third-party effects. A matching installation skips the service restart. Installation, migration, reset and removal briefly interrupt playback and recording. Close Full before using Settings or the elevated local CLI to reset or remove the plugin. Check `audioPlugin.status` first. Use `audioPlugin.reset` or `audioPlugin.uninstall` with `confirm:true` only after approval.

- Check continuous console output separately from Full muting. [The mixer trial](docs/testing.md#independent-full-mute-trial) silenced both test players while the console remained muted. That record predates the seat monitor.

- For source review, inspect the files directly. Live creation needs elevation, a manually entered or remembered console-account password, a temporary service and temporary display and startup changes. Main audio loss can persist. `out\ConsoleAudio.exe check` plays a quiet test tone and emits JSON. `Open.ps1 -SkipAudioCheck` skips automatic checks. While Full is active, wait for sign-out. The viewer automatically rechecks after sign-out, restarts Windows Audio only for verified silence, restores active dependents and retests. `deferred` (exit 6) never queues a CLI restart. For manual repair after sign-out, list the affected services and get explicit restart consent. Only then use elevated `repair` with one `--allow-dependent` per approved name. Verify `status` and `restoreFailed`. See [main audio](README.md#main-desktop-audio).
- When live use is requested, the local entry is `Open.ps1`. Use `View Only Test.cmd` or `-TestMode` for authorized tests to lock startup suppression and view only. The optional menu check changes viewer attachments within this session. See [test notes](docs/testing.md). `-Capture Auto` tries DXGI first and can fall back to WGC after three consecutive capture failures on a healthy device. `DXGI` and `WGC` pin the requested engine. Check the title and logs for the active method. `-Hz` accepts 120, 144 (default), 240 and experimental 333 at 2560 × 1440. `-ViewOnly` blocks manual input. Startup suppression defaults on. Remembering the password is opt-in. `Connect Directly.cmd` or `-AutoConnect` requests one attempt using the independent saved entry. Never pass passwords on the command line or include `Private/` in diagnostics.
- Click to control, lose focus or press F12 to release. Use ×, F12 while released or the tray menu for management. Hide keeps the current state. Detach stops the viewer and input while the manager preserves the session. Reattach uses the original session. End signs out and closes applications. Losing the manager can also trigger cleanup. No cross-process reattachment is implemented.
- If Full is unavailable, report the actual failure and offer the original AlongDesk RDP route. Never infer compatibility from a version number or treat the prototype's synchronized pattern FPS as a promise.

## 简体中文

先读[使用说明](README.zh-CN.md)和[实现记录](docs/design.zh-CN.md)。本模块随 AlongDesk 发布，自动化仍走 RDP。整合版通过了离线检查，独立的 Full 登录实验复现了主音频切换。未提供 AlongDesk RPC 或 MCP 接口。

- 连接 Full 时，[跨会话音频路由](docs/audio-relay.zh-CN.md) 自动接入主桌面已有和新开的兼容共享播放流。Full 默认整体静音。两边分别在 Windows 音量合成器中调节 **AlongDesk · 主桌面** 和 **AlongDesk · Full**，各应用音量照常调节，音箱总音量共享。首次安装和更新会短暂重启 Windows Audio。`Open.ps1 -KeepFullAudio` 让 Full 启动时出声，`-NativeMainAudio` 跳过转播。

- 下次启用音频路由连接 Full 时，AlongDesk 会将插件迁移到当前默认播放设备，保留第三方音效。设备和组件匹配时跳过服务重启。安装、迁移、重置和卸载会短暂中断播放和录音。重置或卸载前请退出 Full，再使用设置页或本机管理员终端操作。先用 `audioPlugin.status` 只读检查。获准后才可传 `confirm:true` 调用 `audioPlugin.reset` 或 `audioPlugin.uninstall`。

- 分别检查主桌面连续输出和 Full 静音效果。[单独静音实验](docs/testing.zh-CN.md#full-单独静音实验)中，两个测试播放器静音后主桌面依然无声。该记录来自早期混音实验。

- 静态审查直接读文件。实机创建需要管理员权限、手动输入或已记住的当前控制台账户密码、临时服务和临时显示与启动项调整。主桌面失声可能持续。`out\ConsoleAudio.exe check` 播放轻声测试音并输出 JSON。`Open.ps1 -SkipAudioCheck` 跳过自动检查。管理端确认注销后自动检查，确认失声才重启 Windows Audio、恢复原有依赖并复测。命令行 `deferred`（退出码 6）不会创建后台任务。使用独立命令手动恢复时，先确认注销后仍为 `silent` 并核对受影响服务的重启授权，再以管理员身份执行 `repair`，为每个获准名称传一次 `--allow-dependent`。复核 `status` 和 `restoreFailed`。见[主桌面声音](README.zh-CN.md#主桌面声音)。
- 安排实测后，入口为本目录 `Open.ps1`。获准测试时用 `View Only Test.cmd` 或传 `-TestMode` 锁定自启动抑制和仅查看，菜单检查只切换本会话的预览连接。见[测试说明](docs/testing.zh-CN.md)。默认 `-Capture Auto` 优先 DXGI，设备仍可用且连续三次捕获失败时才尝试 WGC。手选 `DXGI` 或 `WGC` 固定使用指定方式。查看标题和日志确认实际方式。`-Hz` 支持 120、144（默认）、240、333（实验），固定 2560 × 1440。`-ViewOnly` 仅查看。登录自启动抑制默认勾选。记住密码由用户勾选，`Connect Directly.cmd` 或 `-AutoConnect` 可用本副本已存凭据直接尝试一次。不要在命令行传密码，不要把 `Private/` 放进诊断包。
- 点击接管，失焦或 F12 松键。点 ×、未接管时按 F12 或右击托盘进入管理菜单。隐藏保持当前状态。断开预览停止图像和输入，管理进程保留会话。重连使用原会话。结束会注销并关闭应用。管理进程意外丢失也可能触发清理，不能跨进程重新附着。
- 如 Full 不可用，报告实际错误，提示可改用原版 AlongDesk 的 RDP 路线。不按版本号推定兼容性，不把同步测试图案的历史 FPS 外推到普通应用。
