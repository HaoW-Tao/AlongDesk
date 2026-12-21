# Test scope

**English** · [简体中文](testing.zh-CN.md) · [Home](../README.md) · [Design](design.md)

Use **`-TestMode`** for every authorized live test. It locks login startup suppression and view only, including the tray menu. Login still uses a temporary service, display defaults and startup changes, and can disrupt main desktop audio. Live work requires separate scheduling.

## Main audio

`build.cmd` also runs `tests\AudioPolicy.cpp` with synthetic peaks, device switches, dependency changes and failed service stops. The managed checks cover `-SkipAudioCheck`, JSON parsing and refusal to repeat a restart. These cases do not play a tone or touch services.

For a [real output check](../README.md#main-desktop-audio), run `out\ConsoleAudio.exe check` before connecting, during the session and after exit. Compare the endpoint, mute state, volume, app and output peaks. If recovery was approved, confirm the status of every affected service and rerun the check. Check actual playback and lighting separately. A successful process exit alone cannot verify physical sound.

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
