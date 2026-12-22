# Full desktop audio

**English** · [简体中文](audio-relay.zh-CN.md) · [Full guide](../README.md) · [Device tests](testing.md#system-sfx-trial)

## Controls in Windows

Connect with `AlongDesk.exe --full`. Open **Settings → System → Sound → Volume mixer** on the desktop you want to adjust. Each desktop has an AlongDesk control and retains its application controls.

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

The route uses one shared render endpoint, with 1,024 route entries by default. The effect negotiates floating-point formats. Relay requires a matching engine, sample rate and channel layout, with mono expansion supported. RAW and exclusive paths bypass this effect. Protected playback, hardware offload and switching devices while connected are unverified. Event correlation depends on the Windows build.

When Full is muted, the effect silences newly opened, unidentified streams until assignment or 100 ms after effect initialization, whichever comes first. This discards samples and can clip the beginning of an unidentified stream on the same device. Existing streams continue without a new queue. Late or missing matches, including streams created before attachment, can still be audible. See [the two-login measurements](testing.md#system-sfx-trial).

## Installation and cleanup

First setup and updates briefly interrupt Windows Audio and restore active dependent services. AlongDesk replaces its previous effect on the default speaker, preserving the original chain. The installed effect passes audio through when idle. The controller, Session 0 receiver and effect must be from the same build. The installer stores the endpoint record and control table in `%ProgramFiles%\WindowsSessionAudio`. The table contains identities, levels and liveness data. Do not start another router alongside this one.

After confirmed Full sign-out, the manager stops routing, checks native playback and restarts Windows Audio with its previously active dependents only if still silent. Some applications need to reopen the device after a restart. See `host.log` for assignments, counts when levels change and recovery results, `broker.log` for receiver startup and sign-out, and `logs\seat.log` for Full mixer errors.

On the next routed Full connection, AlongDesk moves its effect to the current default output, preserving third-party effects. A matching installation skips the service restart. Installation, migration, reset and removal briefly interrupt playback and recording. Close Full before using Settings or the elevated local CLI to reset or remove the plugin.

`InstallDesktopAudio.ps1` uses the packaged or locally built `alongdeskctl.exe` from 64-bit PowerShell 7 or Windows PowerShell 5.1. Use `-Uninstall` to remove it and launch Full with `-NativeMainAudio` to skip installation. The v2 `endpoint.json` retains v1 endpoint and original single-effect fields.

## Optional single-file launcher

For the separate single-file route, use `-NativeMainAudio` and open `HeadlessSession\Play Audio.cmd` **before signing in to Full**. Pick a file, drag it to that launcher, or run this command in a normal user shell.

```powershell
powershell.exe -NoProfile -File .\HeadlessSession\Audio\Play.ps1 -Media "E:\Music\example.flac"
```

Use a 64-bit Windows FFplay build with LADSPA support on PATH. FFplay is external. Specify its full executable path with `-FFplay` and an unused log path with `-Log`. Default logging uses `AlongDesk-Render-<random id>.log` in the temporary directory with a separate `.err` suffix for errors. Start as a standard user. Windows prompts for elevation to create a temporary playback task. Wait until playback starts before signing in. On completion the launcher unregisters the task and removes its staged executable.
