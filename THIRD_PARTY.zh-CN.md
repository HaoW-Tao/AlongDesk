# 第三方组件说明

[English](THIRD_PARTY.md) · **简体中文** · [返回首页](README.zh-CN.md)

## 组件布局

稳定版 .NET SDK 10.0.x 构建将一份桌面运行时置于 `runtime/`。Host 和 Worker 共用 `AlongDesk.Preview.dll`。Full 原生程序和音频组件随 `HeadlessSession/out/` 分发。根目录的 `AlongDesk-环境诊断与修复.cmd` 内嵌项目诊断脚本并使用本机 PowerShell。请保留两个 `licenses/` 目录中的声明。文件清单见[发布指南](docs/release.zh-CN.md)，Full 运行目录 DACL 和 LSA 策略看守见[安全说明](SECURITY.zh-CN.md)。

本项目自研源码、脚本与文档采用 **GPL-3.0-only** 许可证，版权所有 © 2026 HaoW-Tao 及 AlongDesk 贡献者，详见 [LICENSE](LICENSE) 与 [COPYRIGHT](COPYRIGHT)。本项目许可证不对微软组件重新授权。

共享预览库和 [Full 模块](HeadlessSession/THIRD_PARTY.zh-CN.md)使用 C++/WinRT 和静态链接的 MSVC 运行库。

| 组件 | 来源与用途 | 条款与声明 |
| --- | --- | --- |
| [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) | Full 音频路由、音效与安装工具 | MIT License，详见 [Full 组件说明](HeadlessSession/THIRD_PARTY.zh-CN.md)。 |
| `MSTSCLib.dll`, `AxMSTSCLib.dll` | Windows RDP ActiveX 控件（`mstscax.dll`）的 COM/ActiveX 互操作程序集 | 生成的互操作包装层；`mstscax.dll` 本体由 Windows 系统提供。 |
| `AlongDesk.UIAutomation.Interop.dll` | 由本机 Windows `UIAutomationCore` 类型库生成（`EmbedInteropTypes`） | 仅含 COM 接口声明；`UIAutomationCore.dll` 本体由 Windows 系统提供。 |
| `Microsoft.Windows.SDK.NET.dll` | `Microsoft.Windows.SDK.NET.Ref` **10.0.19041.57**（`net10.0-windows10.0.19041.0`），用于 Windows Graphics Capture | 适用 [Microsoft Windows SDK 许可条款](https://aka.ms/WinSDKLicenseURL) 及随包 [licenses/Windows-SDK-terms.txt](licenses/Windows-SDK-terms.txt)。 |
| `WinRT.Runtime.dll` | 随上述 Windows SDK .NET 目标包提供，用于 CsWinRT 投影运行时支持 | 适用 [CsWinRT MIT 许可证](https://github.com/microsoft/CsWinRT/blob/master/LICENSE) 及随包 [licenses/CsWinRT-MIT.txt](licenses/CsWinRT-MIT.txt)。 |
| `.NET 10` 桌面运行时 | 发行包 `runtime/` 目录内置 x64 `hostfxr`、`Microsoft.NETCore.App` 与 `Microsoft.WindowsDesktop.App` | 微软许可条款与第三方声明随包附于 `runtime/LICENSE.txt` 与 `runtime/ThirdPartyNotices.txt`。 |

本项目不分发任何 Windows 系统实现 DLL（如 `mstscax.dll`、`termsrv.dll`、`UIAutomationCore.dll`、`d3d11.dll`、DWM 组件）或第三方系统补丁。

## 重新生成 COM 互操作程序集

仓库内置上述三个互操作 DLL 作为构建输入，以便普通 `.NET SDK` 构建无需额外安装 Visual Studio COM 导入工具。如需在 Windows x64 环境使用 Windows / .NET Framework SDK 工具重新生成：

```powershell
TlbImp.exe "$env:WINDIR\System32\mstscax.dll" /out:MSTSCLib.dll /namespace:MSTSCLib /machine:X64
AxImp.exe "$env:WINDIR\System32\mstscax.dll" /rcw:MSTSCLib.dll /out:AxMSTSCLib.dll
TlbImp.exe "$env:WINDIR\System32\UIAutomationCore.dll" /out:AlongDesk.UIAutomation.Interop.dll /namespace:Interop.UIAutomationClient /machine:X64
```

## 分发说明

分发受 GPL 约束的二进制包时，请同时提供对应版本的项目源码与构建说明（见[构建与发布说明](docs/release.zh-CN.md)），并保留 `licenses/` 与 `runtime/` 目录下的组件许可文件。

参考文档：[RDP ActiveX](https://learn.microsoft.com/en-us/windows/win32/termserv/remote-desktop-activex-control) · [TlbImp](https://learn.microsoft.com/en-us/dotnet/framework/tools/tlbimp-exe-type-library-importer) · [AxImp](https://learn.microsoft.com/en-us/dotnet/framework/tools/aximp-exe-windows-forms-activex-control-importer)
