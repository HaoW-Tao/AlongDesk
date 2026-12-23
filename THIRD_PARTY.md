# Third-Party Components

**English** · [简体中文](THIRD_PARTY.zh-CN.md) · [README](README.md)

## Component layout

The stable .NET SDK 10.0.x build places a single desktop runtime in `runtime/`. Host and Worker load the same `AlongDesk.Preview.dll`. Full native programs and audio components ship under `HeadlessSession/out/`. The root `AlongDesk-环境诊断与修复.cmd` contains the project's diagnostic script and uses local PowerShell. Preserve the notices in both `licenses/` directories. The [release guide](docs/release.md) lists files. [Security](SECURITY.md) describes the Full run directory DACL and LSA policy watcher.

Project-authored source code, scripts, and documentation are licensed under **GPL-3.0-only**, copyright 2026 HaoW-Tao and AlongDesk contributors. See [LICENSE](LICENSE) and [COPYRIGHT](COPYRIGHT). The project license does not relicense Microsoft components.

The shared preview library and [Full module](HeadlessSession/THIRD_PARTY.md) use C++/WinRT and statically linked MSVC runtime code.

| Component | Source and usage | Terms / notices |
| --- | --- | --- |
| [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) | Full audio relay, effect and setup | MIT License. See the [Full notices](HeadlessSession/THIRD_PARTY.md). |
| `MSTSCLib.dll`, `AxMSTSCLib.dll` | RDP COM/ActiveX interop assemblies for the Windows RDP ActiveX control (`mstscax.dll`) | Generated COM/ActiveX interop wrappers; `mstscax.dll` itself is supplied by Windows. |
| `AlongDesk.UIAutomation.Interop.dll` | Generated from the Windows `UIAutomationCore` type library (`EmbedInteropTypes`) | COM declarations only; `UIAutomationCore.dll` is supplied by Windows. |
| `Microsoft.Windows.SDK.NET.dll` | `Microsoft.Windows.SDK.NET.Ref` **10.0.19041.57** (`net10.0-windows10.0.19041.0`) for Windows Graphics Capture | Covered by [Microsoft Windows SDK terms](https://aka.ms/WinSDKLicenseURL) and [licenses/Windows-SDK-terms.txt](licenses/Windows-SDK-terms.txt). |
| `WinRT.Runtime.dll` | Supplied with the Windows SDK .NET targeting pack for CsWinRT projection support | Covered by [CsWinRT MIT license](https://github.com/microsoft/CsWinRT/blob/master/LICENSE) and [licenses/CsWinRT-MIT.txt](licenses/CsWinRT-MIT.txt). |
| `.NET 10` desktop runtime | Release ZIP bundles x64 `hostfxr`, `Microsoft.NETCore.App`, and `Microsoft.WindowsDesktop.App` under `runtime/` | Microsoft license terms and third-party notices are included at `runtime/LICENSE.txt` and `runtime/ThirdPartyNotices.txt`. |

No Windows system implementation DLLs (`mstscax.dll`, `termsrv.dll`, `UIAutomationCore.dll`, `d3d11.dll`, DWM DLLs) or third-party system patches are distributed.

## Regenerating COM Interop Assemblies

The three interop DLLs are committed build inputs so standard `.NET SDK` builds do not require Visual Studio COM import tools. To regenerate them on Windows x64 using the Windows / .NET Framework SDK tools:

```powershell
TlbImp.exe "$env:WINDIR\System32\mstscax.dll" /out:MSTSCLib.dll /namespace:MSTSCLib /machine:X64
AxImp.exe "$env:WINDIR\System32\mstscax.dll" /rcw:MSTSCLib.dll /out:AxMSTSCLib.dll
TlbImp.exe "$env:WINDIR\System32\UIAutomationCore.dll" /out:AlongDesk.UIAutomation.Interop.dll /namespace:Interop.UIAutomationClient /machine:X64
```

## Redistribution Notes

When redistributing GPL-covered binaries, provide the corresponding project source code and build instructions (see [Build & Release](docs/release.md)) and retain all component license notices under `licenses/` and `runtime/`.

References: [RDP ActiveX](https://learn.microsoft.com/en-us/windows/win32/termserv/remote-desktop-activex-control) · [TlbImp](https://learn.microsoft.com/en-us/dotnet/framework/tools/tlbimp-exe-type-library-importer) · [AxImp](https://learn.microsoft.com/en-us/dotnet/framework/tools/aximp-exe-windows-forms-activex-control-importer)
