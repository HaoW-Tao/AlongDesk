# Starting and Using AlongDesk

**English** · [简体中文](usage.zh-CN.md) · [README](../README.md) · [Host & CLI Reference](interfaces.md) · [Input & IME](input.md) · [Agent Runbook](../SKILL.md)

For an explicit login use `session.connect` with `{"route":"rdp"}` or `{"route":"full"}`. On Full, `transport:"rdp"` returns a Seat receipt with `effectiveTransport:"sendInput"`. Buttons are `left/right/middle/x1/x2` and horizontal scrolling uses `horizontal:true`. The manual toggle is also available through `viewer.set {"relativeMouse":true}`.

### Record the companion desktop

With the child connected, select **Record**. The panel can stay open while you work. Choose the entire companion desktop or use **Refresh Windows** to select a restored window by title, executable and size. The panel defaults to 60 FPS, **Original**, and **Capture Cursor**. Choose 15, 24, 30, 60 or 120 FPS or type any integer from 1 to 240. Select 1080p or 720p to cap height, add a note and choose a folder if desired.

Select **Start recording** to see elapsed time, frame count and event count. Closing the panel keeps recording active. Reopen it to **Stop recording**. Use **Open folder** or **Review last recording**. Open `review.html` locally to play or pause with Space, step with ← or →, change speed and jump to the next key or click. Keep the folder together. The [recording reference](interfaces.md) covers requirements, file formats and input sources. Avoid typing secrets during recording.

### Manual mouse control

On a focused GPU preview, use **Relative mouse** or **Ctrl+Alt+M** after the first frame. Enable GPU preview on RDP first. The Host hides and confines the local pointer and sends unscaled relative mouse motion to the child. Press **Esc** or repeat the shortcut to restore the cursor. Losing focus, hiding, locking, changing to ghost or view-only, resuming automation, and losing the preview or input connection also release capture. Capture defaults to off. Games that reject synthetic input may ignore it.

Smart sizing fits the whole desktop or crop without stretching. Bars ignore new presses. A drag continues to the nearest image edge and can end outside. Turn smart sizing off for 1:1 pixels. Full supports live changes in Settings. Check the status bar for the actual size and Hz. Compare previews tests three modes on Full and five on RDP.

Applies to AlongDesk 1.0.1.

`AlongDesk.exe --full` selects [Full](../HeadlessSession/README.md) in the same bilingual Host. Add `--connect` to sign in. The default route is `rdp`. Full uses the shared DPAPI credential, supports manual input and uses GPU preview. Both routes support Worker automation, MCP and Computer Use. Full login can interrupt console audio.

## 1. Extract and Launch

Extract `AlongDesk-1.0.1-win-x64.zip` into its own folder on Windows 10 or Windows 11 (x64). The Host (`AlongDesk.exe`), CLI (`alongdeskctl.exe`), Worker (`alongdesk-worker.exe`), MCP Server (`alongdesk-mcp.exe`), and bundled examples share the included .NET 10 desktop runtime under `runtime/`.

Right-click `AlongDesk.exe` on your main desktop and choose **Run as administrator** (or run `alongdeskctl.exe host.start` when invoking from a restricted terminal so the Host starts on `WinSta0\Default`). Opening the Host displays the management window without connecting automatically.

When clicking **Connect desktop**:
- **Passwordless local accounts** connect directly on RDP only (temporarily permitting local blank-password sign-in during session creation and restoring the policy right after).
- **Local or Microsoft account with a password**. Use the Windows account password. If you choose Remember, AlongDesk stores it locally with DPAPI after successful sign-in. Clear it in **Settings**. Neither route changes the Hello-only device setting during connection. Review **Accounts → Sign-in options** or approve a reversible change in [Diagnose and repair](diagnostics.md).

After a failure, check blocking issues first. After login, open the warning count to inspect display, preview and sound. The panel fills smaller windows. **Recheck** refreshes status and **Export ZIP** saves a sanitized local file. Cancelling a scan leaves a confirmed repair running. The confirmation opens on Cancel. Retry with native audio or RDP can prompt for credentials on first use. Check the optional default only if you want the verified choice saved.

