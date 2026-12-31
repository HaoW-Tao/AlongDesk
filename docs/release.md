# Build and Release

**English** · [简体中文](release.zh-CN.md) · [README](../README.md) · [Third-Party Components](../THIRD_PARTY.md)

## Release layout and offline checks

**Run the Host, Worker, recorder, input helpers and tests as administrator.** `alongdeskctl.exe` and `alongdesk-mcp.exe` inherit the caller’s privileges. An ordinary IDE or Python script can start them with redirected input and output. Use an elevated terminal for local operations that need administrator access.

| Location | Contents |
| --- | --- |
| Root | Host, CLI, Worker, MCP, `AlongDesk.Preview.dll` for both routes, `AlongDesk-环境诊断与修复.cmd` and notices |
| `runtime/` and `sdk/` | Shared .NET 10 desktop runtime and public .NET client, respectively |
| `HeadlessSession/` | Launchers, `out/FullBroker.exe`, `out/FullHost.dll`, `out/Audio/` and `licenses/WinPcmFork-MIT.txt` |
| `docs/`, `skills/alongdesk/` and `examples/` | Bilingual references, mirrored Skill (with `agents/openai.yaml` and `install-skill.ps1`), and sample clients |

From a source checkout run `python tests/Check-Docs.py`. After packaging, repeat it with the staging path and the extracted ZIP path. Run `pwsh -File tests/Check-Package.ps1 -Package <directory>` on each. The export probe does not log in. Verify `computer.describe`, `system.inspect`, `diagnostic.check`, `audioPlugin.status` and MCP `tools/list` (`agent` 10, `all` 31, `semantic` 30, `computer` 14). Each count includes the four recording tools.

The protected `%ProgramData%\AlongDesk\FullRuns\Full-<guid>\` directory and the `ConnectionRecovery` policy journal are machine state. Exclude both from distribution. See [access rules and policy watcher](../SECURITY.md).

Use Windows x64, PowerShell 7 and stable .NET SDK 10.0.x. `global.json` selects the latest available feature band from 10.0.100. Packaging checks Windows SDK 10.0.26100.0 and includes `AlongDesk-环境诊断与修复.cmd` at the root. Run `scripts/package-diagnostics.ps1 -OutputDirectory <folder>` to build just the CMD and ZIP.

Packaging requires Visual Studio C++ x64 tools and a Windows SDK with C++/WinRT, `IGraphicsCaptureSession5` and `fxc.exe` (26100 series locally). The script rebuilds both native components and fails if either is missing. Use `dotnet build` for managed projects, `native/build.cmd` for the shared preview library alone or `HeadlessSession/build.cmd` for the Full and audio native payload.

Initialize the pinned `third_party/WinPcmFork` submodule before an offline build. Install CMake 3.21 or later with CTest. The Full build runs all three offline CTests in `HeadlessSession/out/WinPcmForkBuild` and links the Broker with `WinPcmFork.lib`. The ZIP ships `WinPcmFork.dll`, `WinPcmForkEffect.dll` and `WinPcmForkSetup.exe` alongside `AudioRelay.exe` and `AlongDeskTap.dll`. Import libraries, build trees and live verification tools stay in the checkout.

The toolbar benchmark and `viewer.benchmark` use `Benchmark.cpp` and `FrameProbe.h` in the same native DLL. Include it for benchmarking even if testing the RDP-only viewer. The separate fixture executable is for development only.

```powershell
git submodule update --init --recursive
dotnet build .\AlongDesk.sln -c Release
.\scripts\package.ps1 -OutputDirectory .\artifacts\run-a
```

`scripts/package.ps1` publishes the Host, CLI, Worker, and MCP Server, the public client DLL under `sdk/`, runnable examples with source, [SKILL.md](../SKILL.md) (mirrored under `skills/alongdesk/`), license files, and portable documentation into `AlongDesk-1.0.1-win-x64.zip`, retaining the staging folder for inspection. All bundled executables load the single private .NET 10 desktop runtime under `runtime/`.

## Verification and Reproducibility

- **Offline regression suite**: `dotnet run --project tests/Smoke/Smoke.csproj -c Release` runs all unit and mock-transport suites without creating a Child Session, modifying registry state, or injecting desktop input.
- **Offscreen UIA fixture**: `dotnet run --project tests/Smoke/Smoke.csproj -c Release -- --uia-fixture` exercises real UIA patterns against an offscreen non-activating WinForms fixture.
- **CLI bundle verification**: run `.\alongdeskctl.exe computer.describe` from the extracted archive and verify `computerProtocol: 1`, or set `ALONGDESK_TEST_BUNDLE` to the extracted directory and run `dotnet run --project tests/Smoke -c Release -- --filter ComputerCLI`.
- **Deterministic packaging**: projects compile with `ContinuousIntegrationBuild=true`, no PDBs or revision suffixes are packaged, and ZIP entries are sorted ordinally with a fixed 1980-01-01 UTC timestamp.

## CI and Live Child-Session Harnesses

CI checks out submodules recursively. `tests/Check-Package.ps1` checks the native exports, MIT notice, CLI protocols, MCP tool counts, read-only plugin status and the Worker support probe. These checks do not log in, install an effect or start audio recovery.

Run `dotnet build AlongDesk.sln -c Release`, `dotnet run --project tests/Smoke -c Release` and `pwsh -File tests/Check-Diagnostics.ps1` from the repository root. `HeadlessSession\build.cmd` builds the native payload. `alongdesk-worker.exe --check-full-support` checks console eligibility and exports without starting a login. Live display, input, audio and sign-out require separate validation.

Live child-session tests are opt-in local operations on a prepared interactive Windows machine:

- `dotnet run --project tests/Live -c Release -- --run` (pass `--dist` after extracting a release ZIP into `dist/AlongDesk-1.0.1` to test packaged binaries).
- `dotnet run --project tests/InputLive -c Release -- --run` exercises held keys, repeats, mouse paths, drag-and-drop, and both `sendInput` and `rdp` transports via `tests/InteractionProbe`.
- Run `dotnet run --project tests/Smoke -c Release -- --recording-live <output-directory>` once with RDP connected and once with Full connected. Each run records the entire companion desktop at 60 FPS and an elevated test window at 37 FPS. The test checks all 20 forwarded transitions (six key presses and four mouse clicks, including releases) against what the child control received. It verifies the order, count and source of recorded events, including SendInput, Unicode and two relative mouse movements. With the Worker paused, the child simulates horizontal and vertical scrolling and checks for `manual` attribution. The test leaves foreground focus on the main desktop undisturbed and never enables manual takeover.
- `.\tests\Live\ComputerUse.ps1 -Package <extracted-path> -Run` exercises multi-process CLI `computer.*` operations against the bundled demo apps.

Repository: [HaoW-Tao/AlongDesk](https://github.com/HaoW-Tao/AlongDesk). When distributing GPL-covered binaries, provide the corresponding source code and build instructions and preserve component notices (see [THIRD_PARTY.md](../THIRD_PARTY.md)).
