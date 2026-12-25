# 伴随桌面启动与使用

[English](usage.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [接口参数](interfaces.zh-CN.md) · [键鼠与输入法](input.zh-CN.md) · [通用 Agent 接入](computer-agent.zh-CN.md)

显式选线可在 `session.connect` 中传 `{"route":"rdp"}` 或 `{"route":"full"}`。Full 的 `transport:"rdp"` 返回带 `effectiveTransport:"sendInput"` 的 Seat 回执。按钮名为 `left/right/middle/x1/x2`，横滚用 `horizontal:true`。人工操作也可用 `viewer.set {"relativeMouse":true}` 切换。

### 人工鼠标操作

聚焦 GPU 预览并等到首帧后，点「相对鼠标」或按 **Ctrl+Alt+M**。RDP 请先开启 GPU 预览。Host 会限制并隐藏本地光标，把未按画面缩放的相对位移发往子桌面。按 **Esc** 或再次按快捷键恢复。失焦、隐藏、锁屏、切到幽灵窗或仅查看、恢复自动化、画面或输入连接中断时也会释放。默认关闭。拒绝合成输入的游戏可能忽略位移。

智能缩放将整个桌面或裁切区域等比居中。黑边不接受新的按下，拖出画面后停在最近边缘，松开仍然生效。关闭缩放按原始像素显示。Full 可在设置页在线调整，实际尺寸和 Hz 见状态栏。画面对比在 Full 测三档，在 RDP 测五档。

适用 AlongDesk 1.0.0。

`AlongDesk.exe --full` 在同一个双语 Host 中选择 [Full](../HeadlessSession/README.zh-CN.md)，加 `--connect` 才登录。默认仍为 `rdp`。两条路线共用登录凭据。Full 支持 GPU 预览和人工接管。两条路线均支持 Worker 自动化、MCP 和 Computer Use。Full 登录可能中断主桌面声音。

## 1. 准备与启动

将 `AlongDesk-1.0.0-win-x64.zip` 完整解压到 Windows 10 或 Windows 11（x64）上的独立目录。Host（`AlongDesk.exe`）、命令行（`alongdeskctl.exe`）、执行器（`alongdesk-worker.exe`）、MCP 服务（`alongdesk-mcp.exe`）与随包示例共用 `runtime/` 目录内的 .NET 10 桌面运行时。

在主桌面右键 `AlongDesk.exe` 选择「以管理员身份运行」（从受限终端或隔离桌面启动时，可运行 `alongdeskctl.exe host.start` 拉起至主交互 `WinSta0\Default` 桌面）。启动后先显示管理窗口，点击「连接桌面」时：
- **本地无密码账户只适用 RDP**。创建会话期间临时放行本机空密码登录并直接建立连接，就绪后立即恢复原策略；
- **有密码的本地账户或 Microsoft 账户**。请输入账户密码。选择记住后，登录成功才用 DPAPI 加密保存在本机，可在「设置」中清除。连接时不会自动调整仅允许 Windows Hello 的设备设置。请检查「账户 → 登录选项」，或通过[诊断与修复](diagnostics.zh-CN.md)确认修改，之后可还原。

连接失败时，先看「需要先解决」。登录后点工具栏告警数查看显示、预览和声音问题。小窗口自动展开全宽。「重新检查」可刷新状态，「导出诊断包」保存本机脱敏 ZIP。关闭面板只取消扫描，已确认的修复继续执行。确认框默认焦点为取消。首次尝试原生音频或 RDP 可在界面输入密码，仅勾选保存默认设置且验证成功才会更改偏好。

设置、临时截图、隔离配置目录与日志均保存在 `%LOCALAPPDATA%\AlongDesk`。若提示已有宿主运行，请直接从系统托盘打开现有窗口。

## 2. 设置并连接

点击「设置 / Settings…」：

- **语言**：简体中文或 English，切换后当前对话框即时预览，点击「保存」应用到主窗口与托盘。
- **分辨率与刷新率**：两条路线均支持下拉选择常用预设分辨率（覆盖 `1280×720` 至 `4K`、`5K`、`8K` 及 16:10 / 21:9 预设）或选择**「自定义」**手填宽高（`640–8192` × `480–8192`），同时支持选择常用刷新率（`Hz`）或**「自定义」**手填 `Hz`（`rdp` 另提供「系统默认」），可选「画面缩放适应查看窗口」。标准窗口默认自动贴合子桌面分辨率（超出主屏工作区时按比例缩放）。保存后可请求在线调整已就绪桌面（取决于系统与显卡驱动支持，`rdp` 刷新率在连接/重连时生效），未连接时在下次连接生效。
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

### RDP 帧缓冲区重定向

「设置 → RDP 帧缓冲区重定向」初始为「系统默认」，沿用原版预览。「开启」尝试使用重定向，「关闭」明确要求控件禁用它。保存后当前连接保持不变。

要应用新选择，先保存工作、暂停自动化，点击「断开（保留应用）」。等到显示已断开，再点击「连接桌面」并等待就绪。断开会停止 Worker，隐藏窗口会保留本次连接和原设置。

显式选择开关后，状态栏会显示控件读回值。属性不可用或设置被拒绝时按默认方式连接。连接后无法确认或读回不符时，Host 会保留连接并提示。要恢复原版行为，选回「系统默认」，方便时重连。详见[读回状态与含义](interfaces.zh-CN.md#rdp-帧缓冲区重定向)。

人工操作时，关闭「仅查看」，激活查看窗口并点击桌面即可。自动化占用输入时请先点「暂停并接管」，等待按键和鼠标按钮释放。

### 画面对比

连接后在普通窗口工具栏点「画面对比」。选择 60、120、144、240 或 333 FPS 的滚动测试图，点「开始对比」。无需重登。请在没有自动化、未接管且不需要子桌面前台焦点时使用。测试会临时启用仅查看，在子桌面显示约 20 秒的测试图。保持窗口完整可见、开启智能缩放，避免移动、裁切和遮挡。点「停止测试」或隐藏窗口可以中止。

↑ 标出最高可见帧率，↓ 标出最低 P95 延迟。两项比较都标出所有并列的有效结果。RDP 包含原生和省电档，Full 比较 WGC、DXGI 和 DXGI 同步显示。程序不预选模式。将鼠标停在结果行可查看实际提交帧率。RDP 还可显示图形输入和服务端跳帧。CPU 和 GPU 包含其他应用负载。测试期间程序会临时请求保持亮屏。主屏停更、遮挡或取样中断时，受影响的行会注明原因，可在亮屏且无遮挡时重试。测试后恢复原模式。点选有效行后按「应用所选模式」才保存，省电档会同时启用仅查看。省电档可能影响子桌面前台焦点。建议在常用窗口大小下复测一次。

RDP 对比不会改变连接帧间隔或 FBR。如果所有结果都在 30 FPS 左右，检查结果中的子显示器 Hz。如需比较其他间隔或 FBR 设置，保存后断开并重连同一桌面再测。[实测结果和限制](rdp-child-session.zh-CN.md)。

### GPU 共享纹理预览

RDP 路线日常先选 WGC。希望降低提交延迟可试「DXGI · 低延迟」，偏好同步显示可试「DXGI · 同步显示」。DXGI 不可用时会尝试 WGC，再失败会回到原生 RDP。

在不透明的 RDP GPU 查看窗中，普通 WGC 会在供帧充足时跟随窗口所在屏幕的刷新节奏。画面更新较慢或提交持续超时时，改为立即提交。不同分辨率无需单独配置，跨屏移动后会重新判断。同步显示可能增加等待时间。程序不会因此修改显示模式、RDP 连接设置或应用帧率上限。见[提交状态](interfaces.zh-CN.md#gpu-预览和-rdp-连接帧间隔)。

只看进展时可勾选「仅查看」并选「WGC · 仅查看省电」。首帧后 Host 请求暂停原生画面，子桌面应用可能失去焦点，预览可能降至约 60 FPS。接管、取消仅查看、注册 Worker 或退出 GPU 预览会请求恢复。依赖前台焦点的任务建议使用普通 WGC。隐藏窗口会停止 GPU 采集并恢复原生输出。

勾选「RDP GPU 共享纹理预览」并保存。Host 在收到首帧后切换画面。关闭 RDP 的预览开关或隐藏窗口会停采。仍由 RDP 保持子桌面连接。状态栏里的 Hz 是子显示器报告值。

可在设置中为 RDP 选择预设或自定义的**刷新率（Hz）**。系统默认不会改写系统参数；指定刷新率后，每次连接和重连时临时写入机器级显示刷新率与帧间隔并在就绪后立即恢复，期间可能短暂影响同时建立的其他远程会话。已有桌面可在任务结束后点「断开（保留应用）」再重连生效，无需注销。具体机制与测试记录见[兼容版说明](rdp-child-session.zh-CN.md)。

## 3. 声音开关与重新连接

**Full** 的 [WinPcmFork 混音器](../HeadlessSession/docs/audio-relay.zh-CN.md)默认静音。在第二桌面解除 **AlongDesk · Full** 的静音即可听到其中应用的声音。`session.status.fullAudioRebindRequired` 为 true 时，默认播放设备已切换。请保存工作并注销 Full，再启用路由新建登录。仅断开后重新附着会沿用原设备。

**RDP** 使用下方的声音重定向设置。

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
| **隐藏窗口** / 最小化 | 收起至系统托盘并保持显示连接，子桌面应用与自动化持续运行 |
| **断开（保留应用）** | 关闭显示连接并停止 AlongDesk Worker，已打开的子桌面应用继续保留 |
| **结束子桌面** | 确认后注销整个子会话并关闭其中所有应用（请先保存文件） |
| **退出伴随桌面…** | RDP 可以保留应用并退出管理窗口。Full 关闭窗口时可隐藏并保留桌面，或注销后退出。 |
| CLI `host.quit` | RDP 断开并退出。Full 登录存活时返回 `full_session_active`。仅在确认可以关闭所有应用后执行 `session.logoff`。 |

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

勾选「新建子桌面时跳过登录自启动」后，新建子会话前会临时停用常规 `Run` 与启动文件夹项目，就绪后自动恢复（RDP 90 秒，Full 45 秒）（也可调用 `startup.restore` 提前恢复）；重连已有子会话不会重复触发。

- **提示已有宿主**：从系统托盘唤出既有窗口即可。
- **鼠标点击无法进入子桌面**：先暂停活动 Worker，并取消勾选「仅查看」。
- **有画面无声音**：确认开启声音后已完成重连，并检查系统输出设备与音量混合器。
- **启动项恢复异常**：先点击「重试恢复」或执行 `alongdeskctl startup.restore`，恢复前不要继续新建会话。
- **导出排障日志**：使用本地脱敏诊断命令，详见[日志与诊断包](diagnostics.zh-CN.md)。
