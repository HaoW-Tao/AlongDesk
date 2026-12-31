# 构建与发布说明

[English](release.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [第三方组件说明](../THIRD_PARTY.zh-CN.md)

## 发行包结构与离线检查

**主程序、Worker、录制、输入组件及测试均须以管理员身份运行。** `alongdeskctl.exe` 和 `alongdesk-mcp.exe` 继承调用方权限，普通权限的 IDE 和 Python 脚本可直接通过标准输入输出调用。需要管理员权限的本地操作仍要从管理员终端执行。

| 位置 | 内容 |
| --- | --- |
| 根目录 | Host、CLI、Worker、MCP、两条路线共用的 `AlongDesk.Preview.dll`、`AlongDesk-环境诊断与修复.cmd` 及声明 |
| `runtime/` 和 `sdk/` | 分别存放共享 .NET 10 桌面运行时和公共 .NET 客户端 |
| `HeadlessSession/` | 兼容启动器、`out/FullBroker.exe`、`out/FullHost.dll`、`out/Audio/` 和 `licenses/WinPcmFork-MIT.txt` |
| `docs/`、`skills/alongdesk/` 和 `examples/` | 双语参考文档、Skill 镜像（含 `agents/openai.yaml` 与 `install-skill.ps1`）及客户端示例 |

从源码仓库运行 `python tests/Check-Docs.py`。打包后分别追加舞台目录和 ZIP 解压目录作为参数复查。在两处分别运行 `pwsh -File tests/Check-Package.ps1 -Package <目录>`。导出探针不会登录。核对 `computer.describe`、`system.inspect`、`diagnostic.check`、`audioPlugin.status` 和 MCP `tools/list`（`agent` 10 个，`all` 31 个，`semantic` 30 个，`computer` 14 个）。各项总数均已计入 4 个录制工具。

受保护的 `%ProgramData%\AlongDesk\FullRuns\Full-<guid>\` 目录和 `ConnectionRecovery` 策略日志属于本机状态，均不得随包分发。见[访问规则与策略看守](../SECURITY.zh-CN.md)。

使用 Windows x64、PowerShell 7 和稳定版 .NET SDK 10.0.x。`global.json` 从 10.0.100 起允许同一主次版本的最新功能带。打包会检查 Windows SDK 10.0.26100.0，并在根目录加入 `AlongDesk-环境诊断与修复.cmd`。使用 `scripts/package-diagnostics.ps1 -OutputDirectory <目录>` 可单独生成 CMD 和 ZIP。

发行包需要 Visual Studio C++ x64 工具和含 C++/WinRT、`IGraphicsCaptureSession5`、`fxc.exe` 的 Windows SDK（本机 26100 系列）。打包脚本重新编译两条路线的原生组件，缺少组件时报错。开发时仅运行 `dotnet build` 可编译托管项目。单独构建预览库用 `native/build.cmd`，构建 Full 和音频原生组件用 `HeadlessSession/build.cmd`。

离线构建前先初始化固定版本的 `third_party/WinPcmFork` 子模块，并安装带 CTest 的 CMake 3.21 或更高版本。Full 构建在 `HeadlessSession/out/WinPcmForkBuild` 运行三项离线 CTest，Broker 链接 `WinPcmFork.lib`。ZIP 的音频目录包含 `WinPcmFork.dll`、`WinPcmForkEffect.dll`、`WinPcmForkSetup.exe`、`AudioRelay.exe` 和 `AlongDeskTap.dll`。导入库、构建目录和实机验证工具仅留在源码工作区。

工具栏画面对比及 `viewer.benchmark` 使用同一个本地 DLL 中的 `Benchmark.cpp` 和 `FrameProbe.h`。即使只测纯 RDP，也需要随包附带 DLL。单独编译的测试程序仅供开发使用。

```powershell
git submodule update --init --recursive
dotnet build .\AlongDesk.sln -c Release
.\scripts\package.ps1 -OutputDirectory .\artifacts\run-a
```

`scripts/package.ps1` 会发布 Host、CLI、Worker 与 MCP Server、`sdk/AlongDesk.Client.dll`、可运行示例与源码、[SKILL.md](../SKILL.md)（同步复制至 `skills/alongdesk/`）、许可文件及随包文档，生成 `AlongDesk-1.0.1-win-x64.zip` 并保留临时 `stage-*` 目录供核查。包内所有可执行文件共享 `runtime/` 目录下的私有 .NET 10 桌面运行时。

## 校验与可重现构建

- **离线回归套件**：`dotnet run --project tests/Smoke/Smoke.csproj -c Release` 运行全部离线单元与模拟管道测试，不创建真实子会话、不改注册表、不注入桌面键鼠。
- **离屏真实 UIA 测试**：`dotnet run --project tests/Smoke/Smoke.csproj -c Release -- --uia-fixture` 在离屏无焦点激活窗体上验证真实 Windows UIA 控件树与操作模式。
- **独立发行包 CLI 校验**：在解压目录执行 `.\alongdeskctl.exe computer.describe` 确认 `computerProtocol: 1`；也可将环境变量 `ALONGDESK_TEST_BUNDLE` 指向解压目录后运行 `dotnet run --project tests/Smoke -c Release -- --filter ComputerCLI`。
- **确定性打包**：编译启用 `ContinuousIntegrationBuild=true`，不打包 PDB，压缩包条目按字典序排列并使用固定的 `1980-01-01` UTC 时间戳。

## CI 与实机子会话测试

CI 递归检出子模块。`tests/Check-Package.ps1` 核对原生导出、MIT 声明、CLI 协议、MCP 工具数量、只读插件状态和 Worker 支持探针。检查期间不登录、不安装音效、不执行音频恢复。

在仓库根目录运行 `dotnet build AlongDesk.sln -c Release`、`dotnet run --project tests/Smoke -c Release` 和 `pwsh -File tests/Check-Diagnostics.ps1`。`HeadlessSession\build.cmd` 编译原生组件。`alongdesk-worker.exe --check-full-support` 只检查控制台和实验性导出。显示、输入、音频和注销需另行实机验收。

实机子会话测试仅在已连接子桌面的本地交互机器上按需手动执行：

- `dotnet run --project tests/Live -c Release -- --run`（将发行包解压至 `dist/AlongDesk-1.0.1` 后附加 `--dist` 可测试打包二进制）。
- `dotnet run --project tests/InputLive -c Release -- --run` 配合 `tests/InteractionProbe` 验证跨调用持键、重复按键、鼠标轨迹、拖拽以及 `sendInput` / `rdp` 双输入通道。
- 分别连接 RDP 和 Full，各运行一次 `dotnet run --project tests/Smoke -c Release -- --recording-live <输出目录>`。每次以 60 FPS 录制子会话整屏，再以 37 FPS 录制管理员权限的测试窗口。测试逐条核对子窗口控件收到的 6 次按键、4 次鼠标点击及其释放事件，共 20 条，并核验录制事件的顺序、数量和来源，覆盖 SendInput、Unicode 和两组相对鼠标位移。暂停 Worker 后，子会话内的测试程序模拟水平和垂直滚轮，测试核对两条事件的来源均为 `manual`。全程不抢占主桌面前台，也不开启人工接管。
- `.\tests\Live\ComputerUse.ps1 -Package <解压路径> -Run` 使用独立 CLI 进程对随包示例应用验证托管 `computer.*` 全链路。

代码仓库：[HaoW-Tao/AlongDesk](https://github.com/HaoW-Tao/AlongDesk)。分发受 GPL 约束的二进制包时，请附带对应版本的源码与构建说明，并保留组件许可声明（详见 [THIRD_PARTY.zh-CN.md](../THIRD_PARTY.zh-CN.md)）。