Settings, temporary captures, isolated app profiles, and logs live under `%LOCALAPPDATA%\AlongDesk`. If an instance is already running, restore it from the system tray rather than launching a second copy.

## 2. Configure and Connect

Open **Settings**:

- **Language**: English or Simplified Chinese (`zh-CN`). Selecting a language previews it in the dialog; clicking **Save** applies it to the main window and tray.
- **Resolution & refresh rate**: both routes let you select common preset resolutions (from `1280×720` through `4K`, `5K`, `8K`, and ultrawide/16:10 presets) or **Custom** dimensions (`640–8192` × `480–8192`), and select a preset refresh rate (`Hz`) or **Custom** `Hz` (plus **System default** on `rdp`), along with **Scale display to fit viewer**. Standard viewer windows automatically fit the child desktop resolution (or scale down proportionally within your monitor's working area). Saving resizes a connected desktop live when supported by Windows/display drivers, or applies on the next connection (`rdp` refresh-rate changes apply on connect/reconnect).
- **Default child-session input-method policy**: defaults to `preserve` so normal Chinese/regional IMEs work naturally; automation or games can lock a plain US layout (`plainLayout`) via Settings or `inputMethod.set`.
- **Viewer modes & global takeover hotkey**: supports `normal` window, always-on-top `pip` (picture-in-picture), and borderless click-through `ghost` overlay (`20%–100%` opacity), plus an optional global takeover hotkey.
- **Automation toggles**: control unrestricted Worker mode (`--allow-any-exe`), shared-memory WGC video streams (`frame.start`), per-app `profileName` sandboxes, UAC-free same-account on-demand wakeup (`enableOnDemandLaunch`, enabled by default without login auto-start), flight recording (`recorder.*`), and silent audio tap (`enableAudioTap`).
- **Manual interaction**: uncheck **View only** when operating the child desktop with your own mouse and keyboard. While a Worker or managed `computer.*` task is actively running, the toolbar **View only** button automatically checks and locks in memory to prevent accidental clicks (use **Pause and take over** for manual control).
- **Audio & clipboard**: both default to off and take effect on reconnect (when **Silent child audio tap** is already active, toggling audio playback mutes or unmutes the Host process immediately without reconnecting).

Click **Save**, then **Connect desktop**, and wait until the status shows **Ready**. Press `F11` to toggle full screen (`F11` or `Esc` exits full screen).

To launch and connect in one command from an elevated PowerShell:

```powershell
.\AlongDesk.exe --connect --interactive --normal-startup --audio --language en
```

`--audio` enables playback and `--no-audio` mutes for that run (saving Settings afterward persists current values).

Use **Launch app…** on the toolbar for normal privileges, or its dropdown **Launch as administrator…** for elevation. When a Worker is active, use **Pause and take over**, **Resume automation**, or **Stop automation**. Use **Child input method…** to switch layouts or text services for the current connection (see [Keyboard, Mouse, IME & RDP](input.md)).

### RDP frame buffer redirection

Leave **Settings → RDP frame buffer redirection (FBR)** at **System default** to keep the original viewer path. Select **On** to try redirection or **Off** to request that the control disable it. Click **Save**. The current connection stays up.

To apply a change, save work and pause automation before choosing **Disconnect (keep apps)**. Wait for disconnection, then choose **Connect desktop** and wait for **Ready**. Disconnect stops the Worker. Hiding the viewer keeps the current connection and setting.

The status bar shows the control's readback for explicit requests. A missing or rejected property uses the default path. An unknown or mismatched readback leaves the session connected. To revert, select **System default** and reconnect when convenient. [Readback details](interfaces.md#rdp-frame-buffer-redirection) explain the limits of this signal.

For manual control, activate the viewer and click inside the desktop with **View only** off. If automation owns input, use **Pause and take over** first and wait for input release.

### Compare previews

Connect and choose **Compare previews** on the normal viewer toolbar. Select a scrolling source at 60, 120, 144, 240 or 333 FPS and click **Run comparison**. Use an idle child desktop without automation, manual takeover or focus-sensitive work. The test temporarily enables view-only and draws a pattern for about 20 seconds. Keep the viewer still, unobstructed, uncropped and smart-sized. Click **Stop test** or hide the viewer to cancel.

↑ marks the highest visible FPS and ↓ the lowest P95 latency. Both comparisons mark ties across all valid rows. RDP includes native and eco modes. Full compares WGC, DXGI and synchronized DXGI. No mode is preselected. Hover over a result for the source rate. RDP can also report graphics input and server skip rates. CPU and GPU include other workloads. The viewer requests that the display stay awake during the test. If the main desktop stops updating or sampling is obstructed or interrupted, retry with the screen on. The original mode returns after testing. Select a valid row and click **Apply selected mode** to save it. Eco also enables view-only and can affect foreground focus. Repeat at your usual viewer size.

On RDP, the test leaves the connection frame interval and FBR unchanged. If everything is near 30 FPS, check the child display Hz in the results. To compare a different interval or FBR setting, save it, disconnect and reconnect to the same desktop before rerunning. See [measurements and limits](rdp-child-session.md).

### GPU shared texture preview

On RDP, start with WGC. Try **DXGI · Low latency** for immediate submission or **DXGI · Synchronized** to pace presentation. A DXGI error triggers a WGC attempt, with native RDP as the final fallback.

In an opaque RDP GPU viewer, standard WGC follows the refresh rate of the monitor containing the viewer when updates keep up. It switches to immediate submission for slower content or repeated stalls. This works across resolutions and follows the viewer between monitors. Synchronized presentation can add waiting time. The Host leaves display modes, RDP connection settings and application frame limits alone. See [pacing status](interfaces.md#gpu-preview-and-frame-interval).

For passive monitoring, enable **View only** and choose **WGC · View-only power saving**. After the first frame the Host requests a pause in native graphics. The child app can lose focus and preview may drop to about 60 FPS. Taking over, disabling view-only, registering a Worker or stopping GPU preview requests a resume. Use normal WGC for tasks that depend on foreground focus. Hiding the viewer stops GPU capture and restores native output.

Select **RDP GPU shared texture preview** and save. The Host switches after the first frame. Turning the RDP preview option off or hiding stops capture. RDP maintains the connection. The status bar shows the child display's reported Hz.

To request a higher refresh rate on RDP, select a preset or custom **Refresh rate (Hz)** in Settings (leave **System default** to keep Windows untouched). Non-default choices temporarily apply machine-level connection pacing during sign-in/reattachment and restore the original values once connected, which may momentarily affect concurrent remote logins. Reconnecting keeps the existing desktop. Save work before ending a desktop. See [compatibility notes](rdp-child-session.md) for details.

## 3. Changing Audio Playback

**Full** starts muted in the [WinPcmFork mixer](../HeadlessSession/docs/audio-relay.md). Unmute **AlongDesk · Full** on the second desktop to hear its applications. When `session.status.fullAudioRebindRequired` is true, the default output changed. Save work and sign out of Full before a new routed login. Disconnecting and reattaching keeps the old device.

**RDP** uses the redirection settings below.

Audio plays through the main desktop's default output device without enabling microphone input or altering system volume. When `enableAudioTap` is off, changing audio playback while connected displays **Reconnect to apply audio**:

1. Pause active automation and save work in child apps.
2. Click **Disconnect (keep apps)** and wait for the disconnected state.
3. Click **Connect desktop** and wait for **Ready**.
4. Restart the Worker if automation is still needed.

## 4. Running Applications, Games, and Scripts

Start applications from the child desktop Start menu or **Launch app…**. You can also open PowerShell, Command Prompt, Python, or AutoHotkey directly inside the child desktop:

```powershell
python "D:\Scripts\job.py"
pwsh -NoProfile -File "D:\Scripts\job.ps1"
```

Input scripts started on the main desktop do not automatically route into the child desktop unless they go through AlongDesk's Worker, CLI, or MCP tools. Within the same child desktop, manual clicks and an active script share one foreground focus—pause automation before taking over manually.

### Single-Instance Applications Across Sessions

Because both sessions share the same Windows user account and filesystem, applications that lock a single user profile or named mutex may forward new launches to an existing window in the other session:

- Launching an executable from the Host warns if the same path is already running in another session (`application_conflict`). For apps that support separate data directories (such as Edge or Chrome), pass `profileName` or an isolated `--user-data-dir` alongside `allowExistingInstance: true`.
- If an app left open in the child desktop blocks launching on the main desktop, open **Child apps…** from the toolbar or tray, select the app, and click **End selected app…** (works even while disconnected; save unsaved work first). The manager verifies session and process identity so main-desktop processes are never terminated.

## 5. Background Operation and Exit Options

| Action | Behavior |
| --- | --- |
| **Hide window** / Minimize | Hides the viewer to the system tray while keeping the session connected and apps/automation running |
| **Disconnect (keep apps)** | Closes the display connection and stops the AlongDesk Worker; open child-session apps keep running |
| **End child desktop** | Signs out the child session and closes all child apps (save work first) |
| **Exit AlongDesk…** | RDP can keep apps running after Host exit. Closing the window on Full offers hide and keep the desktop, or sign out and exit. |
| CLI `host.quit` | RDP disconnects and exits. A live Full login returns `full_session_active`. Use `session.logoff` only when ready to close every companion app. |

Double-click the tray icon or choose **Show window** to bring the viewer back. Keep the session connected (hidden or in `pip`/`ghost` mode) rather than disconnected while GUI automation is running.

## 6. Command-Line Control (Optional)

Run `alongdeskctl.exe` on the **main desktop** under the same Windows account:

```powershell
.\alongdeskctl.exe system.inspect
.\alongdeskctl.exe session.status
.\alongdeskctl.exe settings.get

@{redirectAudio=$true} | ConvertTo-Json -Compress | .\alongdeskctl.exe settings.set --stdin

.\alongdeskctl.exe session.connect
.\alongdeskctl.exe session.wait --timeout 120
.\alongdeskctl.exe viewer.hide
.\alongdeskctl.exe viewer.show
```

Launching a PowerShell script inside the ready child session from the main desktop:

```powershell
$reply = .\alongdeskctl.exe session.status | ConvertFrom-Json
if (-not $reply.ok -or -not $reply.result.ready) { throw 'Connect and wait until the child desktop is ready.' }
@{
    sessionId = $reply.result.childSessionId
    executable = 'pwsh.exe'
    arguments = '-NoProfile -File "D:\Scripts\job.ps1"'
    workingDirectory = 'D:\Scripts'
} | ConvertTo-Json -Compress | .\alongdeskctl.exe process.launch --stdin
```

Read `childSessionId` dynamically from `session.status` rather than hard-coding session numbers. Full method details are in [Host & CLI Reference](interfaces.md).

## 7. Startup Suppression and Troubleshooting

Enabling **Skip login startup apps when creating a new child desktop** temporarily disables enabled `Run` and Startup folder items before creating a fresh child session, then restores them in the background after readiness (90 seconds on RDP, 45 on Full) (or call `startup.restore` to restore immediately). Reconnecting to an existing child session skips this step.

- **Already running prompt**: restore the existing Host from the system tray.
- **Clicks do not enter the child desktop**: pause any active Worker and uncheck **View only**.
- **Video without sound**: enable audio playback and reconnect, then check Windows output device and Volume Mixer.
- **Startup recovery warning**: click **Retry recovery** or run `alongdeskctl startup.restore` before creating a new session.
- **Diagnostics**: export a local sanitized bundle via [Logs & Diagnostics](diagnostics.md).
