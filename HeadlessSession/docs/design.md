# Full session design and evidence

**English** · [简体中文](design.zh-CN.md) · [Usage](../README.md)

## Responsibilities

Host calls `FullHost.dll` through `RunDesktopInDirectory`. The restricted `%ProgramData%\AlongDesk\FullRuns\Full-<guid>` holds native files, the Worker path and `broker.json`. The temporary Broker starts `alongdesk-worker.exe --full-seat` as administrator on the child session's default desktop. Seat can launch AlongDesk helpers in that session with the same privileges if Task Scheduler fails to start them. The handshake binds pipe PIDs, session ID and logon time. Seat handles display, mixing, manual input and acknowledged Worker batches with separate held-key states. Preview uses a separate Worker channel.

Host and Worker load `WinPcmFork.dll` from `HeadlessSession/out/Audio`. AlongDesk also stages that DLL, `WinPcmForkSetup.exe` and `WinPcmForkEffect.dll` beside the Broker in the protected run directory. The Broker owns the Session 0 receiver. The Host polls `WPF_GetStatus` once per second after attachment, even when mixer levels stay constant. `session.status.fullAudioRebindRequired` reflects the current binding. The Host checks sign-out and WTS stations before passing approved dependents to WinPcmFork recovery.

`--route full` and `--full` select Full without saving the route. `--route rdp` selects RDP. An existing Host shows its window. Sign out the current desktop before switching (`session_route_busy`). `session.disconnect` keeps Full signed in. A subsequent `session.connect` reattaches. `viewer.hide`, `viewer.show`, PiP, ghost and crop only change the viewer. `session.logoff` closes all applications. During Full operation `host.quit` returns `full_session_active`. If sign-out cannot be verified, check Windows sessions before retrying (`full_logoff_unconfirmed`).

Use `settings.set` to save `sessionRoute` (`rdp` or `full`), `fullRefreshHz` (common preset or custom positive `Hz`, default `144`), `fullCaptureMode` (`auto`, `dxgi`, `dxgiSync`, `wgc`), `fullAudioMode` (`relay` or `native`), `fullKeepAudio` (false) and `fullRecoverAudioOnExit` (true). Auto tries DXGI then WGC. Full applies `desktopWidth`, `desktopHeight` and `fullRefreshHz` on the next login and requests an immediate switch when saved on a ready desktop. For a runtime request use `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`. Omit `live` to defer it until the next connection. Windows can retain the active mode until a fresh login (`display.modeMatched: false`). `session.status.fullDisplay` reports actual `width`, `height`, `refreshHz`, `originX`, `originY` and `orientation`. The last exit measurement is in `fullAudioStatus`.

## Credential and test isolation

Full requires a Windows password (`full_password_required` for blank accounts). Both routes use `%LOCALAPPDATA%\AlongDesk\session-credential.dat`. If absent, Host imports a usable `HeadlessSession\Private\<SID>.dat` with current-user DPAPI and removes the migrated copy. New Full passwords are saved after the authenticated Seat handshake when requested.

Run `dotnet build AlongDesk.sln -c Release`, `dotnet run --project tests/Smoke -c Release` and `pwsh -File tests/Check-Diagnostics.ps1` from the repository root. `HeadlessSession\build.cmd` builds the native payload. `alongdesk-worker.exe --check-full-support` checks console eligibility and exports without starting a login. Live display, input, audio and sign-out require separate validation.

## Evidence and future checks

The private broker record can include `stage`, `hResult` and `seatExitCode`. Exit 130 distinguishes `comInitialize`, `audioDescriptor` and `audioReceiver`. Cleanup failures preserve earlier Seat evidence. For exit 32, only Win32 1326 rejects saved credentials. Codes 1315 and 1327 indicate an invalid account name and an account restriction respectively. The Host never silently changes `DevicePasswordLessBuildVersion`. Use the confirmed [sign-in repair](../../docs/diagnostics.md) and its dedicated restore action.

All measurements come from historical Station notes. No run data was copied. Sessions 91 and 92 covered independent focus, keys and drags. Feedback from session 122 informed the viewer redesign. Main desktop audio loss recurred after login 105. A [separate live trace](testing.md#live-audio-evidence) confirmed that Windows selected Full for primary audio at logon. The manager controls [cross-session audio routing](audio-relay.md). The broker prepares the Session 0 receiver and writes the validated new login to protected `full.id`. The seat reports level and mute on the existing pipe. The manager binds the update to the verified login. After confirmed sign-out the manager stops routing, [checks native playback](../README.md#main-desktop-audio) and restarts Windows Audio and active dependents only if still silent.

The prototype counted distinct frame markers on the main display. At 144 Hz, an ordinary pattern comparison measured 138.52 / 143.64 FPS and median image latency of 5.75 / 8.02 ms for DXGI / WGC respectively. DXGI reached 120.00 / 143.73 FPS at 120 / 144 Hz with the pattern actively waiting for DWM composition each frame. Submission timing and load varied. These results do not establish performance in ordinary apps.

The integrated release passed the offline checks. The following live checks remain.

1. Build, privilege handling, missing exports, failed creation, single login, restoration and normal user process startup.
2. All capture choices, device loss, first-frame timeout, static content, refresh readback and adapter mismatches. Check that explicit modes stay fixed.
3. Check view only, hide and restore. Keep key and drag release simulations offline. Real takeover needs separate arrangements. Check the same session and application process IDs across detachment, release of both textures and reattachment with a different engine.
4. Cancel and confirm sign-out, service exit and broken-pipe cleanup. Real application frame rates, elevated windows, relative mouse input, exclusive games and long runs still need validation.

During login, the protected run directory contains `broker.log` and `broker.json`. Host reports the result through the `session.full_exit` event before cleaning up the run.
