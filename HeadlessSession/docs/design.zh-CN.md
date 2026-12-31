# Full 会话实现与验证边界

[English](design.md) · **简体中文** · [使用说明](../README.zh-CN.md)

## 每一层负责什么

Host 通过 `FullHost.dll` 的 `RunDesktopInDirectory` 启动临时 Broker。受保护的 `%ProgramData%\AlongDesk\FullRuns\Full-<guid>` 保存固定原生组件、Worker 路径和 `broker.json`。Broker 在子会话默认桌面以管理员身份启动 `alongdesk-worker.exe --full-seat`。计划任务未能启动 AlongDesk 辅助进程时，Seat 可在同一子会话内以相同权限代为启动。双方核对管道进程、会话编号和登录时间，Seat 负责显示握手、混音、人工输入与 Worker 批次回执，两类输入分别跟踪按下状态。预览由独立 Worker 通道承载。

Host 和 Worker 从 `HeadlessSession/out/Audio` 加载 `WinPcmFork.dll`。AlongDesk 还会把此 DLL、`WinPcmForkSetup.exe`、`WinPcmForkEffect.dll` 放到受保护运行目录中的 Broker 旁。Broker 管理会话 0 接收端。附着后，即便音量不变，Host 也每秒查询一次 `WPF_GetStatus`，通过 `session.status.fullAudioRebindRequired` 反映当前绑定状态。恢复前，Host 核对注销结果并枚举 WTS 会话，再将获准的依赖服务交给 WinPcmFork。

`--route full` 与 `--full` 临时选择 Full，`--route rdp` 选择 RDP。已有 Host 时唤醒原窗口。需先注销当前桌面才能切换路线（`session_route_busy`）。`session.disconnect` 保留 Full 登录，`session.connect` 可重新附着。`viewer.hide`、`viewer.show`、画中画、穿透和裁切只影响预览。`session.logoff` 会关闭所有应用。Full 存活时 `host.quit` 返回 `full_session_active`。未确认注销（`full_logoff_unconfirmed`）时，请先检查 Windows 会话。

通过 `settings.set` 保存 `sessionRoute`（`rdp` 或 `full`）、`fullRefreshHz`（支持常用预设或自定义正整数 `Hz`，默认 `144`）、`fullCaptureMode`（`auto`、`dxgi`、`dxgiSync`、`wgc`）、`fullAudioMode`（`relay` 或 `native`）、`fullKeepAudio`（默认 false）和 `fullRecoverAudioOnExit`（默认 true）。自动模式先尝试 DXGI，失败后使用 WGC。Full 在未连接时将 `desktopWidth`、`desktopHeight` 和 `fullRefreshHz` 用于下次登录，已就绪时保存会向系统请求在线调整。运行期请求也可用 `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`，省略 `live` 则等下次连接。部分系统在单次登录期内可能保留当前显示模式（`display.modeMatched: false`）。`session.status.fullDisplay` 返回实际的 `width`、`height`、`refreshHz`、`originX`、`originY` 和 `orientation`。`fullAudioStatus` 返回上次退出时的测量状态。

## 凭据和测试隔离

Full 需要 Windows 密码，空密码账户会收到 `full_password_required`，可切回 RDP。两条路线共用 `%LOCALAPPDATA%\AlongDesk\session-credential.dat`。主凭据缺失时，Host 用当前用户 DPAPI 导入可用的 `HeadlessSession\Private\<SID>.dat`，成功后删除旧副本。新输入的 Full 密码仅在可信 Seat 握手后按选择保存。

在仓库根目录运行 `dotnet build AlongDesk.sln -c Release`、`dotnet run --project tests/Smoke -c Release` 和 `pwsh -File tests/Check-Diagnostics.ps1`。`HeadlessSession\build.cmd` 编译原生组件。`alongdesk-worker.exe --check-full-support` 只检查控制台和实验性导出。显示、输入、音频和注销需另行实机验收。

## 证据和后续验收

私有 Broker 记录可附带 `stage`、`hResult`、`seatExitCode`。退出码 130 区分 `comInitialize`、`audioDescriptor`、`audioReceiver`。清理失败时保留首次 Seat 证据。退出码 32 下仅 Win32 1326 判定为凭据被拒，1315 和 1327 分别表示账户名称无效、账户限制。Host 不静默改写 `DevicePasswordLessBuildVersion`，请通过[诊断中心](../../docs/diagnostics.zh-CN.md)确认修复或单独还原。

以下均来自 Station 历史记录。本目录没有复制运行数据。原型 91、92 号记录覆盖双端独立焦点、按键和拖动。122 号用户反馈促成此次窗口改版。主桌面失声在 105 号登录后复现，[独立实机跟踪](testing.zh-CN.md#实机音频记录)已确认 Windows 登录时将主音频会话切换至 Full。[跨会话音频路由](audio-relay.zh-CN.md)由管理端控制。服务先准备会话 0 的播放流，创建并验证 Full 后写入受保护的 `full.id`。Full 通过现有管道上报音量和静音，管理端根据已验证的会话编号确定调节对象。确认注销后关闭路由并[自动检查主桌面声音](../README.zh-CN.md#主桌面声音)，仍失声才重启 Windows Audio 和原有依赖。

原型主屏按图案编号去重，144 Hz 常规对照 DXGI / WGC 为 138.52 / 143.64 FPS，画面中位延迟 5.75 / 8.02 ms。测试图案每帧主动等待 DWM 合成时，DXGI 的 120 / 144 Hz 组才得到 120.00 / 143.73 FPS。交帧时机和负载不同。普通应用不会自动获得这组结果。

合并版已通过离线检查。以下实机项目仍待验收。

1. 检查构建、权限、接口缺失、创建失败、无重复登录、临时设置恢复和普通用户进程启动。
2. 核对三种捕获选择、设备失效、无首帧、静止桌面、刷新率回读和跨显卡失败。确认手选不会切换。
3. 实机检查仅查看、隐藏和恢复。断开前后核对会话编号和原应用进程，确认两端释放纹理，再换方式重连。按键和拖动释放使用离线事件用例，真实接管另行安排。
4. 检查取消结束和确认结束、服务退出、异常丢管道的清理结果。普通应用高刷、提权窗口、相对鼠标、独占游戏和长期稳定性仍待测。

运行期间，受保护的运行目录包含 `broker.log` 和 `broker.json`。Host 通过 `session.full_exit` 事件报告结果，运行目录会在退出后清理。
