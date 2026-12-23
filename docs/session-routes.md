# Session routes and upgrades

**English** · [简体中文](session-routes.zh-CN.md) · [Home](../README.md) · [Host API](interfaces.md)

## Choosing a desktop

`host.start`, `session.connect` and `computer.open` accept `"route":"rdp"` or `"route":"full"`. Omit it to keep the effective Host route (factory default `rdp`). Check `sessionRoute` in `session.status` or `computer.status`. If you get `session_route_busy`, leave the existing login intact. Ask the owner before signing out. With startup suppression enabled, Host restores unchanged startup approvals 90 seconds after RDP becomes ready or 45 seconds after Full becomes ready. Failure and sign-out trigger early recovery. The shared journal also reads legacy Full records.

`AlongDesk.exe --full` selects [Full](../HeadlessSession/README.md) in the same bilingual Host. Add `--connect` to sign in. The default route is `rdp`. Full shares the Windows password store, supports manual input and uses GPU preview. Both routes support Worker automation, MCP and Computer Use. Full login can interrupt console audio.

`--route full` and `--full` select Full without saving the route. `--route rdp` selects RDP. An existing Host shows its window. Sign out the current desktop before switching (`session_route_busy`). `session.disconnect` keeps Full signed in. A subsequent `session.connect` reattaches. `viewer.hide`, `viewer.show`, PiP, ghost and crop only change the viewer. `session.logoff` closes all applications. During Full operation `host.quit` returns `full_session_active`. If sign-out cannot be verified, check Windows sessions before retrying (`full_logoff_unconfirmed`).

Use `settings.set` to save `sessionRoute` (`rdp` or `full`), `fullRefreshHz` (60, 120, 144, 240 or 333, default 144), `fullCaptureMode` (`auto`, `dxgi`, `dxgiSync`, `wgc`), `fullAudioMode` (`relay` or `native`), `fullKeepAudio` (false) and `fullRecoverAudioOnExit` (true). Auto tries DXGI then WGC. Full applies `desktopWidth`, `desktopHeight` and `fullRefreshHz` when saved on a ready desktop or on the next login. For a runtime change use `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`. Omit `live` to defer it until the next connection. Windows can retain a different mode. `session.status.fullDisplay` reports actual `width`, `height`, `refreshHz`, `originX`, `originY` and `orientation`. The last exit measurement is in `fullAudioStatus`.

Full requires a Windows password (`full_password_required` for blank accounts). Both routes use `%LOCALAPPDATA%\AlongDesk\session-credential.dat`. If absent, Host imports a usable `HeadlessSession\Private\<SID>.dat` with current-user DPAPI and removes the migrated copy. New Full passwords are saved after the authenticated Seat handshake when requested.

**Full login can interrupt main desktop audio even after sign-out.** It uses experimental Windows exports, elevation, a temporary service and temporary display settings. Avoid overlapping logins while either route suppresses shared startup items. Both desktops share the user profile. Save work before ending a session. See the [Full guide](../HeadlessSession/README.md) for controls and recovery.

Run `HeadlessSession\out\ConsoleAudio.exe check` to measure output without signing in. After confirmed Full sign-out the viewer stops the relay and [checks and restores playback](../HeadlessSession/README.md#main-desktop-audio) automatically. Persistent silence triggers a Windows Audio restart and restoration of active dependents, briefly interrupting playback and recording. Use `-SkipAudioCheck` to opt out. Hiding and detaching keep Full alive. RDP audio is unchanged.

Full [relays compatible shared playback](../HeadlessSession/docs/audio-relay.md) from existing and new console apps. In the Windows volume mixer on each desktop, use **AlongDesk · 主桌面** or **AlongDesk · Full** for that desktop and the usual app entries for individual levels. Full starts muted as a group. The speaker master is shared. Setup and updates briefly restart Windows Audio. Use `Open.ps1 -KeepFullAudio` to start Full unmuted or `-NativeMainAudio` to skip routing.


## Upgrading from 0.9.0

1. Finish automation, close the previous Host and replace the complete extracted directory. Keep the same location for existing paths. A running Host can still own the shared pipe. Verify `host.capabilities.hostVersion` and `session.status.sessionRoute` before starting work.
2. Keep the CLI, Host, Worker and MCP from the same release. The wire protocol stays `0.9`, the computer protocol stays `1` and the frame header stays `ADFRM001` version 1. Existing .NET 10 and Python clients use the same public calls. Readers with strict schemas should allow the added status fields. Clients that pin a build number must accept 0.9.1. Refresh vendored copies separately.
3. `host.capabilities.fullSession.installed` checks the native payload and Worker. It cannot predict Windows login support. `automation` is true. For RDP the new fields and `viewer.benchmark` are documented in [Host interfaces](interfaces.md). GPU preview affects the viewer only. The Worker frame stream retains its separate 120 FPS ceiling. A comparison temporarily covers the child desktop and requires idle automation.

4. Keep custom Workers paired with their matching builds. Port any private operations to the consuming application before switching. A .NET 8 project can call the CLI bridge, or retarget to .NET 10 to use the SDK. See [Client examples](client-quickstart.md).
