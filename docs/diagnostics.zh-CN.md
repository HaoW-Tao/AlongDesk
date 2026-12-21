# 日志与诊断包

[English](diagnostics.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [Host 与命令行接口](interfaces.zh-CN.md)

适用 AlongDesk 0.9.1（协议 `0.9`）。AlongDesk 在本地记录结构化元数据日志，并提供 `alongdeskctl diagnostic.export` 离线打包工具，无遥测采集或自动上传。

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

- `environment.json`：项目版本、协议版本、Windows 与运行时版本、架构，以及交互桌面、管理员权限、RDP ActiveX 注册和 Child Session 策略的布尔检查结果；不含用户名、SID、计算机名、IP、PID、会话号或软件列表。
- `logs/host.jsonl`、`logs/worker.jsonl`、`logs/cli.jsonl`：按时间顺序重新序列化的白名单元数据记录（未知字段自动丢弃）。
- `summary.json` 与 `README.txt`：导出时间、导出/跳过条数与隐私范围说明。

脱敏不等于完全匿名——方法名、时间戳与耗时仍会体现操作节律，对外分享前建议先在本地审阅压缩包内容。
