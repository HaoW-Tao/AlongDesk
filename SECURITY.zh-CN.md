# 安全说明

[English](SECURITY.md) · **简体中文** · [返回首页](README.zh-CN.md)

## 特权操作

请从可信安装目录运行 Host、Worker 和共享 `runtime/`。每次 Full 登录将白名单原生文件复制到 `%ProgramData%\AlongDesk\FullRuns\Full-<guid>\` 并核对 SHA-256。Host 逐级拒绝重解析点，检查目录所有者和访问权限。SYSTEM 和 Administrators 完全控制，当前用户对运行文件只有读取和执行权限，可写 `logs\`。哈希用于查验复制前后一致性，仍需单独核实原始发行包来源。请保护 Worker 路径、Broker 状态和日志。

`diagnostic.check` 和 `audioPlugin.status` 只读检查本机。在管理员 CLI 传 `confirm:true` 或在 `AlongDesk-环境诊断与修复.cmd` 批准修复前，请核对变更。RDP 空密码租约与经典模式试连共用机器级互斥锁、`HKLM\SOFTWARE\AlongDesk\ConnectionRecovery` 和 `--watch-policy` 看守进程。回滚前检查外部修改。永久模式通过验证后持续生效，直到显式还原。Full 需要 Windows 密码，不使用空密码租约。音频插件变更可能中断录音或播放。见[诊断](docs/diagnostics.zh-CN.md)和[发行包结构](docs/release.zh-CN.md)。

两条路线都不会静默改写 `DevicePasswordLessBuildVersion`。仅允许 Windows Hello 的设备可在「账户 → 登录选项」检查限制。确认执行本机 `diagnostic.repair` 的 `action:"passwordless"` 后，先把原 DWORD 值 2 备份到 `HKLM\SOFTWARE\AlongDesk\ConnectionRecovery`，再写入 0 并回读核验。此电脑将允许使用 Microsoft 账户密码登录，日常 PIN 解锁仍可用。单独还原该设置需调用 `diagnostic.restore` 并传 `{"action":"passwordless","confirm":true}`。遇到冲突值会停止还原。省略 `action` 针对经典认证策略。

诊断检查不试验密码、不解密保存的凭据，只从同会话已运行的 Host 读取运行期证据。回退试连要求空闲桌面，可能产生真实登录。`startupRestore` 跳过存活或状态不明的进程并保留外部修改。切勿通过诊断命令传递凭据。

AlongDesk 是本机 Windows 子会话与自动化运行环境，**并非虚拟机或安全沙箱**。

## 可选会话功能

- RDP 画面设置默认不修改系统帧间隔。非零 `rdpFrameIntervalMs` 会在连接或重连时短暂影响机器级设置，见[恢复机制](docs/rdp-child-session.zh-CN.md)。
- [Full](HeadlessSession/docs/design.zh-CN.md) 使用临时 LocalSystem 服务和受限的 `%ProgramData%\AlongDesk\FullRuns`。仅从可信目录运行。登录可能影响主桌面声音。

## 信任边界

- Host 需要以管理员权限运行。本机命名管道（`AlongDesk-<SID>-<SessionId>` 与 `AlongDesk-Worker-<SID>-<WorkerId>`）仅向当前登录用户的个人 SID 授权，且仅接受来自主会话与当前活动子会话的连接；该机制用于隔离同机其他账户，不隔离当前账户下已运行的其他程序。
- 子会话与主会话共享同一 Windows 账户、文件系统、注册表、已安装应用及硬件资源。Worker 的 `--allow-exe` 用于约束自动化操作目标，不限制目标程序自身的文件读写与网络访问。
- Worker 在执行动作前会校验会话身份、进程/窗口身份、几何边界与输入持有权。超时或暂停不会回滚目标程序已经接受的变更，重试前请先观察当前状态。
- 「新建子桌面时跳过登录自启动」（`startupPolicy: "suppress"`，默认关闭）会在新建子会话前写入本地恢复日志，临时停用常规 `Run` 与启动文件夹项目，并在会话就绪后（RDP 约 90 秒，Full 约 45 秒）（或断开、注销、退出、下次启动 Host 时）自动恢复未变更项。
- 剪贴板共享默认关闭，修改后在下次连接生效。截图、UIA 控件树与原始接口响应可能包含子桌面中正在显示的敏感信息。
- 本项目不包含任何网络监听端口、遥测采集或自动上传逻辑。请勿在未设计独立认证与鉴权机制的情况下通过网络转发本机命名管道。

## 问题与漏洞反馈

请勿在公开 Issue 中附带凭据、原始启动恢复文件、含个人信息的截图或未经检查的日志。

- 安全漏洞请通过仓库 **Security** 标签页下的 **Report a vulnerability** 私密通道提交，附上最小复现步骤、版本号与错误码。
- 不含敏感信息的常规缺陷可直接提交 GitHub Issue。
- `alongdeskctl diagnostic.export` 可在本地生成仅含白名单元数据的诊断包（详见[日志与诊断包](docs/diagnostics.zh-CN.md)），不包含请求/响应正文、输入文本、剪贴板、路径与截图。分享前仍建议先在本地核查压缩包内容。
