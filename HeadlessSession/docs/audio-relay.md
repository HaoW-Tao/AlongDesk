# Full desktop audio

**English** · [简体中文](audio-relay.zh-CN.md) · [Full guide](../README.md) · [Device tests](testing.md#system-sfx-trial)

## Controls in Windows

Connect with `AlongDesk.exe --full --connect`. Open **Settings → System → Sound → Volume mixer** on the desktop you want to adjust. Each desktop has an AlongDesk control and retains its application controls.

| Windows mixer entry | What it controls | Initial setting |
| --- | --- | --- |
| **AlongDesk · 主桌面** on the console | Console audio relayed to Session 0 | On, 100% |
| **AlongDesk · Full** in Full | All matched Full streams, including system sounds | Muted, 100% when unmuted |
| An application or System Sounds | That audio session on this desktop | Existing Windows setting |
| Taskbar speaker volume and mute | Physical output for both desktops | Unchanged |

To hear a game next to console music, unmute **AlongDesk · Full** inside Full. Its own slider and the game's slider both apply. To hear just Full, mute **AlongDesk · 主桌面** on the console. Windows may group controls by application or use the program name. These controls exist only during the connection. Hiding or detaching the viewer keeps them active.

### Launch switches

- `HeadlessSession\Open.ps1 -KeepFullAudio` starts Full unmuted. Individual mutes remain in force.
- `-NativeMainAudio` skips installation, routing and desktop controls. In this fallback mode only, Full initially mutes each identifiable single-process app session once, unless `-KeepFullAudio` is set. Unmute individual apps directly. Windows may silence the console.
- `-SkipAudioCheck` skips [automatic recovery](../README.md#main-desktop-audio) after confirmed sign-out.

## Audio path

```text
Console application → stream effect → app gain and mute × console control
                                     ↓
                       Session 0 render stream ───────────────┐
Full application → stream effect × Full control → app mixer ──┴→ speaker master → device
```

The manager starts the router and opens a local mixer entry. The temporary broker starts the Session 0 receiver on the same endpoint and verifies it before login. It publishes the new login ID before display setup. The manager attaches that login muted by default. The seat reads its own mixer entry and sends changes on the authenticated viewer pipe. The manager chooses the target from the verified login. Each control is sampled about every 30 ms. This interval does not buffer audio.

AudioSrv events associate each stream with its process, Windows login and audio session instance. The manager reissues current mixer levels to discover existing streams. Shared audio sessions can own multiple streams. The stream effect (SFX) relays samples inside the audio engine before Windows applies the console policy gain. Full stays on its normal playback path with an additional desktop gain. PCM is neither saved nor sent over the pipe.

### Coverage

WinPcmFork routes up to 1,024 streams on a shared render endpoint. The effect negotiates floating-point formats. Relay requires the same audio engine and sample rate. Mono and stereo can map to the front pair of the receiver. RAW and exclusive paths bypass the effect. Protected playback and hardware offload remain unverified. Event correlation depends on the Windows build.

When Full is muted, the effect silences newly opened, unidentified streams until assignment or 100 ms after effect initialization, whichever comes first. This discards samples and can clip the beginning of an unidentified stream on the same device. Existing streams continue without a new queue. Late or missing matches, including streams created before attachment, can still be audible. See [the two-login measurements](testing.md#system-sfx-trial).

## Installation and cleanup

`session.status.fullAudioRouter` caches `receiverReady`, `apoConnected`, `rebindRequired` and `muted`. A muted start is expected. If headphones change, save work and sign out before starting a fresh relay login. Use `audioPlugin.status` to check `attached`, `registered`, `hashesMatch` and `enhancementsEnabled`. An approved `audioPlugin.reset` or `audioPlugin.uninstall` accepts `verify:true` and returns `installed`, `verified` and `verification`. Playback and recording may pause. For one login, `session.connect` accepts `{"route":"full","fullAudioMode":"native"}`. This skips independent mixing. See [diagnostics](../../docs/diagnostics.md).

The Host, Worker and Session 0 broker use the same `WinPcmFork.dll` build. `WinPcmForkSetup.exe` manages `WinPcmForkEffect.dll`, registration and `state.json` under `%ProgramFiles%\WinPcmFork`. Control data lives in shared memory. The effect passes audio through when idle. Run one router at a time.

1. Check `alongdeskctl.exe audioPlugin.status`. Finding either WindowsSessionAudio or AlongDeskAudio sets `legacyInstalled:true`, `legacy:true` and `ready:false`.
2. A new routed Full login or approved `audioPlugin.reset` removes the old CLSIDs from the render effects, restores recorded single effects where possible and removes the old registrations and owned files. WinPcmFork then installs or migrates to the default device. Unchanged components and effects skip the restart. Installation and migration can briefly interrupt playback and recording.
3. During routing, `session.status.fullAudioRebindRequired:true` means the default output changed. Sign out when safe and start a new routed login to move the plugin. Disconnecting keeps the old binding.
4. For removal, sign out of Full and run `audioPlugin.uninstall` with administrator privileges and `confirm:true`. This also cleans up legacy installations. Use `fullAudioMode:"native"` to skip installation on subsequent logins.

If Windows still holds a legacy file open after setup, AlongDesk renames it and schedules that unique backup for deletion at the next Windows restart. It never forces a reboot.

The 64-bit `InstallDesktopAudio.ps1` wrapper uses the local CLI. `-StageDevice` saves the device ID from `status --json`. `-Uninstall` removes the plugin. The legacy `-Capacity` option is accepted for compatibility. This build has a fixed capacity.

After routing stops the Host [checks console output](../README.md#main-desktop-audio). Recovery requires confirmed sign-out, no remaining Full station, persistent silence and enabled recovery. Read `session.status.fullAudioStatus` for the outcome.

## Optional single-file launcher

For the separate single-file route, use `-NativeMainAudio` and open `HeadlessSession\Play Audio.cmd` **before signing in to Full**. Pick a file, drag it to that launcher, or run this command in a normal user shell.

```powershell
pwsh -NoProfile -File .\HeadlessSession\Audio\Play.ps1 -Media "E:\Music\example.flac"
```

Use a 64-bit Windows FFplay build with LADSPA support on PATH. FFplay is external. Specify its full executable path with `-FFplay` and an unused log path with `-Log`. Default logging uses `AlongDesk-Render-<random id>.log` in the temporary directory with a separate `.err` suffix for errors. Start as a standard user. Windows prompts for elevation to create a temporary playback task. Wait until playback starts before signing in. On completion the launcher unregisters the task and removes its staged executable.
