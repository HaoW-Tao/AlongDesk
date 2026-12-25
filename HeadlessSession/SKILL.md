---
name: alongdesk-full-session
description: "Configure, diagnose, and test AlongDesk's optional Full headless interactive session route (EXPERIMENTAL_WTSCreateHeadlessSession), preset or custom high-refresh GPU display modes, and WinPcmFork per-desktop audio routing. For normal background GUI automation on either route, use the primary alongdesk skill."
license: GPL-3.0-only
metadata:
  version: "1.0.0"
---

# AlongDesk Full Session Route (`route: "full"`)

For standard background Computer Use (`computer_open` / `computer.open`, UIA trees, screenshots, compound `steps`, and clean close), read the primary [AlongDesk Skill](../SKILL.md) and pass `"route": "full"` when requested. Read this skill when configuring, benchmarking, or troubleshooting Full headless-session display, input, audio relay, or native builds.

## 1. Route Selection, Credentials & Session Lifetime

- **Capability preflight**: Inspect `host.capabilities.fullSession` (`installed`, `supported`, `automation: true`) and `session.status.sessionRoute` before selecting Full.
- **Temporary vs. persistent selection**:
  - `AlongDesk.exe --full` (or `--route full`) selects Full for one launch without overwriting preferences; add `--connect` to sign in immediately. Use `settings.set` with `{"sessionRoute":"full"}` only when saving a persistent preference.
  - Switching between `rdp` and `full` requires signing out any active companion desktop first (`session_route_busy`)—always ask permission before calling `session.logoff` on a live session.
- **Password requirement**: Full requires a non-empty Windows account password (`full_password_required` on passwordless local accounts, which should use `rdp`; Windows Hello PIN cannot substitute for the password). Both routes share `%LOCALAPPDATA%\AlongDesk\session-credential.dat` (DPAPI encrypted after an authenticated Seat handshake).
- **Disconnect vs. Sign-out**:
  - `session.disconnect` stops the automation Worker and closes the viewer while keeping the Full login and Seat alive; `session.connect` reattaches in ~0.5s.
  - `viewer.hide`, `viewer.show`, PiP, click-through `ghost`, and crop only affect the main-desktop viewer while automation continues.
  - `session.logoff` closes all companion apps. While Full is active, `host.quit` returns `full_session_active`. Inspect `session.full_exit` (`data.result.confirmed`) or `full_logoff_unconfirmed` before assuming sign-out completed.

## 2. Live Display Modes, GPU Preview & Pointer Control

- **Display preferences & live resize**:
  - Save defaults via `settings.set`: `fullRefreshHz` (common presets or custom positive integer `Hz`, default `144`), `fullCaptureMode` (`auto` tries DXGI then WGC; or explicit `dxgi`, `dxgiSync`, `wgc`).
  - Request runtime changes via `display.set --json '{"width":1920,"height":1080,"refreshHz":144,"live":true}'` (omit `live` to defer until next login).
  - Always verify `session.status.fullDisplay` and `display.modeMatched` (`display.pending` marks deferred changes), then re-observe before issuing coordinate actions. Some display drivers expose only one mode per login.
  - Check GPU adapter negotiation via `preview.path` (`"gpu"`), `preview.activeMode`, `preview.presentedFrames`, `outputLuid`, `captureLuid`, `viewerLuid`, and `preview.cpuFallback` (~30 FPS memory-transfer fallback).
  - Run `viewer.benchmark` only on a visible, unobstructed, idle viewer (compares 3 GPU modes on Full vs. 5 modes on RDP).
- **Extended mouse, Seat transport & Human Takeover (View-Only reminder)**:
  - Pointer coordinates use delivered capture `image_pixels` (excluding viewer black bars). Extended mouse supports `button` (`left/right/middle/x1/x2`) and `horizontal: true` scrolling. On Full, `transport: "rdp"` executes via the authenticated Seat and reports `effectiveTransport: "sendInput"`.
  - **Manual takeover & relative mouse**: Background automation normally enables **View only (`仅查看`)**. Whenever pausing for human takeover—or before enabling manual 3D relative mouse (`viewer.set {"relativeMouse":true}` or `Ctrl+Alt+M` on a focused interactive GPU preview, `Esc` to release)—verify `inputReleased: true`, surface the viewer if hidden/ghost, and **explicitly remind the user to disable View only (`取消勾选「仅查看」` / click `「允许人工操作」 / Allow manual control`, or use `「暂停并接管」 / Pause and take over`)**.

## 3. WinPcmFork Cross-Session Audio & Guided Diagnostics

- **Per-desktop Volume Mixer**: Full defaults to `fullAudioMode: "relay"` (powered by WinPcmFork), exposing separate **`AlongDesk · 主桌面`** and **`AlongDesk · Full`** sliders in Windows Volume Mixer while keeping per-app sliders and third-party audio effects. Full starts muted by default (`fullKeepAudio: true` or `Open.ps1 -KeepFullAudio` starts unmuted; `fullAudioMode: "native"` or `-NativeMainAudio` skips routing).
- **Endpoint migration & console recovery**:
  - `audioPlugin.status` is read-only (`legacyInstalled: true` marks older plugins cleaned up on the next routed login, reset, or uninstall).
  - `session.status.fullAudioRebindRequired: true` means the default playback device changed; save work and sign out of Full before starting a new routed login (disconnecting and reattaching keeps the previous device).
  - Never run standalone `WinPcmForkSetup.exe recover` while any Full session is active. Host checks console playback automatically after confirmed sign-out (`fullRecoverAudioOnExit: true`, reported in `fullAudioStatus`).
- **Diagnose before repairing**:
  - Inspect `diagnosticCode` and `diagnosticStage` on errors, then run read-only `alongdeskctl.exe diagnostic.check --params '{"route":"full"}'` (works offline without starting Host).
  - Explain the available `issues[].remediations[]` option (`cause`, `impact`, `scope`, `rollback`, including any brief Windows Audio interruption or single-run fallback `retryNative` / `retryRdp`), and invoke elevated `diagnostic.repair`, `diagnostic.restore`, `audioPlugin.reset`, or `audioPlugin.uninstall` with `confirm: true` **only** after explicit user approval.

## 4. Build, Verification & References

- Offline build & checks from repository root: `HeadlessSession\build.cmd --native-only`, `dotnet build AlongDesk.sln -c Release`, `dotnet run --project tests/Smoke -c Release`, and `pwsh -File tests/Check-Diagnostics.ps1`. `alongdesk-worker.exe --check-full-support` probes exports and console eligibility without creating a login.
- References: [Full Overview](README.md) · [Design & Boundaries](docs/design.md) · [Audio Relay](docs/audio-relay.md) · [Testing & Live Evidence](docs/testing.md) · [Session Routes](../docs/session-routes.md) · [Diagnostics](../docs/diagnostics.md)
