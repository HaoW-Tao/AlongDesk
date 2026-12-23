# AlongDesk · Full Headless Session

**English** · [简体中文](README.zh-CN.md) · [Design and evidence](docs/design.md) · [Agent guide](SKILL.md#english)

`AlongDesk.exe --full` selects [Full](../HeadlessSession/README.md) in the same bilingual Host. Add `--connect` to sign in. The default route is `rdp`. Full shares the Windows password store, supports manual input and uses GPU preview. Both routes support Worker automation, MCP and Computer Use. Full login can interrupt console audio.

`--route full` and `--full` select Full without saving the route. `--route rdp` selects RDP. An existing Host shows its window. Sign out the current desktop before switching (`session_route_busy`). `session.disconnect` keeps Full signed in. A subsequent `session.connect` reattaches. `viewer.hide`, `viewer.show`, PiP, ghost and crop only change the viewer. `session.logoff` closes all applications. During Full operation `host.quit` returns `full_session_active`. If sign-out cannot be verified, check Windows sessions before retrying (`full_logoff_unconfirmed`).

Use `settings.set` to save `sessionRoute` (`rdp` or `full`), `fullRefreshHz` (60, 120, 144, 240 or 333, default 144), `fullCaptureMode` (`auto`, `dxgi`, `dxgiSync`, `wgc`), `fullAudioMode` (`relay` or `native`), `fullKeepAudio` (false) and `fullRecoverAudioOnExit` (true). Auto tries DXGI then WGC. Full applies `desktopWidth`, `desktopHeight` and `fullRefreshHz` when saved on a ready desktop or on the next login. For a runtime change use `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`. Omit `live` to defer it until the next connection. Windows can retain a different mode. `session.status.fullDisplay` reports actual `width`, `height`, `refreshHz`, `originX`, `originY` and `orientation`. The last exit measurement is in `fullAudioStatus`.

Full requires a Windows password (`full_password_required` for blank accounts). Both routes use `%LOCALAPPDATA%\AlongDesk\session-credential.dat`. If absent, Host imports a usable `HeadlessSession\Private\<SID>.dat` with current-user DPAPI and removes the migrated copy. New Full passwords are saved after the authenticated Seat handshake when requested.

## Main desktop audio

Full [relays compatible shared playback](docs/audio-relay.md) from existing and new console apps. In the Windows volume mixer on each desktop, use **AlongDesk · 主桌面** or **AlongDesk · Full** for that desktop and the usual app entries for individual levels. Full starts muted as a group. The speaker master is shared. Setup and updates briefly restart Windows Audio. Use `Open.ps1 -KeepFullAudio` to start Full unmuted or `-NativeMainAudio` to skip routing.

On the next routed Full connection, AlongDesk moves its effect to the current default output, preserving third-party effects. A matching installation skips the service restart. Installation, migration, reset and removal briefly interrupt playback and recording. Close Full before using Settings or the elevated local CLI to reset or remove the plugin.

After confirmed sign-out only, persistent silence can trigger recovery of Windows Audio and active dependents. Unconfirmed sign-out, disabling recovery or passing `-SkipAudioCheck` allows measurement only.

The standalone helper below emits one JSON line. `check` works without elevation. `repair` requires elevation and explicit restart approval. It checks the signal again and needs a separate authorization for each running dependent service. Use the second command only if `dependents` includes `LightingService` and its restart was approved. Omit `--allow-dependent` when there are no running dependents.

```powershell
.\out\ConsoleAudio.exe check
.\out\ConsoleAudio.exe repair --allow-dependent LightingService
```

| Exit | `status` | Meaning |
| --- | --- | --- |
| 0 | `output` | Default device has a signal. Other apps may contribute. Confirm the physical speakers separately |
| 1 | `silent` | Two measurements with a probe signal and output rounding to zero at eight decimal places |
| 2 / 3 | `muted` / `unknown` | Muted, volume zero or inconclusive. Restart skipped |
| 4 | `approvalRequired` | Running dependents lack approval. No service stopped |
| 6 | `deferred` | `repair` detected silence with Full present. No service stopped. Recheck after sign-out |
| 5 / 64 | `error` / no output | Operation failed or arguments invalid |

`headlessSessionId` gives the detected headless session ID or 0 if none was detected. The CLI does not schedule background retries.

Restarting Windows Audio briefly interrupts system playback and recording. Some apps may need reopening and ASUS lights may come back on. The helper stops only approved running dependents and attempts to restore them in reverse order. Verify `status`, `appPeak`, `outputPeak`, `restarted` and `restoreFailed`. Check any unresolved services in Windows Services. Recovery after sign-out cannot prevent recurrence at the next login.

## Launchers and build

`Open Desktop.cmd` selects Full, `Connect Directly.cmd` requests login and `View Only Test.cmd` selects view-only with startup suppression. `Open.ps1 -Capture WGC -Hz 120 -ViewOnly` overrides preferences. `Play Audio.cmd` remains independent.

Run `dotnet build AlongDesk.sln -c Release`, `dotnet run --project tests/Smoke -c Release` and `pwsh -File tests/Check-Diagnostics.ps1` from the repository root. `HeadlessSession\build.cmd` builds the native payload. `alongdesk-worker.exe --check-full-support` checks console eligibility and exports without starting a login. Live display, input, audio and sign-out require separate validation.
