# 日志与诊断包

[English](diagnostics.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [Host 与命令行接口](interfaces.zh-CN.md)

## 按路线选择检查

用 `alongdeskctl.exe diagnostic.check` 查看当前路线的系统和运行期证据，用 `alongdeskctl.exe audioPlugin.status` 检查 Full 音频端点与路由状态。发行包根目录有 `AlongDesk-环境诊断与修复.cmd`。RDP 修复无法补齐缺失的 Full 系统导出。Full 请检查 `host.capabilities.fullSession`、当前路线和可信的[发行包结构](release.zh-CN.md)。请勿放宽 `%ProgramData%\AlongDesk\FullRuns\Full-<guid>\` 的写权限。SYSTEM 和 Administrators 控制运行文件，用户可读取、执行并写入 `logs\`。保留的运行目录应当保密。

若 `legacyInstalled:true`，则 `ready:false`，下次新建路由登录、重置或卸载时会清理旧插件。日志 `full.audio_rebind_required` 表示 WinPcmFork 检测到默认输出变化。`session.status.fullAudioRebindRequired` 为 true 时，默认播放设备已切换。请保存工作并注销 Full，再启用路由新建登录。仅断开后重新附着会沿用原设备。详见[插件状态与命令](interfaces.zh-CN.md)。

Host 的 `--watch-policy` 进程看守待恢复的 LSA 变更。请勿为强制重试而编辑或删除恢复日志。见[安全边界](../SECURITY.zh-CN.md)。

适用 AlongDesk 1.0.0（协议 `0.9`）。AlongDesk 在本地记录结构化元数据日志，并提供 `alongdeskctl diagnostic.export` 离线打包工具，无遥测采集或自动上传。

## 本地日志结构

- **目录**：`%LOCALAPPDATA%\AlongDesk\logs`
- **文件**：`host.jsonl`、`worker.jsonl`、`cli.jsonl`，各保留 `.1` 至 `.3` 轮转归档（单文件上限 2 MiB，单账户总上限 24 MiB）。
- **记录字段**：每条记录仅含 UTC `timestamp`、`component`、`requestId`（GUID）、白名单 `method`、`stage`（`dispatch`、`execute`、`reply`、`export` 等）、`elapsedMs`、稳定 `errorCode` 与白名单 `eventName`。
- **脱敏边界**：请求与响应正文、异常文本与调用栈、程序路径、启动参数、环境变量、窗口标题、UIA 控件内容、剪贴板、输入文本及截图均不写入日志。
- **托管截图临时目录**：`computer.*` 任务产生的临时 PNG 位于 `%LOCALAPPDATA%\AlongDesk\computer\<computerId>\`，有效期约两分钟，在 `computer.close` 或后续清扫时回收（调用方通过 `exportPath` 显式导出的文件归调用方管理，详见[通用 Agent 接入](computer-agent.zh-CN.md)）。

## 导出脱敏诊断包

```powershell
@{ outputPath = "$PWD\AlongDesk.diagnostic.zip" } | ConvertTo-Json -Compress |
    .\alongdeskctl.exe diagnostic.export --stdin
```

`diagnostic.export` 为纯本地命令，无需启动 Host，也不接受 `--host-session`。仅接受以 `.zip` 结尾且父目录已存在的 `outputPath`，不会覆盖已有文件。

压缩包内容：

- `environment.json`：项目版本、协议版本、Windows 与运行时版本、架构，以及交互桌面、管理员权限、RDP ActiveX 注册和 Child Session 策略的布尔检查结果；不含用户名、SID、计算机名、IP、PID、会话号或软件列表。 保持 ZIP 六个条目，仅在此文件新增 `diagnosticVersion` 和 `diagnostics` 脱敏摘要，包含 Full、音频、启动项与 `issueCodes`。
- `logs/host.jsonl`、`logs/worker.jsonl`、`logs/cli.jsonl`：按时间顺序重新序列化的白名单元数据记录（未知字段自动丢弃）。
- `summary.json` 与 `README.txt`：导出时间、导出/跳过条数与隐私范围说明。

脱敏不等于完全匿名——方法名、时间戳与耗时仍会体现操作节律，对外分享前建议先在本地审阅压缩包内容。

## 环境诊断与修复

运行 scripts/package-diagnostics.ps1 生成 dist/AlongDesk-环境诊断与修复.cmd 和对应 ZIP。只需分发生成的 CMD。双击后允许管理员权限，查看逐项结果。输入 Y 或“是”执行该项并复查，输入 N 或“否”跳过。可继续测试连接。配置、事件时间线和操作记录保存在 TXT 中，仅分享审阅后的 TXT。

独立工具只读核对 FullRuns 信任、仅限 Hello 登录的设置和启动项暂存记录数量，不输出账户标识。同目录有对应组件时使用 `alongdesk-worker.exe --check-full-support` 和 `alongdeskctl.exe audioPlugin.status`，缺少组件会跳过。经典认证试连明确请求 RDP，已选 Full、Full 存活或注销未确认时跳过。

- 可恢复禁用的远程桌面及辅助服务为手动启动，启动停止的 TermService，启用子会话，恢复系统服务 DLL 路径，重新注册 mstscax.dll，移除 hosts 中错误的 localhost 映射。启动服务可能恢复已允许的普通远程桌面监听。服务路径和 hosts 修改前分别保存本机备份，请勿分享。
- 系统文件缺失或复测仍失败时可选用 SFC 检查四个相关文件，服务缺失时可选择完整系统文件扫描。SFC 修复无法由脚本撤销。
- 仓库脚本 `scripts/AlongDesk-Diagnostics.ps1` 在 64 位 Windows PowerShell 5.1 或 PowerShell 7 下默认只读。管理员模式使用 -Repair 进入修复，加 -WhatIf 预演。-Minutes 设置回查范围（1 至 240，默认 30）。-OutputDirectory 默认脚本目录，写入失败依次尝试桌面及 TEMP。-RestoreChildDisabled 用于退出子会话后撤销此前的启用操作。源码目录 CMD 需要同目录 PS1。

## 连接诊断

工具栏和托盘均可打开**诊断与修复**。交互窗口可见且无后台托管任务时，RDP 和 Full 失败会自动显示。面板先显示失败阶段，再异步补齐检查。依次查看阻塞问题、性能与功能降级，展开正常与参考项可查看备份。可原地重新检查或导出 ZIP。关闭面板只取消扫描。超时提示不会终止连接尝试。

桌面就绪后工具栏显示告警数。点开侧栏对照请求和实际刷新率。`display.pending:true` 表示等待应用。即便桌面达到 144 Hz，CPU 传输按 34 ms 节流时预览仍可能只有约 30 FPS。小窗口自动使用全宽，画面对比前自动收起。确认弹窗默认焦点为取消，首次使用可交互输入密码。仅勾选保存默认路线或音频模式且验证成功后才写入偏好。

如果本次刚启用子会话、没有现有子会话、尚未连接成功就收到 516，Host 会在 400 毫秒后重建控件并重试一次，保留首次断开和重试事件。普通断开和超时保留已保存的密码。明确拒绝凭据或登录期间新弹出的系统凭据框可能使其失效。

### 本地 CLI

连接失败或排查告警时运行 `alongdeskctl diagnostic.check`。无参时最多用 1.5 秒读取当前 Windows 会话中已运行 Host 的 `session.status`。没有 Host 或读取超时则返回 `runtimeAvailable:false`，不会启动 Host。该时限仅用于读取运行期状态。`includeRuntime:false` 完全跳过管道访问。`route` 可选 `rdp` 或 `full`，省略时依次使用当前路线、保存的偏好、`rdp`。`language` 可选 `zh-CN`（默认）或 `en`。

```powershell
.\alongdeskctl.exe diagnostic.check
.\alongdeskctl.exe diagnostic.check --params '{"route":"full","includeRuntime":false,"language":"zh-CN"}'
```

报告 `diagnosticVersion:1` 保留 `checks`、`policy`、`sharing`、`evidence`、`backup`、`pending`、`managed`、`restoreTo`。新增 `route`、`language`、`runtimeAvailable`、`passwordlessBackup`、`connectionFailure` 及 `observations[]`。观测值为 `null` 时表示未知。离线 `savedCredential` 仅反映保存文件是否存在，探针不解密也不试登录。失败证据可含 `stage`、`code`、`exitCode`、`win32Error`、`hResult`、`seatExitCode`。API 错误在原有代码和消息之外可提供 `diagnosticCode`、`diagnosticStage`。

`issues[]` 每项包含 `domain`、`component`、`code`、`severity`、`confidence`、`title` 与 `cause`。从 `remediations[]` 中选取可用的 `automatic`、`workaround` 或 `manual` 方案。向用户说明 `title`、`impact[]`、`scope`、`rollback`、`requiresAdmin`、`requiresHost`、`requiresConfirmation` 及可能的 `blockedReason`。手动设置可按 `settingsUri` 引导。确认授权后按原 `method` 和 `params` 调用，将模板中的 `confirm:false` 改为 `true`，核对 `verification` 和执行结果。不要向不支持确认字段的方法追加参数。修改后复查。本机诊断不接受 `--host-session`，Host RPC 不暴露 `diagnostic.*`。

| 经确认的操作 | 修改后果与验证 |
| --- | --- |
| `diagnostic.repair` · `passwordless` | 对受限的 Microsoft 账户备份 `DevicePasswordLessBuildVersion=2`，改为 0 并回读。允许在此电脑上使用账户密码完成子桌面登录，日常主桌面 PIN 解锁不受影响。还原用 `diagnostic.restore` 加 `{"action":"passwordless","confirm":true}`。省略动作还原经典认证策略。 |
| `diagnostic.repair` · `startupRestore` | 仅还原确认退出进程的记录，保留存活或状态不明者和外部修改。恢复的程序可能在下次登录时启动。检查 `verified`、`restored`、`skipped` 和 `remaining`。 |
| `diagnostic.repair` · `retryNative` 或 `retryRdp` | 在空闲的交互 Host 上真实试连一次。原生音频失去两桌面独立混音，RDP 放弃 Full 独立高刷显示。核对 `verified:true`、`resolvedBy:"workaround"`、`persistent:false`。CLI 修复默认超时 195 秒。 |
| `audioPlugin.reset` 或 `audioPlugin.uninstall` | 先结束音频路由。服务重启可能短暂中断整机播放和录音。传 `{"confirm":true,"verify":true}` 获取 `installed`、`verified`、`verification` 复查快照。移除插件不会恢复旧版本。 |

以下命令各自独立，需要分别取得用户明确授权并在本机管理员终端执行。

```powershell
.\alongdeskctl.exe diagnostic.repair --params '{"action":"enableChild","confirm":true}'
.\alongdeskctl.exe diagnostic.repair --params '{"action":"classic","mode":"temporary","confirm":true}'
.\alongdeskctl.exe diagnostic.restore --params '{"confirm":true}'
```

组件修复支持 `TermService`、`UmRdpService`、`SessionEnv`、`serviceDll`、`activeX`、`enableChild` 和 `hosts`，无需 Host 运行。面板还可选修复后自动重连。启动 TermService 可能恢复系统原本允许的普通 RDP 监听。

### 来宾映射与还原

`ForceGuest=1` 可能影响本地账户认证，仅凭 516 套接字错误无法确认这一原因。先核对内置来宾状态、共享文件夹和打印机数量，以及双向 SMB 连接。SMB 活跃或状态未知、策略受管或无法确定时，禁止切换经典模式和手动还原。工具不会断开 SMB 连接。

`classic` 先将 `LimitBlankPasswordUse` 设为 1，再将 `ForceGuest` 设为 0。访问共享设备可能需要本地账户凭据。复测要求交互式 Host 空闲、无现有子会话且账户密码非空。首次修复可在主窗输入密码，取消不写策略，选择记住时也只在复测成功后保存。非交互 CLI 和独立脚本仍需已保存的凭据。独立电脑没有 RSoP 快照且无策略锁定时按未受管处理。发起一次连接后会核对同一 Host、WTS 子会话、就绪状态、实际桌面尺寸和 Explorer。`temporary` 在复测结束后回滚。`permanent` 仅验证成功才保留。请检查返回的 `connected`、`permanent` 和 `restored`。还原可能将空密码限制恢复为原先的 0。

Host 和独立工具共用机器级互斥锁和 `HKLM\SOFTWARE\AlongDesk\ConnectionRecovery` 事务日志。空密码登录也使用限时事务。独立看守进程负责进程异常退出或超时后的恢复。检测到外部改动时保留记录，避免覆盖。Host 能识别旧备份。可用 `diagnostic.restore` 或管理员运行独立脚本加 `-Restore` 还原经典模式备份。CMD 优先使用 64 位 PowerShell 7，缺失时回退到 Windows PowerShell 5.1。备份仅供本机恢复。
