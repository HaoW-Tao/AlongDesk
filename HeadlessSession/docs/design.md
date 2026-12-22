# Full session design and evidence

**English** · [简体中文](design.zh-CN.md) · [Usage](../README.md)

## Responsibilities

```text
Console → connection dialog → temporary LocalSystem service → active Windows Full session
Viewer ← swap chain ← same-adapter D3D11 texture ← DXGI / WGC ← composed desktop
Input → local named pipe → second-session process → SendInput → foreground app
```

- The [launcher](../Open.ps1) stages a fixed file list for the selected audio mode in a restricted directory. Administrators or SYSTEM write executables, peer metadata and broker logs. The normal user process writes its own diagnostics under `logs\`. Normal exit attempts to remove staged binaries.
- The entry point (`App/Program.cs`) checks the console and both system DLL exports before showing the password field. The broker (`native/broker.cpp`) dynamically binds the x64 V1 layout from the experimental SDK 10.0.28000.3231, with size through the parent session field. A layout check and present exports cannot establish compatibility. Codes 30 / 31 indicate missing exports, 32 reports a failed create call with a Windows error, and 131 indicates an unavailable input desktop or 2K mode. Use the original AlongDesk RDP child session for compatibility.
- Sign-in (`native/login.hpp`) passes one marshalled SSPI identity through protected memory. The service clears the page on receipt and checks the console identity. It requests Full login once, excludes existing sessions and the console, and starts a fixed program with the new user's token on that session's `WinSta0\Default`. It targets only the returned session for cleanup, compares logon times when available and checks for disappearance. Codes 33–36 indicate unconfirmed cleanup.
- Display setup (`App/DisplayDefaults.cs`) temporarily changes machine-wide HeadlessTerminal width, height and refresh defaults. Handshake completion or failure restores values still matching this run's writes. Startup suppression (`App/StartupSuppression.cs`) covers common Run, Run32 and Startup folder entries by default, attempts restoration 45 seconds after the handshake and checks again on exit. Its journal is `HKLM\SOFTWARE\AlongDeskLab\HeadlessSession\StartupRecovery`. A crash can leave display settings behind. Pending startup entries for this account are recovered before the next connection. Avoid overlapping experiments that edit these shared settings.
- Transport (`App/Transport.cs`) uses a per-user pipe ACL and run identifier, checks both peer process IDs and verifies the session. Each command has five 32-bit words. Start carries the generation, requested mode and adapter LUID. The viewer chooses the first hardware adapter enumerated by DXGI. The second endpoint matches that LUID. Multi-GPU behavior is unverified.
- Capture (`native/DeskView.cpp`) shares BGRA frames under a keyed mutex and copies straight into the swap chain. Auto / DXGI / WGC map to 0 / 1 / 2. The first published frame reports the active method. Status 0 temporarily invalidates the previous picture. After three consecutive DXGI failures on a healthy device, only Auto tries WGC. Missing optional WGC properties retain platform defaults. Capture or presentation failures lead to viewer detachment with a manual retry option.
- The viewer (`App/ControlView.cs`) requires an engine report and a presentation before allowing control. It maps absolute pointer positions within the 16∶9 viewport. Session input (`App/SessionInput.cs`) tracks scan codes, extended keys, five mouse buttons, both wheel axes and releases. The viewer handles its own events. It never targets another application's window with input messages or switches the active desktop.
- On Detach, the seat (`App/DesktopLink.cs`) releases held input, stops capture and closes its endpoint before acknowledging. The viewer waits for both the acknowledgement and its presentation loop. Reattachment uses a fresh generation, viewport handle and texture for the original session ID. Stop or broken IPC exits the seat and leads to broker cleanup and sign-out. Hiding preserves the attachment state.

## Credential and test isolation

The credential store (`App/FullCredentials.cs`) and connection dialog (`App/Program.cs`) use a two-step save. Opting in produces a DPAPI CurrentUser ciphertext in memory with Full-specific entropy including the SID. The native SSPI sign-in handoff is independent. Only ciphertext is staged for saving across the asynchronous login. Once login, display readiness and the authenticated pipe handshake succeed, a random temporary file in the same directory replaces `Private\<SID>.dat`. A save error leaves the connected desktop available.

Saved passwords are decrypted during synchronous preparation. Temporary byte arrays are cleared in finally. Text controls and managed strings can still briefly contain the password. The original project's store is never read. No plaintext password goes into command arguments, control packets or logs. A 1326 / 1315 rejection of a saved entry writes a `.rejected` marker. GPU or permission errors leave it alone. Replacement or manual clearing removes the marker.

The test policy (`App/LaunchOptions.cs`) is enforced by launch options, the protected run directory's `input.mode`, sender and receiver. Suppression covers login. View-only enforcement spans the whole test and reattachments. See [test scope](testing.md).

## Evidence and future checks

All measurements come from historical Station notes. No run data was copied. Sessions 91 and 92 covered independent focus, keys and drags. Feedback from session 122 informed the viewer redesign. Main desktop audio loss recurred after login 105. A [separate live trace](testing.md#live-audio-evidence) confirmed that Windows selected Full for primary audio at logon. The manager controls [cross-session audio routing](audio-relay.md). The broker prepares the Session 0 receiver and writes the validated new login to protected `full.id`. The seat reports level and mute on the existing pipe. The manager binds the update to the verified login. After confirmed sign-out the manager stops routing, [checks native playback](../README.md#main-desktop-audio) and restarts Windows Audio and active dependents only if still silent.

The prototype counted distinct frame markers on the main display. At 144 Hz, an ordinary pattern comparison measured 138.52 / 143.64 FPS and median image latency of 5.75 / 8.02 ms for DXGI / WGC respectively. DXGI reached 120.00 / 143.73 FPS at 120 / 144 Hz with the pattern actively waiting for DWM composition each frame. Submission timing and load varied. These results do not establish performance in ordinary apps.

The integrated release passed the offline checks. The following live checks remain.

1. Build, privilege handling, missing exports, failed creation, single login, restoration and normal user process startup.
2. All capture choices, device loss, first-frame timeout, static content, refresh readback and adapter mismatches. Check that explicit modes stay fixed.
3. Check view only, hide and restore. Keep key and drag release simulations offline. Real takeover needs separate arrangements. Check the same session and application process IDs across detachment, release of both textures and reattachment with a different engine.
4. Cancel and confirm sign-out, service exit and broken-pipe cleanup. Real application frame rates, elevated windows, relative mouse input, exclusive games and long runs still need validation.

The run directory contains `broker.log`, `host.log`, `viewer-<generation>.log`, `logs\seat.log`, `logs\capture-<generation>.log` and `logs\seat-timing.txt`. Present counts cannot establish the number of distinct frames on the physical display.
