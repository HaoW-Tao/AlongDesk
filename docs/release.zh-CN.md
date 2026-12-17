# 构建与发布说明

[English](release.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [第三方组件说明](../THIRD_PARTY.zh-CN.md)

在 Windows x64 环境下使用 PowerShell 7（`pwsh`）与 `global.json` 锁定的 **.NET SDK 10.0.404**：

```powershell
dotnet build .\AlongDesk.sln -c Release
.\scripts\package.ps1 -OutputDirectory .\artifacts\run-a
```

`scripts/package.ps1` 会发布 Host、CLI、Worker 与 MCP Server、`sdk/AlongDesk.Client.dll`、可运行示例与源码、[SKILL.md](../SKILL.md)（同步复制至 `skills/alongdesk/`）、许可文件及随包文档，生成 `AlongDesk-0.9.0-win-x64.zip` 并保留临时 `stage-*` 目录供核查。包内所有可执行文件共享 `runtime/` 目录下的私有 .NET 10 桌面运行时。

## 校验与可重现构建

- **离线回归套件**：`dotnet run --project tests/Smoke/Smoke.csproj -c Release` 运行全部离线单元与模拟管道测试，不创建真实子会话、不改注册表、不注入桌面键鼠。
- **离屏真实 UIA 测试**：`dotnet run --project tests/Smoke/Smoke.csproj -c Release -- --uia-fixture` 在离屏无焦点激活窗体上验证真实 Windows UIA 控件树与操作模式。
- **独立发行包 CLI 校验**：在解压目录执行 `.\alongdeskctl.exe computer.describe` 确认 `computerProtocol: 1`；也可将环境变量 `ALONGDESK_TEST_BUNDLE` 指向解压目录后运行 `dotnet run --project tests/Smoke -c Release -- --filter ComputerCLI`。
- **确定性打包**：编译启用 `ContinuousIntegrationBuild=true`，不打包 PDB，压缩包条目按字典序排列并使用固定的 `1980-01-01` UTC 时间戳。

## CI 与实机子会话测试

`.github/workflows/build.yml` 在 `windows-2022` 上以只读仓库权限执行：完成编译、离线 `Smoke` 回归与 `package.ps1` 打包，并将 ZIP 作为 14 天构建产物上传，全程不连接真实子会话。

实机子会话测试仅在已连接子桌面的本地交互机器上按需手动执行：

- `dotnet run --project tests/Live -c Release -- --run`（将发行包解压至 `dist/AlongDesk-0.9.0` 后附加 `--dist` 可测试打包二进制）。
- `dotnet run --project tests/InputLive -c Release -- --run` 配合 `tests/InteractionProbe` 验证跨调用持键、重复按键、鼠标轨迹、拖拽以及 `sendInput` / `rdp` 双输入通道。
- `.\tests\Live\ComputerUse.ps1 -Package <解压路径> -Run` 使用独立 CLI 进程对随包示例应用验证托管 `computer.*` 全链路。

代码仓库：[HaoW-Tao/AlongDesk](https://github.com/HaoW-Tao/AlongDesk)。分发受 GPL 约束的二进制包时，请附带对应版本的源码与构建说明，并保留组件许可声明（详见 [THIRD_PARTY.zh-CN.md](../THIRD_PARTY.zh-CN.md)）。
