# AlongDesk · Full Headless Session

**English** · [简体中文](README.zh-CN.md) · [Design and evidence](docs/design.md) · [Agent guide](SKILL.md)

`AlongDesk.exe --full` selects [Full](../docs/session-routes.md) in the same bilingual Host. Add `--connect` to sign in. The default route is `rdp`. Full uses the shared DPAPI credential, supports manual input and uses GPU preview. Both routes support Worker automation, MCP and Computer Use. Full login can interrupt console audio.

`--route full` and `--full` select Full without saving the route. `--route rdp` selects RDP. An existing Host shows its window. Sign out the current desktop before switching (`session_route_busy`). `session.disconnect` keeps Full signed in. A subsequent `session.connect` reattaches. `viewer.hide`, `viewer.show`, PiP, ghost and crop only change the viewer. `session.logoff` closes all applications. During Full operation `host.quit` returns `full_session_active`. If sign-out cannot be verified, check Windows sessions before retrying (`full_logoff_unconfirmed`).

Use `settings.set` to save `sessionRoute` (`rdp` or `full`), `fullRefreshHz` (common preset or custom positive `Hz`, default `144`), `fullCaptureMode` (`auto`, `dxgi`, `dxgiSync`, `wgc`), `fullAudioMode` (`relay` or `native`), `fullKeepAudio` (false) and `fullRecoverAudioOnExit` (true). Auto tries DXGI then WGC. Full applies `desktopWidth`, `desktopHeight` and `fullRefreshHz` on the next login and requests an immediate switch when saved on a ready desktop. For a runtime request use `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`. Omit `live` to defer it until the next connection. Windows can retain the active mode until a fresh login (`display.modeMatched: false`). `session.status.fullDisplay` reports actual `width`, `height`, `refreshHz`, `originX`, `originY` and `orientation`. The last exit measurement is in `fullAudioStatus`.

Full requires a Windows password (`full_password_required` for blank accounts). Both routes use `%LOCALAPPDATA%\AlongDesk\session-credential.dat`. If absent, Host imports a usable `HeadlessSession\Private\<SID>.dat` with current-user DPAPI and removes the migrated copy. New Full passwords are saved after the authenticated Seat handshake when requested.

## Main desktop audio

Full [relays compatible shared playback](docs/audio-relay.md) from existing and new console apps. In the Windows volume mixer on each desktop, use **AlongDesk · 主桌面** or **AlongDesk · Full** for that desktop and the usual app entries for individual levels. Full starts muted as a group. The speaker master is shared. Setup and updates briefly restart Windows Audio. Use `Open.ps1 -KeepFullAudio` to start Full unmuted or `-NativeMainAudio` to skip routing.

`audioPlugin.status` reports `legacyInstalled:true` until the old effect is removed. The next routed login or approved reset cleans up the old plugin and installs WinPcmFork on the default output. An approved uninstall cleans up both generations. A matching setup skips the service restart. If `session.status.fullAudioRebindRequired` becomes true, sign out when safe. A new routed login follows the changed output. Reattaching keeps the current route.

After confirmed sign-out only, persistent silence can trigger recovery of Windows Audio and active dependents. Unconfirmed sign-out, disabling recovery or passing `-SkipAudioCheck` allows measurement only.

For a manual test, use `probe` from the console. It plays a quiet tone and returns one JSON line. **Only use `recover` after verifying that all Full sessions have signed out.** The standalone WinPcmFork tool cannot check Full sessions. Recovery requires elevation and permission to restart audio. Repeat `--allow-dependent` for each approved name from `dependents`. The example assumes `LightingService` is the sole active dependent and approved. When there are none, omit the option.

```powershell
.\out\Audio\WinPcmForkSetup.exe probe --json
.\out\Audio\WinPcmForkSetup.exe recover --allow-dependent LightingService --json
```

| Exit | `status` | Meaning |
| --- | --- | --- |
| 0 | `output` | Default device has a signal. Other apps may contribute. Confirm the physical speakers separately |
| 1 | `silent` | Two measurements with a probe signal and output rounding to zero at eight decimal places |
| 2 / 3 | `muted` / `unknown` | Muted, volume zero or inconclusive. Restart skipped |
| 4 | `approvalRequired` | Running dependents lack approval. No service stopped |
| 5 | `error` | Check `error` for the failed operation or service |

The Host checks the Broker result and enumerates Windows stations immediately before recovery. If the old login remains, another headless station is present or enumeration fails, the Host reports `fullAudioStatus:"deferred"`. It never schedules a retry.

A restart interrupts playback and recording. Some apps may need reopening. WinPcmFork attempts to restore approved services in reverse order. Review `status`, `appPeak`, `outputPeak`, `endpoint`, `restarted` and `approvalRequired`. Check any failures in Windows Services.

## Launchers and build

`Open Desktop.cmd` selects Full, `Connect Directly.cmd` requests login and `View Only Test.cmd` selects view-only with startup suppression. `Open.ps1 -Capture WGC -Hz 120 -ViewOnly` overrides preferences. `Play Audio.cmd` remains independent.

Initialize `third_party/WinPcmFork` with `git submodule update --init --recursive`. Run `HeadlessSession\build.cmd --native-only` from the repository root with CMake 3.21+ and Visual Studio x64 tools. See [offline checks](docs/testing.md#offline-checks) and the [release guide](../docs/release.md).
