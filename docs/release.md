# Build and Release

[README](../README.md) · [Third-Party Components](../THIRD_PARTY.md)

Use Windows x64, PowerShell 7 (`pwsh`), and **.NET SDK 10.0.404** pinned in `global.json`.

```powershell
dotnet build .\AlongDesk.sln -c Release
.\scripts\package.ps1 -OutputDirectory .\artifacts\run-a
```

`scripts/package.ps1` publishes the Host, CLI, Worker, and MCP Server, the public client DLL under `sdk/`, runnable examples with source, [SKILL.md](../SKILL.md) (mirrored under `skills/alongdesk/`), license files, and portable documentation into `AlongDesk-0.9.0-win-x64.zip`, retaining the staging folder for inspection. All bundled executables load the single private .NET 10 desktop runtime under `runtime/`.

## Verification and Reproducibility

- **Offline regression suite**: `dotnet run --project tests/Smoke/Smoke.csproj -c Release` runs all unit and mock-transport suites without creating a Child Session, modifying registry state, or injecting desktop input.
- **Offscreen UIA fixture**: `dotnet run --project tests/Smoke/Smoke.csproj -c Release -- --uia-fixture` exercises real UIA patterns against an offscreen non-activating WinForms fixture.
- **CLI bundle verification**: run `.\alongdeskctl.exe computer.describe` from the extracted archive and verify `computerProtocol: 1`, or set `ALONGDESK_TEST_BUNDLE` to the extracted directory and run `dotnet run --project tests/Smoke -c Release -- --filter ComputerCLI`.
- **Deterministic packaging**: projects compile with `ContinuousIntegrationBuild=true`, no PDBs or revision suffixes are packaged, and ZIP entries are sorted ordinally with a fixed 1980-01-01 UTC timestamp.

## CI and Live Child-Session Harnesses

`.github/workflows/build.yml` runs on `windows-2022` with read-only repository permissions: it builds `AlongDesk.sln`, runs `tests/Smoke`, packages the Windows x64 archive, and uploads it as a 14-day workflow artifact without starting a real Child Session.

Live child-session tests are opt-in local operations on a prepared interactive Windows machine:

- `dotnet run --project tests/Live -c Release -- --run` (pass `--dist` after extracting a release ZIP into `dist/AlongDesk-0.9.0` to test packaged binaries).
- `dotnet run --project tests/InputLive -c Release -- --run` exercises held keys, repeats, mouse paths, drag-and-drop, and both `sendInput` and `rdp` transports via `tests/InteractionProbe`.
- `.\tests\Live\ComputerUse.ps1 -Package <extracted-path> -Run` exercises multi-process CLI `computer.*` operations against the bundled demo apps.

Repository: [HaoW-Tao/AlongDesk](https://github.com/HaoW-Tao/AlongDesk). When distributing GPL-covered binaries, provide the corresponding source code and build instructions and preserve component notices (see [THIRD_PARTY.md](../THIRD_PARTY.md)).
