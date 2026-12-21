---
name: alongdesk-full-session
description: Understand and operate the experimental AlongDesk Full Headless Session viewer, its capture choices and session lifetime when live operation is requested.
---

# AlongDesk Full Headless Session

[English](#english) · [简体中文](#简体中文)

## English

Read the [guide](README.md) and [implementation notes](docs/design.md). This optional viewer ships with AlongDesk. Use RDP for automation. The integrated viewer passed offline checks. An isolated Full login reproduced the console audio switch. It exposes no AlongDesk RPC or MCP surface.

- For source review, inspect the files directly. Live creation needs elevation, a manually entered or remembered console-account password, a temporary service and temporary display and startup changes. Main audio loss can persist. `out\ConsoleAudio.exe check` plays a quiet test tone and emits JSON. `Open.ps1 -SkipAudioCheck` skips automatic checks. While Full is active, wait for sign-out. The F12 menu supports one-time recovery scheduling. `deferred` (exit 6) never queues a CLI restart. For `silent` after sign-out, list the affected services and get explicit restart consent. Only then use elevated `repair` with one `--allow-dependent` per approved name. Verify `status` and `restoreFailed`. See [main audio](README.md#main-desktop-audio).
- When live use is requested, the local entry is `Open.ps1`. Use `View Only Test.cmd` or `-TestMode` for authorized tests to lock startup suppression and view only. The optional menu check changes viewer attachments within this session. See [test notes](docs/testing.md). `-Capture Auto` tries DXGI first and can fall back to WGC after three consecutive capture failures on a healthy device. `DXGI` and `WGC` pin the requested engine. Check the title and logs for the active method. `-Hz` accepts 120, 144 (default), 240 and experimental 333 at 2560 × 1440. `-ViewOnly` blocks manual input. Startup suppression defaults on. Remembering the password is opt-in. `Connect Directly.cmd` or `-AutoConnect` requests one attempt using the independent saved entry. Never pass passwords on the command line or include `Private/` in diagnostics.
- Click to control, lose focus or press F12 to release. Use ×, F12 while released or the tray menu for management. Hide keeps the current state. Detach stops the viewer and input while the manager preserves the session. Reattach uses the original session. End signs out and closes applications. Losing the manager can also trigger cleanup. No cross-process reattachment is implemented.
- If Full is unavailable, report the actual failure and offer the original AlongDesk RDP route. Never infer compatibility from a version number or treat the prototype's synchronized pattern FPS as a promise.

## 简体中文

先读[使用说明](README.zh-CN.md)和[实现记录](docs/design.zh-CN.md)。本模块随 AlongDesk 发布，自动化仍走 RDP。整合版通过了离线检查，独立的 Full 登录实验复现了主音频切换。未提供 AlongDesk RPC 或 MCP 接口。

- 静态审查直接读文件。实机创建需要管理员权限、手动输入或已记住的当前控制台账户密码、临时服务和临时显示与启动项调整。主桌面失声可能持续。`out\ConsoleAudio.exe check` 播放轻声测试音并输出 JSON。`Open.ps1 -SkipAudioCheck` 跳过自动检查。Full 运行时可在 F12 菜单安排本次注销后恢复。命令行 `deferred`（退出码 6）不会创建后台任务。注销后仍为 `silent` 时，明确列出受影响的服务并征得重启同意，再以管理员身份执行 `repair`，为每个获准名称传一次 `--allow-dependent`。复核 `status` 和 `restoreFailed`。见[主桌面声音](README.zh-CN.md#主桌面声音)。
- 安排实测后，入口为本目录 `Open.ps1`。获准测试时用 `View Only Test.cmd` 或传 `-TestMode` 锁定自启动抑制和仅查看，菜单检查只切换本会话的预览连接。见[测试说明](docs/testing.zh-CN.md)。默认 `-Capture Auto` 优先 DXGI，设备仍可用且连续三次捕获失败时才尝试 WGC。手选 `DXGI` 或 `WGC` 固定使用指定方式。查看标题和日志确认实际方式。`-Hz` 支持 120、144（默认）、240、333（实验），固定 2560 × 1440。`-ViewOnly` 仅查看。登录自启动抑制默认勾选。记住密码由用户勾选，`Connect Directly.cmd` 或 `-AutoConnect` 可用本副本已存凭据直接尝试一次。不要在命令行传密码，不要把 `Private/` 放进诊断包。
- 点击接管，失焦或 F12 松键。点 ×、未接管时按 F12 或右击托盘进入管理菜单。隐藏保持当前状态。断开预览停止图像和输入，管理进程保留会话。重连使用原会话。结束会注销并关闭应用。管理进程意外丢失也可能触发清理，不能跨进程重新附着。
- 如 Full 不可用，报告实际错误，提示可改用原版 AlongDesk 的 RDP 路线。不按版本号推定兼容性，不把同步测试图案的历史 FPS 外推到普通应用。
