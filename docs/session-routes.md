# Session routes and upgrades

**English** · [简体中文](session-routes.zh-CN.md) · [Home](../README.md) · [Host API](interfaces.md)

## Choosing a desktop

| | RDP child session | Full headless session (experimental) |
| --- | --- | --- |
| Open | `AlongDesk.exe` → **Connect desktop**, or `alongdeskctl host.start` with `connect:true` | **Full desktop (experimental)…**, `AlongDesk.exe --full` or `HeadlessSession\Open Desktop.cmd` |
| Control | Manual, CLI, .NET, Python, Worker, MCP, Computer Use | Separate manual viewer in Simplified Chinese. No Host or Worker API |
| Video | Native ActiveX by default. Optional WGC, DXGI, synchronized DXGI or view-only eco | Same-GPU shared texture. Auto (DXGI with WGC fallback), DXGI or WGC. 2560 × 1440 at 144 Hz by default |
| Login | Existing RDP preferences and credential store | Current console account password. Separate opt-in storage in `HeadlessSession\Private`. No PIN or blank password |
| Disconnect | Stops Worker. Reconnect to the child and start a new Worker | Detach the viewer while keeping the manager running. Reattach in the same manager |
| End | Sign out the child via the Host | End the desktop in the Full menu. Losing the manager may also sign it out |

**Full login can interrupt main desktop audio even after sign-out.** It uses experimental Windows exports, elevation, a temporary service and temporary display settings. Avoid overlapping logins while either route suppresses shared startup items. Both desktops share the user profile. Save work before ending a session. See the [Full guide](../HeadlessSession/README.md) for controls and recovery.

Run `HeadlessSession\out\ConsoleAudio.exe check` to measure output without signing in. After confirmed Full sign-out the viewer stops the relay and [checks and restores playback](../HeadlessSession/README.md#main-desktop-audio) automatically. Persistent silence triggers a Windows Audio restart and restoration of active dependents, briefly interrupting playback and recording. Use `-SkipAudioCheck` to opt out. Hiding and detaching keep Full alive. RDP audio is unchanged.

Full [relays compatible shared playback](../HeadlessSession/docs/audio-relay.md) from existing and new console apps. In the Windows volume mixer on each desktop, use **AlongDesk · 主桌面** or **AlongDesk · Full** for that desktop and the usual app entries for individual levels. Full starts muted as a group. The speaker master is shared. Setup and updates briefly restart Windows Audio. Use `Open.ps1 -KeepFullAudio` to start Full unmuted or `-NativeMainAudio` to skip routing.

The toolbar opens the Full connection dialog without logging in or changing the RDP target. The standalone `--full` switch takes no other Host flags. To preselect capture and refresh rate, run `powershell.exe -NoProfile -File .\HeadlessSession\Open.ps1 -Capture WGC -Hz 120 -ViewOnly`. Use `-TestMode` for locked view-only checks. Full never becomes the target of `session.*`, `computer.*` or `host.quit`. There is no automatic route switch.

## Upgrading from 0.9.0

1. Finish automation, close the previous Host and replace the complete extracted directory. Keep the same location for existing paths. A running Host can still own the shared pipe. Verify `host.capabilities.hostVersion` and `session.status.sessionRoute` before starting work.
2. Keep the CLI, Host, Worker and MCP from the same release. The wire protocol stays `0.9`, the computer protocol stays `1` and the frame header stays `ADFRM001` version 1. Existing .NET 10 and Python clients use the same public calls. Readers with strict schemas should allow the added status fields. Clients that pin a build number must accept 0.9.1. Refresh vendored copies separately.
3. `host.capabilities.fullSession.installed` reports the viewer entry point. It cannot predict Windows login support. `automation` is false. For RDP the new fields and `viewer.benchmark` are documented in [Host interfaces](interfaces.md). GPU preview affects the viewer only. The Worker frame stream retains its separate 120 FPS ceiling. A comparison temporarily covers the child desktop and requires idle automation.
4. Keep custom Workers paired with their matching builds. Port any private operations to the consuming application before switching. A .NET 8 project can call the CLI bridge, or retarget to .NET 10 to use the SDK. See [Client examples](client-quickstart.md).

Normal RDP launch keeps using `%LOCALAPPDATA%\AlongDesk`. Full data stays under its own folder. Keep `Private` local and preserve it separately for future upgrades. Avoid copying logs, run directories or credentials into a release. For rollback, finish any Full session in its menu, close the new Host and put the previous complete directory back at its original path.
