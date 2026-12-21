# Test scope

**English** · [简体中文](testing.zh-CN.md) · [Home](../README.md) · [Design](design.md)

Use **`-TestMode`** for every authorized live test. It locks login startup suppression and view only, including the tray menu. Login still uses a temporary service, display defaults and startup changes, and can disrupt main desktop audio. Live work requires separate scheduling.

## Main audio

`build.cmd` also runs `tests\AudioPolicy.cpp` with synthetic peaks, device switches, dependency changes and failed service stops. The managed checks cover `-SkipAudioCheck`, JSON parsing and refusal to repeat a restart. These cases do not play a tone or touch services.

For a [real output check](../README.md#main-desktop-audio), run `out\ConsoleAudio.exe check` before connecting, during the session and after exit. Compare the endpoint, mute state, volume, app and output peaks. If recovery was approved, confirm the status of every affected service and rerun the check. Check actual playback and lighting separately. A successful process exit alone cannot verify physical sound.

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
