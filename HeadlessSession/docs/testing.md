# Test scope

**English** · [简体中文](testing.zh-CN.md) · [Home](../README.md) · [Design](design.md)

Use **`-TestMode`** for every authorized live test. It locks login startup suppression and view only, including the tray menu. Login still uses a temporary service, display defaults and startup changes, and can disrupt main desktop audio. Live work requires separate scheduling.

## Main audio

`build.cmd` also runs `tests\AudioPolicy.cpp` with synthetic peaks, device switches, dependency changes and failed service stops. The managed checks cover `-SkipAudioCheck`, JSON parsing and refusal to repeat a restart. These cases do not play a tone or touch services.

For a [real output check](../README.md#main-desktop-audio), run `out\ConsoleAudio.exe check` before connecting, during the session and after exit. Compare the endpoint, mute state, volume, app and output peaks. After recovery, confirm the status of every affected service and rerun the check. Check actual playback and lighting separately. A successful process exit alone cannot verify physical sound.

## Live audio evidence

One Full login on Windows 11 build 26200 on 2026-12-21. The Station test used the same V1 Full parameters and console parent as the integrated `EXPERIMENTAL_WTSCreateHeadlessSession` call. Only a meter ran in the new session. There was no capture, viewer or keyboard/mouse interaction. Alternating quiet tones shared one endpoint. The trace recorded Windows Audio policy events and peaks, with no audio recording and zero ETW events lost.

| Local time | Observation |
| --- | --- |
| 22:22:11.303 | Session 2 logged on. The console remained session 1 |
| 22:22:11.306 | `PrimaryConsoleAudioSessionSwitched` changed 1 to 2, about 98 ms before the create call returned |
| 22:22:11.322 | The console probe's `flPBMPolicyGain` and `policyVolume` dropped from 1 to 0 with `muteStream=False`. Its stream peaked at 0.00128 with no effective output. Full peaked at 0.00256 with 0.0025616 at the endpoint |
| 22:23:05.102 | With the Full tone paused, Windows Audio restarted, chose 1 and switched to 2 again about 2.9 ms later |
| 22:23:26.832 | Session 2 logged off and disconnected. No switch back to 1 occurred. The post-exit probe still found silence |
| 22:23:43.677 | Restarting Windows Audio after sign-out selected 1. Policy gain returned to 1 and stream and output both peaked at 0.00128 |

The default endpoint and 39% volume stayed unchanged. Audio and its lighting dependent returned to running. These observations cover this PC and post-exit recovery. Other Windows builds, physical audibility and the complete integrated interaction remain unverified. The earlier probe once reported output with a residual peak displayed as `0.00000000`. The meter now uses the nonzero rounding boundary of its eight-decimal output and still requires two silent checks.

### Concurrent playback and isolation

Three further Full logins on Windows 11 Pro 25H2 build 26200.9711 on December 21–22, 2026 reproduced the switch with the physical console still attached to session 1. The lab used the stock Full V1 call, without the viewer or input automation. All three traces reported zero lost events. Times below use the same performance counter, with the audio switch at zero.

| Full session | Logon notification | First zero policy gain on the main probe | Create returned | Full probe started |
| --- | ---: | ---: | ---: | ---: |
| 3 | −3.023 ms | +0.585 ms | +102.848 ms | +1,967 ms |
| 4 | −5.598 ms | +1.026 ms | +97.910 ms | +1,961 ms |
| 5 | −4.883 ms | +0.986 ms | +115.248 ms | +2,242 ms |

The console kept producing 510 Hz and 870 Hz markers in ordinary and RAW shared streams. Neither appeared in its endpoint loopback in any of 259 stable samples, taken from 650 ms after the switch until 200 ms before the stop request. The detection threshold was 0.0001 against a reference amplitude of 0.00075. In runs 2 and 3, a separate [session 0 loopback](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) lost both markers while retaining its own 1730 Hz control. It also detected Full at 1290 Hz when playing. No audio was saved.

Run 2 reproduced the loss on four outputs across Microsoft USB Audio, Realtek and NVIDIA. Run 3 showed [AudioStateMonitor](https://learn.microsoft.com/en-us/uwp/api/windows.media.audio.audiostatemonitor.soundlevel) reporting `Muted` on the console, including a newly opened media stream, and `Full` in the second session. Restoring the test stream's volume, unmuting it and opting out of ducking did not clear the [system policy gain](https://learn.microsoft.com/en-us/windows/win32/coreaudio/session-volume-controls). A nonzero device peak can come from a different session. Do not use `ConsoleAudio.exe check` alone to certify uninterrupted playback.

On this build the [Full creation parameters](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/ns-wtsapi32-experimental_headless_session_params) offer no way to keep local audio ownership on the physical console. Viewer-side action after creation is too late for uninterrupted audio. All three runs still needed Windows Audio recovery **after** sign-out. An isolation fix must preserve the original streams through login, simultaneous playback and exit without a service restart. These tests cover shared playback only.

### System SFX trial

December 22, 2026, Windows 11 build 26200.9711, EDIFIER Halo Soundbar at 48 kHz stereo. The lab login harness created real Full sessions using the mainline setup, routing, Session 0 receiver, Full mute and recovery code. The observer measured tones digitally at the Session 0 device loopback without retaining samples. The viewer UI and acoustic speaker latency were outside this test.

- Session 27 covered existing and newly started console clients, per-app mute and gain on both desktops and post-login recovery.
- In session 28 unmodified FFplay worked. Windows SoundPlayer appeared in the mixer but a 44.1 kHz mono WAV was absent at the endpoint. The effect had rejected the format pair. Requesting the compatible peer format allowed all six mono and stereo WAV cases at 22.05, 44.1 and 48 kHz to negotiate successfully.
- In session 29 an existing console probe and unmodified FFplay played at 510 and 2570 Hz. A second probe and Windows SoundPlayer started after login at 2150 and 1730 Hz. Full's 1290 Hz tone was initially muted. All five appeared at the endpoint after unmuting Full. The 870 Hz RAW control disappeared during Full.
- Changing each app's Windows scalar from 1 to 0.5 cut its measured peak from about 0.000750 to 0.000375. Muting the console probe left Full at 0.000750. Muting Full again left the console probe at 0.000750. The speaker master stayed at 42%.
- After confirmed sign-out the relay stopped and the native probe measured zero output. Automatic recovery restarted Windows Audio and restored LightingService. Stream and output peaks both reached 0.001280. A client holding the old endpoint received `0x88890004` and needed to reopen the device.

### Desktop mixer controls

In sessions 36 and 37, the lab sign-in program launched the mainline seat, authenticated pipe, both Windows mixer controls and automatic recovery. The service used the same receiver library. Mixer changes went through Core Audio. The viewer UI and physical speakers were not measured. At one point the router assigned eight console and six Full streams including control entries, with zero pending, overflow or lost events.

In session 36 newly started Full streams briefly passed audio before assignment. In session 37 the effect silenced newly opened unidentified streams during initial matching. In the first four seconds the highest of the five Full markers was 3.3 millionths, compared with 195.3 in the first window of session 36. This test cannot rule out shorter leaks or slow assignment on other systems.

| Session 37, linear amplitudes in millionths | Console 510 Hz | New console 2570 Hz | Full 1290 Hz | Full app 3910 Hz | Full system 4730 Hz |
| --- | ---: | ---: | ---: | ---: | ---: |
| Full muted, 0.64 s | 750 | 750 | 1.5 | 0.1 | 0.2 |
| Both on, 4.64 s | 750 | 750 | 750.2 | 749.9 | 749.8 |
| Full and 3910 Hz app both at 0.5, 8.65 s | 750 | 750 | 375 | 187.4 | 374.8 |
| Console muted, 9.65 s | 0 | 0.1 | 375.2 | 187.5 | 375 |
| Both muted, 10.64 s | 0 | 0 | 0 | 0 | 0 |
| Console at 0.5, Full at 1, 13.65 s | 375.1 | 375 | 750.3 | 374.9 | 749.8 |

Two original FFplay processes and two console streams sharing a mixer session also followed the corresponding desktop controls. The RAW control disappeared during Full. After confirmed sign-out, native output was silent. Detection and recovery took 4.38 seconds from the broker result, including the Windows Audio restart. LightingService resumed, both probe peaks were 0.00128 and the speaker level remained 42%.

[Deployment, switches and limits](audio-relay.md)

## Offline checks

From the source directory in an x64 VS developer prompt run the following commands.

```bat
dotnet run --project tests\Checks.csproj -c Release
cl /nologo /std:c++20 /Zs tests\CapturePolicy.cpp
```

- Managed checks (`tests/Checks.cs`) link production sources. Random fixture values and a separate test output directory cover opt-out, deferred saving, reload, failed replacement, rejection, update, damage and clearing. They never load the real store.
- Input tests collect events in a list for held keys, repeats, releases, drag buttons, side buttons, both wheel axes and retries. The project excludes native injection. It also tests launch options, test locks, preview verdicts and in-memory startup state matching, including preservation of external edits.
- Native compile-time assertions (`tests/CapturePolicy.cpp`) use the production failure policy for consecutive DXGI errors, reset after publication, device loss and pinned choices.

## Live view-only checks

After authorization and a build, open the connection dialog from this directory.

```powershell
powershell.exe -NoProfile -File .\Open.ps1 -TestMode -Capture Auto -Hz 144
```

1. Confirm both controls are locked. Opt in to remembering a password. Later select direct connection or add `-AutoConnect`. Keep negative cases offline. Check clearing and opt-out separately.
2. Select the Auto / DXGI / WGC check in the viewer menu. The manager reattaches each selection to the same session and waits about one second after readiness before detaching. Check the engine, presentation count, session reported by the seat, generation and cumulative input attempts. Missing acknowledgements, no presentation, a changed pinned engine, any input attempt or a mismatched refresh readback fail the check.
3. A completed sweep restores the previous selection and requests reattachment if originally connected. Verify that final attachment separately. Cancellation, minimizing or hiding interrupts the sweep. It never signs out automatically. End requires confirmation.
4. Compare `check.log` with `testMode=True suppressStartup=True viewOnly=True`, held startup count and restoration in `host.log`, input counters in `logs\seat.log` and final session status in `broker.log`. Zero startup changes are possible. Check application process retention and actual startup state separately. Choose 120 Hz before a separate login.

This checks control and presentation. Distinct physical-display frames, image correctness, application FPS, main audio, real input and forced process loss remain untested. View only disables manual input to the second desktop. Login and display changes still occur.
