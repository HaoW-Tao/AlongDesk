# 安全说明

[English](SECURITY.md) · **简体中文** · [返回首页](README.zh-CN.md)

AlongDesk 是本机 Windows 子会话与自动化运行环境，**并非虚拟机或安全沙箱**。

## 可选会话功能

- RDP 画面设置默认不修改系统帧间隔。非零 `rdpFrameIntervalMs` 会在连接或重连时短暂影响机器级设置，见[恢复机制](docs/rdp-child-session.zh-CN.md)。
- [Full](HeadlessSession/docs/design.zh-CN.md) 是单独运行的实验性管理进程。登录期间使用临时 LocalSystem 服务和临时显示设置，默认抑制常规自启动。请在可信目录中运行，避免分享 `HeadlessSession/Private` 和 `HeadlessSession/Runs`。登录可能导致主桌面持续失声。

## 信任边界

- Host 需要以管理员权限运行。本机命名管道（`AlongDesk-<SID>-<SessionId>` 与 `AlongDesk-Worker-<SID>-<WorkerId>`）仅向当前登录用户的个人 SID 授权，且仅接受来自主会话与当前活动子会话的连接；该机制用于隔离同机其他账户，不隔离当前账户下已运行的其他程序。
- 子会话与主会话共享同一 Windows 账户、文件系统、注册表、已安装应用及硬件资源。Worker 的 `--allow-exe` 用于约束自动化操作目标，不限制目标程序自身的文件读写与网络访问。
- Worker 在执行动作前会校验会话身份、进程/窗口身份、几何边界与输入持有权。超时或暂停不会回滚目标程序已经接受的变更，重试前请先观察当前状态。
- 「新建子桌面时跳过登录自启动」（`startupPolicy: "suppress"`，默认关闭）会在新建子会话前写入本地恢复日志，临时停用常规 `Run` 与启动文件夹项目，并在会话就绪约 90 秒后（或断开、注销、退出、下次启动 Host 时）自动恢复未变更项。
- 剪贴板共享默认关闭，修改后在下次连接生效。截图、UIA 控件树与原始接口响应可能包含子桌面中正在显示的敏感信息。
- 本项目不包含任何网络监听端口、遥测采集或自动上传逻辑。请勿在未设计独立认证与鉴权机制的情况下通过网络转发本机命名管道。

## 问题与漏洞反馈

请勿在公开 Issue 中附带凭据、原始启动恢复文件、含个人信息的截图或未经检查的日志。

- 安全漏洞请通过仓库 **Security** 标签页下的 **Report a vulnerability** 私密通道提交，附上最小复现步骤、版本号与错误码。
- 不含敏感信息的常规缺陷可直接提交 GitHub Issue。
- `alongdeskctl diagnostic.export` 可在本地生成仅含白名单元数据的诊断包（详见[日志与诊断包](docs/diagnostics.zh-CN.md)），不包含请求/响应正文、输入文本、剪贴板、路径与截图。分享前仍建议先在本地核查压缩包内容。
