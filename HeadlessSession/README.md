# AlongDesk · Full Headless Session

**English** · [简体中文](README.zh-CN.md) · [Design and evidence](docs/design.md) · [Agent guide](SKILL.md#english)

This is the experimental manual viewer in [AlongDesk](../README.md). Open the bundled connection dialog from **Full desktop (experimental)…** or `AlongDesk.exe --full`. Automation stays on RDP. The integrated build passed offline checks. A separate live Full login tested audio. The complete viewer workflow still needs validation.

> **Automatic audio recovery is on by default.** A Windows Audio restart briefly interrupts playback and recording if the console is still silent after Full signs out.

## Main desktop audio

Full [relays compatible shared playback](docs/audio-relay.md) from existing and new console apps. In the Windows volume mixer on each desktop, use **AlongDesk · 主桌面** or **AlongDesk · Full** for that desktop and the usual app entries for individual levels. Full starts muted as a group. The speaker master is shared. Setup and updates briefly restart Windows Audio. Use `Open.ps1 -KeepFullAudio` to start Full unmuted or `-NativeMainAudio` to skip routing.

On the next routed Full connection, AlongDesk moves its effect to the current default output, preserving third-party effects. A matching installation skips the service restart. Installation, migration, reset and removal briefly interrupt playback and recording. Close Full before using Settings or the elevated local CLI to reset or remove the plugin.

The default sign-out option waits for confirmed sign-out, stops the relay and plays a quiet probe. When the test stream has a signal but the same device is silent on two checks, the manager verifies that no Full session remains. It rechecks, restarts Windows Audio if necessary, restores its previously running dependents and tests again. Normal output, mute or zero volume skips the restart. The check leaves the device and volume settings alone and logs to `host.log`.

Clear the checkbox or pass `Open.ps1 -SkipAudioCheck` to skip automatic checking and recovery. Hiding or detaching keeps Full alive. The in-session viewer check is read-only. After an abnormal exit, confirm sign-out and select **检查主桌面声音…** on the connection page. Manual repair asks before restarting services.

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

## Choose a capture method

Both engines capture the entire second desktop and deliver it to the viewer through a D3D11 shared texture on the same GPU. Login and input use the same paths for both engines.

| Selection | Launch option | When to use it |
| --- | --- | --- |
| Automatic, default | `-Capture Auto` | Try DXGI first. After three consecutive capture failures with a healthy device, try WGC. Stay on WGC for this attachment |
| DXGI only | `-Capture DXGI` | Read frames directly from the display output. Some prototype comparisons had lower latency. Retries stay on DXGI |
| WGC only | `-Capture WGC` | Receive desktop frames from Windows. Try this for comparison when DXGI drops frames or shows a black screen. Some prototype runs showed more distinct frames. No switch on failure |

DXGI allows about five seconds for the first frame of each attempt. Successful publication resets the failure count. Idle periods after that do not trigger fallback. WGC requests a zero minimum update interval when available. Device loss or a shared texture failure may require reattaching. The title and menu identify the active engine and flag automatic fallback.

The default is **2560 × 1440 at 144 Hz**. Options include 120, 240 and experimental 333 Hz. The title distinguishes the requested rate from the display readback. Refresh rate does not predict application FPS. The prototype reached **120.00 / 143.73 FPS** with a test pattern actively waiting for composition. Ordinary applications and this revision remain unverified.

## Connect and control

1. Open [Open Desktop.cmd](Open%20Desktop.cmd) in this directory. Approve elevation and choose capture, refresh rate, view-only mode and startup suppression. The UI is in Simplified Chinese.
2. Enter the console account's Windows password, optionally check **记住密码** and select **连接桌面**. On later launches leave the field empty and choose **直接连接**. PIN and blank-password login are unsupported. Both sessions share the user profile. Single-instance apps may activate the main desktop.
3. Click the desktop to control it. Losing focus or pressing **F12** while in control releases held keys and buttons. Click again to resume. The viewer has no persistent toolbar.
4. **Click ×, press F12 while released, or right-click the tray icon** for the menu, including Start, Show desktop and Switch windows shortcuts.

| Menu item | Effect |
| --- | --- |
| 仅查看 · View only | Release input and block viewer input and shortcut commands. Uncheck and click to regain control |
| 隐藏到托盘 · Hide | Release input and keep the current attachment state. Double-click the tray icon to restore |
| 断开预览 · Detach viewer | Release input, stop capture and presentation, close both texture endpoints. The manager, control pipe, active Full session and applications remain |
| 重连原桌面 · Reattach | Optionally choose another capture method and rebuild the viewer for the same session without another login. Refresh changes require a new session |
| 结束第二桌面 · End | Save files first. Confirmation requests sign-out, closes applications and waits for the service to check that the session is gone |

**Retention requires the manager to stay alive.** Windows-level disconnect, attachment after a manager restart and attachment to unrelated sessions are unsupported. Killing processes, losing the control pipe or shutting down Windows can lead to cleanup and sign-out. Use the menu to preserve applications.

## Remembering a password

- Remember is opt-in. Only a successful Full login and authenticated seat handshake commit the encrypted password. An explicitly typed password takes precedence. Check the update box to replace the existing record on success.
- **清除已存密码** clears this copy's entry for the current user. Windows DPAPI protects it in current-user scope under local `Private\<SID>.dat`. RDP uses a separate store. Exclude `Private\` from sharing and packaging. No command-line password is accepted.
- Open [Connect Directly.cmd](Connect%20Directly.cmd) or add `-AutoConnect` to attempt one connection when a saved entry is available. Otherwise the dialog stays open. An unreadable record allows manual entry. Windows login errors 1326 / 1315 disable reuse of the rejected saved credential. There is no automatic retry. Omit the option to change settings or clear the record first.
- Use [View Only Test.cmd](View%20Only%20Test.cmd) or **`-TestMode`** for live tests. It locks startup suppression and view only. Normal `-ViewOnly` only preselects the setting. The test menu offers a reattachment check across all three capture choices, logged to the run's `check.log`. See [test notes](docs/testing.md).

## Build and launch

Keep the bundled `runtime` directory in the parent folder. Building from source requires Windows x64, Visual Studio C++ x64 tools, a Windows SDK with C++/WinRT and `IGraphicsCaptureSession5` and .NET SDK 10.0.x.

The first command is for source builds only and the second opens the connection dialog with WGC and 120 Hz preselected and test controls locked.

```powershell
.\build.cmd
powershell.exe -NoProfile -File .\Open.ps1 -Capture WGC -Hz 120 -TestMode
```

The [launcher](Open.ps1) stages files from local `out\` under `Runs\Full-<random-id>\`. Creation uses a temporary local service and temporary display defaults. Startup suppression is on by default. See [design and evidence](docs/design.md) for recovery and logs.

If the create or stop export is missing or Windows rejects Full, inspect the reported error. For **RDP compatibility**, launch `AlongDesk.exe` and choose **Connect desktop**. This app never launches a different route automatically or infers support from a Windows version.

[GPL-3.0-only](LICENSE) · [Copyright](COPYRIGHT) · [Third-party notices](THIRD_PARTY.md)
