# 伴随桌面启动与使用

[English](usage.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [接口参数](interfaces.zh-CN.md) · [键鼠与输入法](input.zh-CN.md) · [通用 Agent 接入](computer-agent.zh-CN.md)

适用 AlongDesk 0.9.0。

## 1. 准备与启动

将 `AlongDesk-0.9.0-win-x64.zip` 完整解压到 Windows 10 或 Windows 11（x64）上的独立目录。Host（`AlongDesk.exe`）、命令行（`alongdeskctl.exe`）、执行器（`alongdesk-worker.exe`）、MCP 服务（`alongdesk-mcp.exe`）与随包示例共用 `runtime/` 目录内的 .NET 10 桌面运行时。

在主桌面右键 `AlongDesk.exe` 选择「以管理员身份运行」（从受限终端或隔离桌面启动时，可运行 `alongdeskctl.exe host.start` 拉起至主交互 `WinSta0\Default` 桌面）。启动后先显示管理窗口，点击「连接桌面」时：
- **本地无密码账户**：创建会话期间临时放行本机空密码登录并直接建立连接，就绪后立即恢复原策略；
- **有密码的本地账户 / Microsoft 账户 + Windows Hello PIN**：首次连接自动启用密码登录兼容（不影响日常开机使用 PIN）并弹出密码框，输入一次账户密码后默认通过 Windows DPAPI 在本机加密保存，后续界面或 CLI/MCP 调用均可直接连接；也可随时在「设置」底部清除已保存密码。

设置、临时截图、隔离配置目录与日志均保存在 `%LOCALAPPDATA%\AlongDesk`。若提示已有宿主运行，请直接从系统托盘打开现有窗口。

## 2. 设置并连接

点击「设置 / Settings…」：

- **语言**：简体中文或 English，切换后当前对话框即时预览，点击「保存」应用到主窗口与托盘。
- **分辨率**：支持 1280×720、1600×900、1920×1080、2560×1440、3840×2160 或自定义宽高，可选「画面缩放适应查看窗口」。标准窗口默认自动贴合子桌面分辨率（超出主屏工作区时按比例缩放）。保存后可在线调整已就绪桌面（取决于系统与显卡驱动支持），未连接时在下次连接生效。
- **新子会话输入法默认策略**：默认保持 `preserve`，保留日常中文输入法习惯；游戏或自动化脚本可在设置或 `inputMethod.set` 中按需锁定纯英文键盘布局（`plainLayout`）。
- **查看窗口模式与全局接管热键**：支持 `normal`（标准窗口）、`pip`（画中画置顶小窗）、`ghost`（无边框透明鼠标穿透悬浮窗，不透明度 `20%～100%`），并可按需启用全局接管热键。
- **自动化扩展开关**：可配置是否允许免白名单执行器（`--allow-any-exe`）、WGC 共享内存视频流（`frame.start`）、按 `profileName` 隔离应用配置目录、同账户免 UAC 按需唤醒（`enableOnDemandLaunch`，默认开启，不注册开机自启）、动作回放记录（`recorder.*`）及静默音频采样（`enableAudioTap`）。
- **人工操作与声音/剪贴板**：需要手动点击子桌面时取消勾选「仅查看」；当 Worker 或托管 `computer.*` 自动化运行期间，工具栏「仅查看」会自动勾选并锁定以防误触（如需人工介入请点击「暂停并接管」）。声音播放与剪贴板共享默认关闭，修改后重连生效（若已启用「静默音频采样通道」并完成过一次重连，之后切换声音开关可免重连即时静音或恢复宿主输出）。

点击「保存」并点「连接桌面」，待状态变为「已就绪」即可使用。按 `F11` 切换全屏（`F11` 或 `Esc` 退出全屏）。

如需通过一条命令启动并自动连接，可在解压目录的管理员 PowerShell 中运行：

```powershell
.\AlongDesk.exe --connect --interactive --normal-startup --audio --language zh-CN
```

`--audio` 与 `--no-audio` 仅覆盖当次运行；若随后在界面保存设置，会将当前值一并写入配置文件。

主界面「启动程序…」默认以普通权限运行应用，下拉菜单可选择「以管理员身份启动…」。自动化运行期间可通过「暂停并接管」「恢复自动化」「停止自动化」管理 Worker；「子桌面输入法…」用于切换当前连接的键盘布局或文字服务（详见[键鼠、输入法与 RDP](input.zh-CN.md)）。

## 3. 声音开关与重新连接

子桌面音频通过主桌面默认播放设备输出，不启用麦克风，也不改动系统主音量。未开启 `enableAudioTap` 时，连接状态下修改声音设置会提示「声音设置待重连」：

1. 暂停正在执行的自动化，保存应用内的工作。
2. 点击「断开（保留应用）」，等待状态变为「已断开」。
3. 点击「连接桌面」，等待「已就绪」。
4. 如需继续使用 Worker，重新启动执行器。

## 4. 运行应用、游戏与脚本

可从子桌面开始菜单或工具栏「启动程序…」打开软件，也可直接在子桌面内打开终端运行 Python、PowerShell 或 AutoHotkey 脚本：

```powershell
python "D:\Scripts\job.py"
pwsh -NoProfile -File "D:\Scripts\job.ps1"
```

在主桌面直接启动的普通键鼠脚本不会自动作用于子桌面（跨会话控制请通过 AlongDesk CLI、MCP 或 SDK 调用）。同一子桌面内，人工操作与脚本仍共用一个前台焦点，接管前请先暂停自动化。

### 单实例软件的跨会话冲突处理

由于主子会话共用同一 Windows 账户与用户目录，带有单实例互斥锁或配置目录锁的软件可能会把新窗口合并到另一会话已有进程中：

- 从宿主启动应用时，若检测到同一 EXE 路径已在其他会话运行，默认会提示风险并中止（`application_conflict`）。对支持多配置目录的程序（如 Edge、Chrome），可配合 `profileName` 或独立 `--user-data-dir` 并指定 `allowExistingInstance: true`。
- 若软件留在子桌面导致主桌面无法打开：可在工具栏或托盘打开「子桌面应用…」，选中对应程序后点击「结束所选应用…」（断开状态下同样可用，操作前请先保存文件）。管理器会严格核对会话与进程身份，不会误杀主桌面同名进程。

## 5. 后台运行与退出方式

| 操作 | 效果 |
| --- | --- |
| **隐藏窗口** / `×` / 最小化 | 收起至系统托盘并保持显示连接，子桌面应用与自动化持续运行 |
| **断开（保留应用）** | 关闭显示连接并停止 AlongDesk Worker，已打开的子桌面应用继续保留 |
| **结束子桌面** | 确认后注销整个子会话并关闭其中所有应用（请先保存文件） |
| **退出伴随桌面…** | 弹窗选择「结束子桌面并退出」或「保留应用，仅退出管理窗口」 |
| API `host.quit` | 断开连接并退出宿主进程，不注销子会话（自动化彻底清理时请先调用 `session.logoff` 再调用 `host.quit`） |

双击托盘图标或右键选择「显示窗口」可恢复查看界面。运行后台 GUI 自动化期间请使用「隐藏窗口」（或 `pip` / `ghost` 模式），不要断开连接。

## 6. 命令行控制（可选）

在**主桌面**使用同一 Windows 账户运行 `alongdeskctl.exe`：

```powershell
.\alongdeskctl.exe system.inspect
.\alongdeskctl.exe session.status
.\alongdeskctl.exe settings.get

@{redirectAudio=$true} | ConvertTo-Json -Compress | .\alongdeskctl.exe settings.set --stdin

.\alongdeskctl.exe session.connect
.\alongdeskctl.exe session.wait --timeout 120
.\alongdeskctl.exe viewer.hide
.\alongdeskctl.exe viewer.show
```

从主桌面向已就绪的子桌面启动 PowerShell 脚本：

```powershell
$reply = .\alongdeskctl.exe session.status | ConvertFrom-Json
if (-not $reply.ok -or -not $reply.result.ready) { throw '请先连接并等待子桌面就绪。' }
@{
    sessionId = $reply.result.childSessionId
    executable = 'pwsh.exe'
    arguments = '-NoProfile -File "D:\Scripts\job.ps1"'
    workingDirectory = 'D:\Scripts'
} | ConvertTo-Json -Compress | .\alongdeskctl.exe process.launch --stdin
```

每次操作请从 `session.status` 动态读取当次 `childSessionId`，切勿硬编码会话号。完整参数见 [Host 与命令行接口](interfaces.zh-CN.md)。

## 7. 跳过登录自启动与常见问题

勾选「新建子桌面时跳过登录自启动」后，新建子会话前会临时停用常规 `Run` 与启动文件夹项目，在会话就绪 90 秒后自动恢复（也可调用 `startup.restore` 提前恢复）；重连已有子会话不会重复触发。

- **提示已有宿主**：从系统托盘唤出既有窗口即可。
- **鼠标点击无法进入子桌面**：先暂停活动 Worker，并取消勾选「仅查看」。
- **有画面无声音**：确认开启声音后已完成重连，并检查系统输出设备与音量混合器。
- **启动项恢复异常**：先点击「重试恢复」或执行 `alongdeskctl startup.restore`，恢复前不要继续新建会话。
- **导出排障日志**：使用本地脱敏诊断命令，详见[日志与诊断包](diagnostics.zh-CN.md)。
