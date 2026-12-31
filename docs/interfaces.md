# CLI and Host JSON Interface

**English** · [简体中文](interfaces.zh-CN.md) · [README](../README.md) · [Worker Interface](executor-interface.md) · [Naming Conventions](interface-naming.md)

## Synchronized recording

These four parent-session Host methods work directly through `alongdeskctl`, through `worker.bridge` and in [SDK clients](client-quickstart.md). The Host runs source enumeration and recording as administrator inside the ready RDP or Full child session. It manages one recording at a time in a separate process. The child PATH must include local `ffmpeg.exe` and `ffprobe.exe`. The existing `recorder.*` Worker flight recorder remains independent.

| Method | Request and result |
| --- | --- |
| `recording.sources` | Returns `desktop` and `windows[]`. Visible, non-minimized top-level windows include `windowId`, `title`, `processId`, `executable`, `bounds` and `clientBounds`. IDs match Worker window IDs. |
| `recording.start` | Optional `target` defaults to `"desktop"` or takes a window ID. Integer `fps` defaults to 60 (1–240). `maxHeight` is 0 for original size (default) or a positive even cap. Scaling preserves aspect ratio without enlargement, with even output dimensions. `captureCursor` defaults to true. Optional `outputDirectory` defaults to `%LOCALAPPDATA%\AlongDesk\recordings`. Optional `note` is saved with the take. Returns a snapshot after the first frame. |
| `recording.status` | Returns `active`, `current`, `last` (latest completion in this Host) and `error`. Watch `status`, `durationSeconds`, `frames`, `repeats` and `events`. |
| `recording.stop` | Waits for the encoder to finish, builds the SQLite index and checks row counts, then verifies every packet PTS and the total frame count. Returns a completed snapshot including `directory` and a `files` map from file names to absolute paths. |

```powershell
.\alongdeskctl.exe recording.sources
.\alongdeskctl.exe recording.start --json '{"fps":37,"maxHeight":720,"captureCursor":false,"note":"Review"}'
.\alongdeskctl.exe recording.status
.\alongdeskctl.exe recording.stop
```

The Host finalizes before disconnect, sign-out or exit. Closing the control panel, hiding the viewer, pausing for takeover or closing an automation client leaves the take running. Closing or resizing the recorded source ends the take with `reason` set to `source_closed` or `source_resized`. A second start returns `recording_active`. Stopping without an active take returns `recording_inactive`.

`recording.stop` returns `status:"completed"` after the video and index checks pass. A `focus` event can be the initial state. Neither proves that every input was captured. Compare `inputs.jsonl` with the actions actually performed, including press and release order, counts and sources.

### Recording files and clock

Each take has its own timestamped directory. WGC supplies the monitor or window image and the first frame's QPC origin. D3D11 converts BGRA to NV12 on the GPU. FFmpeg writes constant-rate H.264 without overlays using `h264_nvenc` when its encoder probe succeeds, otherwise `libx264` in YUV 4:2:0.

- `video.mp4` and `session.json` carry the video and metadata. The manifest includes `schema`, `note`, `mode`, `target`, `fps`, `captureCursor`, `sourceSize`, `videoSize`, `encoder`, `firstFrameQpcNs`, `stopQpcNs`, `frames`, `repeats`, `events` and `status`.
- `frames.csv` lists `frame_id,pts_ns,capture_ns,repeat`. IDs start at zero. Nanoseconds are relative to the first frame. Static intervals repeat the latest available image. Each frame covers `[pts_ns, end_ns)`, clipped at the stop time.
- `inputs.jsonl` stores `id`, `t_ns`, `frame_id`, `source`, `action` and applicable key, scan, button, wheel, motion or position fields. `x,y` are video pixels, `screen_x,screen_y` are child screen pixels and `inside` tests the source bounds. Desktop mode covers child input only. Window mode requires the foreground target or its same-process owned popup. `blur` clears held state and suspends input logging until `focus`. Video continues.
- `manual` denotes viewer or takeover input, `automation` denotes Worker input including RDP, Seat and Unicode, and `session` covers local session events. Native RDP has no per-event origin tag. AlongDesk matches forwarded events to Host dispatch and uses the interactive viewer state for unmatched native input. Input logs can contain typed content.
- `actions.jsonl` gives each frame's `before`, accumulated `dx,dy`, `cursor_end` and transition `actions`. `recording.db` provides SQLite `frames` and `events` tables with an event index on `(frame_id,id)`. For example, use `SELECT source,action,t_ns FROM events WHERE frame_id=42 ORDER BY id;`.
- `transcript.md` groups actions by time. Open `review.html` with its adjacent `review.js` and video for [offline replay](usage.md).

### Display and pointer control

Full accepts `display.set` with `width` 640–8192, `height` 480–8192 and any positive integer `refreshHz` (common presets or custom `Hz`). With `live:true` Seat requests the mode and reads it back. Compare `display.actualWidth`, `actualHeight` and `actualRefreshHz` (and `display.modeMatched`) with the request. A resize rebuilds preview without changing `sessionGeneration` or stopping the Worker. Reobserve before coordinate actions.

The GPU viewer fits the desktop or crop with black bars, or uses 1:1 pixels when `smartSizing:false`. The child identifies its monitor. Host prefers the same hardware LUID, then tries WGC on shared adapters. With no usable shared texture Full can use a limited-rate WGC memory copy. Explicit Full DXGI modes report failure instead. RDP can return to ActiveX. Inspect `preview.previewGeneration`, `cpuFallback`, `fallback` and `path` (`none` while Full has no picture). The private handshake is separate from `ADFRM001`.

For an active Full login, `session.status.display.modeMatched` compares the requested width, height and Hz with Windows readback. It is null outside that login. A successful `display.set` can still return false here. Some systems expose just one mode during a login. Keep using the actual dimensions. To try another mode at the next login, save the preference first. Disconnecting and reattaching preserves the same login.

After a GPU frame, `preview.outputLuid`, `captureLuid` and `viewerLuid` identify the monitor, capture and rendering adapters as 16-digit hexadecimal strings (null when unavailable). Compare them within the same boot. Look for `path:"gpu"`, a non-null `activeMode` and positive `presentedFrames`. The `session.full_exit` event reports `data.result.confirmed` on a Broker result and `data.audio` for the console audio check.

`viewer.set {"relativeMouse":true}` requires a focused, interactive GPU frame. `viewer.get.relativeMouse` defaults to false. Esc or Ctrl+Alt+M releases the cursor. See [manual controls](usage.md).

Applies to AlongDesk 1.0.1 (`protocolVersion: "0.9"`). Host, Worker, CLI, MCP, and Client SDK binaries must come from the same build. This document covers Host JSON RPC and `alongdeskctl`; for Worker methods see [Worker Interface](executor-interface.md), and for method naming rules see [Naming Conventions](interface-naming.md).

`host.capabilities.sessionRoutes` lists both routes. `session.status.sessionGeneration` identifies one login across viewer restarts. Pass it with `sessionId` on session-specific calls to reject a recycled Windows ID (`session_changed`). Keep the returned application record intact for `application.terminate`. Host process tokens are bound to the login. Seat and the protected Full runtime are excluded from app management. The RDP pointer helper and Full Seat run as administrator in their respective child sessions. If Task Scheduler fails to deliver an AlongDesk helper, Full Seat can start it in the same session with the same privileges.

`session.status.sessionRoute` reports the selected `rdp` (default) or `full` route. `host.start`, `session.connect` and `computer.open` accept an optional `route`. Omit it to keep the current route. `host.capabilities.fullSession` reports `installed`, `supported` (console and Windows exports) and `automation:true`. Check the route before launching automation. [Session routes](session-routes.md)

`--route full` and `--full` select Full without saving the route. `--route rdp` selects RDP. An existing Host shows its window. Sign out the current desktop before switching (`session_route_busy`). `session.disconnect` keeps Full signed in. A subsequent `session.connect` reattaches. `viewer.hide`, `viewer.show`, PiP, ghost and crop only change the viewer. `session.logoff` closes all applications. During Full operation `host.quit` returns `full_session_active`. If sign-out cannot be verified, check Windows sessions before retrying (`full_logoff_unconfirmed`).

Use `settings.set` to save `sessionRoute` (`rdp` or `full`), `fullRefreshHz` (common preset or custom positive `Hz`, default `144`), `rdpRefreshHz` (`0` for system default, or preset/custom positive `Hz`), `fullCaptureMode` (`auto`, `dxgi`, `dxgiSync`, `wgc`), `fullAudioMode` (`relay` or `native`), `fullKeepAudio` (false) and `fullRecoverAudioOnExit` (true). Auto tries DXGI then WGC. Full applies `desktopWidth`, `desktopHeight` and `fullRefreshHz` on the next login and requests an immediate switch when saved on a ready desktop. For a runtime request use `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}`. Omit `live` to defer it until the next connection. Windows can retain the active mode until a fresh login (`display.modeMatched: false`). `session.status.fullDisplay` reports actual `width`, `height`, `refreshHz`, `originX`, `originY` and `orientation`. The last exit measurement is in `fullAudioStatus`.

Full requires a Windows password (`full_password_required` for blank accounts). Both routes use `%LOCALAPPDATA%\AlongDesk\session-credential.dat`. If absent, Host imports a usable `HeadlessSession\Private\<SID>.dat` with current-user DPAPI and removes the migrated copy. New Full passwords are saved after the authenticated Seat handshake when requested.

The [console audio check](../HeadlessSession/README.md#main-desktop-audio) uses WinPcmFork `probe --json`. Host recovery requires a confirmed sign-out and a fresh check for remaining Full stations. `fullAudioStatus:"deferred"` means that check did not clear recovery. The standalone helper has no session guard. Worker `audio.status` and `audio.sample` still use the default playback endpoint in the Worker's session on either route. Check `available` before sampling.

## Invocation and Pipe Transport

```powershell
alongdeskctl [--host-session ID] METHOD [--params JSON | --json JSON | --params-file FILE | --stdin] [--timeout SECONDS]
```

`--host-session` defaults to the caller's Windows session ID; callers inside the child session must pass the main session ID explicitly. `--timeout` accepts `1..300` seconds (`60` seconds default for launch methods, `30` seconds otherwise). When a launch request times out, the CLI sends a cancellation signal and waits up to 65 seconds from send for Host confirmation (cancellation aborts only launches not yet submitted); other methods stop waiting on timeout while leaving completed work intact.

`alongdeskctl` writes a single-line UTF-8 JSON object and exits with `0` on `ok: true` or `1` on API/transport errors. `--help` prints available commands.

The Host listens on named pipe `AlongDesk-<WindowsUserSID>-<hostSessionId>`. Each connection sends one newline-terminated UTF-8 (no BOM) JSON line up to `262144` characters, reads one response line, and closes (`src/Shared/Protocol.cs`). Callers may write `cancel\n` on the same open connection (or close the pipe) to request cancellation of the active request.

Request:

```json
{"id":"request-1","method":"session.status","params":{}}
```

Success response (abbreviated):

```json
{"id":"request-1","ok":true,"result":{"state":"ready","ready":true},"error":null}
```

Error response:

```json
{"id":"request-2","ok":false,"result":null,"error":{"code":"not_ready","message":"Child session is not ready; check session.status."}}
```

`id` correlates the response (`params` must be a JSON object, `{}` when empty). Run the Host as administrator. CLI and MCP clients under the same Windows account inherit their caller’s privileges. The server restricts the pipe to the current interactive user's SID and checks [GetNamedPipeClientSessionId](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getnamedpipeclientsessionid) so only the main session and active child session are accepted (session lifecycle and viewer controls are restricted to the main session).

## Session and Application RPCs

### Cross-Process Managed Agent Protocol

`computer.describe` runs offline in the CLI; both `host.capabilities.computerProtocol` and `result.computerProtocol` report `1` and negotiate active `computerFeatures` across offline `describe`, ID-less `status`, and task-bound `open`/`status`. `computer.open/status/observe/act/control/close` are invoked from the main session via `alongdeskctl` or `alongdesk-mcp --toolset agent`, with ownership verified by pipe session, caller process identity, and active Worker binding. Managed responses support up to 4 Mi characters per line while delivering images via local paths or MCP image blocks. Always inspect `state`, `dispatch`, `after.status`, `verification` (`matchedBefore`/`matchedAfter`), and `error`; see [Managed Agent Protocol](computer-agent.md).

Do not open a managed task against a child session already driven by `AlongDeskClient`, `worker.bridge`, or classic MCP toolsets.

### Local diagnostics and audio plugin

Local CLI commands include `diagnostic.check`, `diagnostic.repair` (`action`, `confirm:true`, plus `mode` for Classic) and `diagnostic.restore` (`confirm:true`). Repairs and restoration require elevation. See [Connection diagnosis](diagnostics.md). During shutdown queued requests may return `host_stopping`. A closed pipe returns `host_not_running`. Verify any pending launch before retrying.

`computer.describe.diagnostics` lists local operations, routes, languages and `repairActions`. `diagnostic.check` accepts `{route?,language?,includeRuntime?}`. Choose `"rdp"` or `"full"` and `"zh-CN"` (default) or `"en"`. By default read the existing Host for up to 1.5 seconds, falling back to offline checks. Set `includeRuntime:false` to skip IPC. Use `issues[].remediations[]` for availability, impact, rollback and method parameters. Additional repair actions are `passwordless`, `startupRestore`, `retryNative` and `retryRdp`. Send `action:"passwordless"` for sign-in restoration. Without `action`, restoration targets Classic. API errors may include `diagnosticCode` and `diagnosticStage`.

`audioPlugin.status` also returns `attached`, `registered`, `hashesMatch` and `issueCode` when available. Add `verify:true` to a confirmed reset or uninstall to receive `verified` and `verification` alongside `installed`.

`host.capabilities.connectFullAudioMode:true` permits a one-login override with `session.connect` and `{"route":"full","fullAudioMode":"native"}` or `"relay"`. This leaves preferences unchanged. Sign out before changing the audio mode of a live Full login.

On the next routed Full connection, AlongDesk moves its effect to the current default output, preserving third-party effects. A matching installation skips the service restart. Installation, migration, reset and removal briefly interrupt playback and recording. Close Full before using Settings or the elevated local CLI to reset or remove the plugin.

`audioPlugin.status` returns `installed`, `ready`, `busy`, `defaultMatches`, `enhancementsEnabled`, `version`, `legacy` and `legacyInstalled`. `installed` describes WinPcmFork. Its installation record uses version 1. Without a current installation, `version` and `defaultMatches` are null. Either WindowsSessionAudio or AlongDeskAudio sets both legacy flags to true and forces `ready:false`.

`audioPlugin.reset` installs or migrates WinPcmFork to the default output. `audioPlugin.uninstall` removes it. Both clean up legacy installations first, require an elevated local CLI with `{"confirm":true}`, return `busy` while routing and report `installed` on success. An optional `buildDirectory` selects a trusted audio payload. The installer compares source hashes and skips unchanged setups, including requests with `ifNeeded:true`. A positive `capacity` remains accepted for older callers. WinPcmFork fixes the table at 1,024 entries. These local commands reject `--host-session`.

`alongdeskctl diagnostic.export --params '{"outputPath":"C:\\Temp\\AlongDesk.diagnostic.zip"}'` writes a redacted offline diagnostic bundle without requiring a running Host (parent directory must exist, existing files are never overwritten, `--host-session` is not accepted). See [Diagnostics and Redaction](diagnostics.md).

### Capabilities and System Inspection

- `alongdeskctl host.capabilities` returns Host/protocol versions, Host and bundled Worker method lists, CLI-local commands, queue limits, session state, and `rdpInput` (`IMsRdpInputSink` availability for keyboard, mouse, absolute pointer, and vertical wheel; see [Input Reference](input.md)).
- `input.forward` is the internal Worker → Host RPC that forwards batches of `1..20` `key/move/button/wheel` RDP events and releases held RDP inputs on pause or Worker exit.
- `alongdeskctl system.inspect` runs offline without connecting to the Host, instantiating COM controls, or altering system configuration; it reports Windows build/EditionID, architecture, current session, elevation, RDP COM registration, Child Sessions policy state, and active child session IDs (`--host-session` not accepted).

| Method | Parameters | Behavior |
| --- | --- | --- |
| `session.status` | `{}` | Host instance, main/child session IDs, connection & ready state, viewer state, display size, and startup restoration status |
| `host.start` | `{"route":"full","connect":false,"hidden":true,"waitReady":false}` | CLI-local command: checks or launches `AlongDesk.exe` onto `WinSta0\Default` via an interactive scheduled task (escaping isolated desktops and Job Objects) |
| `worker.bridge` | `--allow-any-exe` / `--default-transport` / `--input-method` | CLI persistent stdio JSON-RPC bridge connecting Python/non-.NET callers to the Worker direct pipe |
| `inputMethod.list` | `{"sessionId":42}` | Lists keyboard layouts, TSF text services, and the active profile in the child session |
| `inputMethod.set` | `sessionId,id[,locked:true,scope:"session"\|"worker",clear:false]` | Activates or locks an input method (`"plainLayout"` loads US English on demand; `"none"` or `clear: true` unlocks) without pausing the Worker (requires no held inputs) |
| `viewer.get` / `viewer.set` | `mode:"normal"\|"pip"\|"ghost", opacity, clickThrough, crop, clearCrop, bounds, visible, topMost, takeover, relativeMouse, summonToCurrentDesktop` | Queries or switches viewer mode, transparent click-through HUD, region cropping, and human takeover |
| `viewer.benchmark` | `fps?, modes?` | [Compare previews](#viewer-benchmark) on a visible, idle session. Allow 75 seconds for the CLI call. |
| `profile.list` / `profile.delete` | `{"name":"..."}` | Lists or deletes isolated per-app profile directories created via `profileName` |
| `session.connect` | `[route, fullAudioMode, password, remember:true, prompt:true, clearSavedPassword:false]` | Creates or reconnects the child session (blank local passwords on RDP only, DPAPI-saved credentials, and Microsoft accounts) |
| `settings.get` | `{}` | Current settings, config path, load errors, and applied startup policy |
| `settings.set` | See below | Persists settings (`startupPolicy` applies to subsequent newly created child sessions) |
| `session.disconnect` | `{"sessionId":42}` | Disconnects the viewer transport while leaving child-session programs running. Pass `{}` to cancel an attempt before a child ID is available. |
| `session.logoff` | `{"sessionId":42}` | Closes all programs in the session. Include `sessionGeneration` from `session.status` to reject a reused session ID |
| `process.launch` | See below (optional `captureOutput:true`, `waitSeconds:1..45` to capture decoded `stdout`/`stderr`, `outputTruncated`, and `streamsComplete`) | Launches an executable in the child session and returns initial process identity, status, and optional output |
| `process.get` / `process.wait` | `processToken`; `wait` accepts `timeoutSeconds:1..90` | Queries or waits on a Host-tracked process without killing it on timeout |
| `worker.status` | `{}` | Active registered Worker, owning client, pause state, and `ownerAlive` |
| `worker.pause` / `worker.resume` / `worker.stop` | `{}` | Controls the registered Worker; stopping preserves child-session apps and session state |
| `application.list` | `{"sessionId":42}` | Snapshot of current-user child-session applications grouped by executable path (works while disconnected) |
| `application.terminate` | `{"sessionId":42,"application":<groupFromList>}` | Verifies process identity and terminates the selected child-session app group without touching main-desktop processes |
| `startup.restore` | `{}` | Restores suppressed login startup entries early or retries pending recovery (`busy` during initialization) |
| `host.quit` | `{}` | Disconnects RDP and exits. Returns `full_session_active` while Full is active |

Note: `42` is an example ID; disconnect, logoff, launch, and IME calls must pass the current `childSessionId` (`session_changed` on mismatch).

`inputMethod.list/set` return `{sessionId,activeId,selectedId,foregroundLayout,locked,methods:[{id,name,language,enabled,kind}]}`:
- `"plainLayout"` (or `"plain"`): selects an enabled plain US/Latin keyboard layout inside the child session, calling `LoadKeyboardLayoutW("00000409", KLF_ACTIVATE)` inside the child session on demand without modifying main-desktop or registry defaults.
- `"none"` (or `clear: true`): releases the IME keeper lock (`selectedId: null`, `locked: false`).
- When locked (`locked: true` by default when an ID is given), the child-session helper re-verifies foreground window layout every 400 ms and before each RDP keystroke ([TSF ActivateProfile](https://learn.microsoft.com/en-us/windows/win32/api/msctf/nf-msctf-itfinputprocessorprofilemgr-activateprofile), [GetKeyboardLayout](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getkeyboardlayout)); `scope: "worker"` unlocks automatically when that Worker exits.

Key `session.status` fields:

| Field | Meaning |
| --- | --- |
| `instanceId` | Host run instance ID; changes on Host restart (invalidating prior message/event cursors) |
| `hostProcessId` / `hostSessionId` | Host PID and main Windows session ID |
| `hostDesktop` / `hostDesktopInteractive` | Host thread desktop name (`"Default"` / `true` normally; `false` on isolated desktops such as `exebox-*`) |
| `childSessionId` | Active child session ID, or `null` when none exists |
| `state` | `disconnected`, `connecting`, `initializing`, `ready`, or `error` |
| `connected` / `ready` | `connected` indicates RDP transport state; `ready: true` means child login and startup settling are ready for launches |
| `visible` / `viewer` | Viewer visibility and `{mode,visible,fullScreen,topMost,opacity,clickThrough,takeoverActive,viewerProtected,bounds,crop}` |
| `auth` | Redacted account authentication summary `{accountKind:"local"\|"microsoft"\|"domain",blankPassword,savedCredential,passwordlessRestricted}` |
| `display` | Requested `width/height`, measured `actualWidth/actualHeight` and `smartSizing`. Full also reports `refreshHz`, `actualRefreshHz`, `modeMatched` and `pending`. Defer mismatch diagnosis while pending |
| `connectionFailure` | Most recent `route`, `stage`, `code` and optional `exitCode`, `win32Error`, `hResult`, `seatExitCode`. Refreshed on a new connection |
| `recoveryCode` / `recoveryDomain` | Pending recovery and affected component alongside `recoveryError` |
| `fullSessionActive` / `fullSignOutUncertain` | Full is active or sign-out is unconfirmed. Do not try a fallback |
| `fullAudioMode` / `appliedFullAudioMode` | Configured mode and actual mode of the current Full login. The latter is `null` without an applied login |
| `fullAudioRouter` | Cached `receiverReady`, `apoConnected`, `rebindRequired` and `muted` states. Unknown values are `null` |
| `startupPolicy` / `appliedStartupPolicy` | Configured policy (`normal` / `suppress`) for future new sessions vs. policy applied to this session (`null` when reconnecting) |
| `viewOnly` | Whether manual keyboard/mouse forwarding in the viewer window is blocked (does not block Workers) |
| `redirectAudio` / `enableAudioTap` | Speaker playback toggle and silent loopback tap toggle (once `enableAudioTap` is active after reconnect, toggling `redirectAudio` mutes/unmutes `AlongDesk.exe` live) |
| `fullAudioRebindRequired` | `true` when WinPcmFork needs a new routed login to follow the default output, `false` while bound to the default, `null` when unavailable |
| `appliedRedirectAudio` / `audioReconnectRequired` | Active connection audio state and whether reconnect is needed |
| `enableFrameBufferRedirection` / `frameBufferRedirection` | Saved preference and [FBR status for this connection](#rdp-frame-buffer-redirection) |
| `enableFrameStream` / `inputMethodPolicy` | Whether WGC shared-memory streaming is allowed and default IME policy for new child sessions (default `"preserve"`) |
| `language` | Host UI language (`zh-CN` or `en`) |
| `connectTimeoutSeconds` / `connectionStartedAt` / `connectionTimedOut` | Connection reminder threshold (`5..300` s, default `60`) and current timer state |
| `startupRestoreDue` / `startupSettling` | Scheduled UTC restoration time (90 s after `ready` on RDP, 45 s on Full) and whether suppressed startup entries are pending restoration |
| `settingsError` / `lastError` / `recoveryError` | Settings load error, latest runtime error, and startup restoration error |
| `latestEvent` | Latest state event sequence number |

`host.start` (`alongdeskctl.exe` local command) accepts optional `{"connect":true,"hidden":false,"waitReady":true,"timeoutSeconds":60,"viewOnly":false,"suppressStartup":true}`. If the Host is absent, the elevated CLI starts `AlongDesk.exe` on the main session's `WinSta0\Default` through Task Scheduler, outside isolated `exebox-*` desktops and CLI Job Objects.

With standard privileges, `host.start` first tries the existing per-user on-demand task and otherwise requests UAC approval. Starting a new Host with `allowIsolatedDesktop:true` requires an elevated caller. Use an elevated CLI for `audioPlugin.status` and full diagnostic coverage. Local audio setup and the Full support probe launch administrator tools.

Example `process.launch` request:

```json
{
  "sessionId": 42,
  "executable": "C:\\Windows\\System32\\notepad.exe",
  "arguments": "",
  "workingDirectory": "C:\\Windows",
  "profileName": "work-notepad",
  "profileRedirectTemp": true,
  "redirectUserProfile": false
}
```

When `profileName` (`1..64` `[A-Za-z0-9._-]` characters) is supplied and `allowProfileIsolation: true` is enabled on the Host, AlongDesk creates dedicated `AppData\Roaming`, `AppData\Local`, `AppData\LocalLow`, `Temp`, and `UserProfile` folders under `%LOCALAPPDATA%\AlongDesk\profiles\<profileName>` and injects `APPDATA`, `LOCALAPPDATA`, `TEMP`/`TMP`, `ALONGDESK_PROFILE` (and optional `USERPROFILE`) into the launched process so single-account apps can run isolated side-by-side profiles. Manage profiles with `profile.list` and `profile.delete`.

`executable` is an EXE path (environment variables expanded, absolute paths preferred) and `arguments` is passed verbatim to Win32 process creation without shell evaluation. External applications default to standard privileges. Pass `elevated:true` to request administrator privileges, including in `computer.act` step parameters. The bundled DemoApp requires `elevated:true`. A launch accepts per-process `environment` overrides. Responses return `processToken`, `processId`, `processStartedAt`, `sessionId`, `state`, `exitCode`, and `accepted: true` (`applicationReady: false` indicates UI readiness must be observed separately). Cancelling before submission returns `operation_cancelled`. An uncertain post-submission outcome returns `launch_unconfirmed` (inspect `application.list` before retrying).

### Cross-Session Instance Conflict and Application Management

- `process.launch` checks by default whether the same executable path is already running in another interactive session of the same Windows user and returns `application_conflict` if found; pass `allowExistingInstance: true` when multi-instance execution is intended (for example with `profileName` or browser `--user-data-dir`).
- `application.list` returns `applications` grouped by executable path (`name`, `executable`, `processes:[{processId,processStartedAt}]`, `otherSessions`), excluding Session 0, Windows system binaries, the Host, and Workers.
- `application.terminate` (main session only) accepts `sessionId` and an entire group from `application.list`, re-verifies session ID, PID, start timestamp, path, and user account before terminating each process, and reports `terminatedProcessIds`, `skippedProcessIds`, and `failedProcessIds`. Use `session.logoff` to close the entire child desktop.

## Display and Settings RPCs

### Persistent Settings and Session Wait

Pass any subset of fields to `settings.set` (omitted fields keep their current values):

```json
{
  "sessionRoute": "rdp",
  "fullRefreshHz": 144,
  "fullCaptureMode": "auto",
  "fullAudioMode": "relay",
  "fullKeepAudio": false,
  "fullRecoverAudioOnExit": true,
  "startupPolicy": "normal",
  "viewOnly": false,
  "connectTimeoutSeconds": 60,
  "redirectClipboard": false,
  "redirectAudio": false,
  "enableFrameBufferRedirection": null,
  "gpuPreview": false,
  "gpuPreviewMode": "wgc",
  "rdpRefreshHz": 0,
  "rdpFrameIntervalMs": 0,
  "language": "en",
  "desktopWidth": 1920,
  "desktopHeight": 1080,
  "smartSizing": true,
  "inputMethodPolicy": "preserve",
  "defaultViewerMode": "normal",
  "ghostOpacityPercent": 78,
  "enableTakeoverHotkey": false,
  "takeoverHotkey": "Ctrl+Shift+Space",
  "allowUnrestrictedWorker": true,
  "enableFrameStream": true,
  "allowProfileIsolation": true,
  "enableFlightRecorder": false,
  "flightRecorderCapacity": 32,
  "enableAudioTap": false,
  "enableOnDemandLaunch": true
}
```

Field notes:
- `inputMethodPolicy`: `"preserve"` (default), `"plainLayout"` (lock US English layout on newly connected child sessions), or an explicit IME profile ID.
- `defaultViewerMode` / `ghostOpacityPercent`: `"normal"`, `"pip"`, or `"ghost"` with opacity `20..100`.
- `enableTakeoverHotkey` / `takeoverHotkey`: optional global takeover shortcut (`enableTakeoverHotkey` defaults to `false`; presets `"Ctrl+Shift+Space"`, `"Ctrl+Alt+Space"`, or `"Ctrl+Shift+F12"`) that pauses the active Worker, shows the viewer, and enables manual input.
- `allowUnrestrictedWorker`: permits `--allow-any-exe` Workers.
- `enableFrameStream` / `allowProfileIsolation`: enables WGC shared-memory streaming and `profileName` directory isolation.
- `enableFlightRecorder` / `flightRecorderCapacity`: enables the Worker flight recorder by default with ring capacity `8..128`.
- `enableAudioTap`: once enabled and reconnected, keeps RDP `AudioRedirectionMode=0` so `audio.sample` can capture child-session loopback audio while automatically muting `AlongDesk.exe` on the main desktop whenever `redirectAudio: false` (allowing live mute/unmute toggles thereafter without reconnecting).
- `enableOnDemandLaunch` defaults to `true` and maintains the per-user task `AlongDesk-OnDemand-<SID>` without a logon trigger. Setting it to `false` deletes the task immediately.
- `clearSavedPassword` (optional action flag): passing `true` deletes the user's saved DPAPI child-session credential (`session-credential.dat`).
- `language`: `"zh-CN"` or `"en"`, updating Host UI chrome immediately without reconnecting; callers should always match stable `error.code` strings.
- `redirectClipboard` / `redirectAudio`: both default to `false` and apply on the next connection (when `enableAudioTap` is off, changing audio requires disconnecting until `connected: false` and reconnecting; see [Usage Guide](usage.md) and [AudioRedirectionMode](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings5-audioredirectionmode)).
- `virtualDesktopSummon`: when supported, `viewer.show`, takeover hotkeys, and `viewer.set` (`visible: true`) move the viewer window onto the active `Win+Tab` virtual desktop (`ghost` click-through mode uses non-activating display); pass `summonToCurrentDesktop: false` to suppress per call.
- `desktopWidth` / `desktopHeight`: default `1920×1080` (`640..8192` × `480..8192`), `smartSizing` default `true`; saving new dimensions on a ready session resizes dynamically via [IMsRdpClient9.UpdateSessionDisplaySettings](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclient9).
- `alongdeskctl session.wait --timeout 60`: CLI polling helper (optionally binding expected `instanceId` and `sessionId`) without creating sessions.

### Viewer benchmark

From the main session run `alongdeskctl.exe viewer.benchmark --params '{"fps":144}' --timeout 75` on an idle connected desktop. Optional `fps` accepts 60, 120, 144 (default), 240 or 333. Optional `modes` takes a nonempty array of distinct names, defaulting on RDP to `["rdp","wgc","dxgi","dxgiSync","eco"]`. Full compares `wgc`, `dxgi` and `dxgiSync`, filters out `rdp` and `eco` and returns null for RemoteFX counters. Each mode gets three seconds after warmup on the same connection, resolution, FBR and interval. Check `session.status.preview.benchmarkMode` for progress. Hide the viewer to cancel. Keep the smart-sized viewer visible, opaque, uncropped and unobstructed. End automation and manual takeover first. The scrolling pattern runs in temporary view-only mode. The original preview returns afterwards without saving settings.

The report includes the target rate, child Hz, connection preferences and both sizes. Each `results` row reports source submissions in `sourceFps`, distinct matched desktop frames in `visibleFps`, submission-to-composition times in `medianMs` and `p95Ms`, and coalesced desktop updates in `missed`. Only the marker strip is sampled. No screenshot is saved. Obstruction, sampling errors and fallback populate `error` and keep the row visible without using its measurements.

`rdpInputFps`, `rdpOutputFps` and `serverSkippedFps` are RemoteFX graphics input, output and server-side skips per second. Graphics input is unrelated to keyboard and mouse events. Unavailable or ambiguous counters are null. `cpuPercent` is total CPU usage and `gpuPercent` measures the busiest GPU engine, including the test and other applications. `highestVisibleFps` and `lowestP95Ms` report the highest visible rate and lowest P95 latency across all valid rows, including eco. Each is null when no value is available. There is no FPS cutoff. The viewer marks all ties. The legacy `recommended` field remains present with a value of `null`. Use `settings.set` to explicitly apply a choice.

### GPU preview and frame interval

`settings.set` accepts optional `gpuPreview` (boolean, live), `rdpRefreshHz` (integer, `0` for system default or any positive `Hz`), and legacy `rdpFrameIntervalMs` (non-negative integer, `0` for system default). Specifying a positive `rdpRefreshHz` temporarily configures `DisplayRefreshRate` and `DWMFRAMEINTERVAL` (`max(1, 1000 / hz)` ms) on every connection and reconnection, restoring the original registry state afterward. Reattachment preserves desktop apps. Restart the automation Worker after reconnecting. Example request `{"gpuPreview":true,"rdpRefreshHz":144}`.

Switch live with `settings.set {"gpuPreview":true,"gpuPreviewMode":"eco","viewOnly":true}`. Select `wgc` (default), `dxgi` (immediate), `dxgiSync` (synchronized) or `eco` (view-only WGC power saving). Only `eco` requests a native graphics pause, with view-only enabled, no Worker, no takeover and all input released. The child can lose focus and preview can slow down. Leaving this state requests a resume.

`settings.get`, `settings.set` and `session.status` return `result.preview`. Inspect `gpuRequested`, `gpuPreviewMode`, `path` (`rdp`, `gpu` or `none`), `activeMode` (null before the first frame and on native RDP), `starting`, `fallback` and `inputReleased`. The `rdpPauseRequested` field records the request only. Measure RDP output to confirm suppression. On RDP, DXGI errors trigger a WGC attempt. Hiding stops capture. GPU preview supports ghost, crop and 1:1 sizing. Events include `preview.started`, `preview.dxgiFailed` and `preview.fallback`.

`presentedFrames` counts submissions for this GPU viewer. `refreshHz` reports the child display frequency. Measure distinct visible frames separately. `rdpFrameIntervalMs` is the preference. `interval` includes `state` (idle/default/requested/fallback), `requested`, `held` for pending restoration and `error`. See [measurements](rdp-child-session.md).

`preview.pacing` is available while the active RDP path is standard GPU WGC in an opaque, non-ghost viewer, including fallback to WGC. It is null on other paths. The Host chooses automatically without changing settings.

| Field | Meaning |
| --- | --- |
| `monitorHz` | Refresh rate of the monitor containing the viewer. Unknown values produce null and immediate submission. |
| `mode` | `synchronized` follows display refresh with a one-frame queue limit. `immediate` submits without asking for a refresh wait. |
| `submittedFps` | Successful submissions per second during the last sampling window of about half a second. Null until measured. Repeated content can count more than once. |

### RDP frame buffer redirection

On this build, check for `result.frameBufferRedirection` in `session.status` before changing the preference. An older Host may ignore unknown fields. Pass one of the following values from the main session. Omission preserves the saved value. Strings and numbers are invalid.

| `settings.set` parameters | Next connection |
| --- | --- |
| `{"enableFrameBufferRedirection":null}` | System default. Also used for legacy settings files. No optional property access. |
| `{"enableFrameBufferRedirection":true}` | Ask the RDP control to enable redirection. |
| `{"enableFrameBufferRedirection":false}` | Explicitly request that the control disable it. |

`settings.get` and `settings.set` return the preference under `result.settings.enableFrameBufferRedirection`. In `session.status` it appears as `result.enableFrameBufferRedirection`. All three return a `result.frameBufferRedirection` object. The Host also includes it in `host.capabilities` under `session` and in the `transport.connected` event data. Check again at `ready` for the final readback.

```json
{"state":"verified","requested":true,"applied":true,"reconnectRequired":true}
```

Here the current connection requested and read back `true`, then the preference changed. `reconnectRequired` compares the saved preference with the request captured for the current attempt. It does not signal a failed request or initiate a reconnect. `requested` can be null for default or idle. `applied` is the boolean read after connection, or null when unavailable.

| `state` | Meaning |
| --- | --- |
| `idle` | No current attempt to report. Disconnect and error clear the previous status. |
| `default` | No override requested. |
| `unavailable` | Initial read failed or returned a non-boolean. The Host skips the write. |
| `fallback` | The write failed or could not be confirmed before connection. The Host uses a fresh control with defaults. |
| `pending` | The pre-connection read matched. Waiting for a connected readback. |
| `verified` | Readback matches the request. |
| `mismatch` | Readback differs. See `applied` for the reported value. |
| `unknown` | Connected readback failed or returned a non-boolean. |

Readback describes a control property. Actual frame delivery, performance and display artifacts need separate measurement. The Host keeps an established connection on mismatch or unknown status. It never retries login for FBR. See [viewer instructions](usage.md#rdp-frame-buffer-redirection) and [verification scope](rdp-child-session.md).

### Viewer Window and Dynamic Display Sizing

| Method | Parameters | Behavior |
| --- | --- | --- |
| `viewer.get` | `{}` | Queries viewer `mode`, visibility, topmost state, opacity, click-through, `crop`, `bounds`, virtual desktop status, and takeover state |
| `viewer.set` | `mode:"normal"\|"pip"\|"ghost"`, `visible`, `summonToCurrentDesktop`, `topMost`, `opacity:0.2..1.0`, `clickThrough`, `bounds`, `crop`, `clearCrop`, `takeover`, `relativeMouse` | Switches between standard window, topmost PiP window, or borderless click-through ghost HUD (`WS_EX_LAYERED \| WS_EX_TRANSPARENT`), with region cropping and `takeover: true/false` |
| `viewer.show` | `{}` | Shows and activates the viewer window for manual interaction |
| `viewer.hide` | `{}` | Hides the viewer window while keeping the child session connected in the background (do not send external `WM_CLOSE`, use the viewer methods instead) |
| `display.set` | `{"smartSizing":true}` or `{"width":2560,"height":1440,"live":true}` | Updates viewer scaling, or sets next-connection / live (`live: true`) child-session pixel dimensions |

## State Events (`event.read`)

Pass `{"after":0,"waitMs":5000}` to `event.read` to receive `instanceId`, `events`, `next`, `latest`, `truncated`, and `timedOut`, feeding `next` back as `after` on subsequent polls. The Host retains the latest `128` events in memory (returning up to `32` per call, `waitMs` `0..25000`).

Event types: `session.state`, `session.changed`, `session.wait_timeout`, `settings.changed`, `transport.connected`, `transport.disconnected`, `display.requested`, `display.changed`, `preview.started`, `preview.fallback`, `viewer.shown`, `viewer.hidden`, `viewer.changed`, `takeover.changed`, `inputMethod.changed`, `audio.muted`, `profile.deleted`, `process.launch_requested`, `startup.active`, `startup.restored`, `startup.restore_failed`, `windows.session_changed`.

## Bidirectional Messaging (`message.send / receive / ack`)

Main and child sessions can exchange JSON payloads over named channels (`"to": "child"` from main, `"to": "main"` from child):

```json
{
  "to": "child",
  "channel": "report-run-001",
  "payload": {"kind":"task","jobId":"job-001","inputPath":"C:\\Work\\input.csv"}
}
```

Recipients call `message.receive` (`{"channel":"report-run-001","waitMs":1000}`) and delete processed items via `message.ack` (`{"channel":"report-run-001","ids":["<id>"]}`). The regular queue holds up to `256` messages (plus `32` reserved `control: true` Worker control slots), returning up to `8` per call with `16384`-character max payloads and a 2-minute TTL; pass large images or bulk artifacts by file path across the shared filesystem.

## Python Integration Example and Common Error Codes

Requires Python 3.10+; drop `examples/alongdesk_client.py` next to your script:

```python
from alongdesk_client import AlongDeskClient, AlongDeskWorkerBridge, AlongDeskFrameReader

# 1. One-shot Host RPC (wake Host on WinSta0\Default and connect child session)
desktop = AlongDeskClient(r"D:\AlongDesk\alongdeskctl.exe", host_session=1)
desktop.call("host.start", hidden=False, connect=True, waitReady=True)

# 2. Persistent worker.bridge session (connects directly to Worker 1-hop named pipe)
with AlongDeskWorkerBridge(
    r"D:\AlongDesk\alongdeskctl.exe",
    host_session=1,
    allow_any_exe=True,
    default_transport="rdp",
    input_method="plainLayout",
) as bridge:
    bridge.call("worker.start")
    windows = bridge.call("window.list")
    bridge.call("window.select", windowId=windows["windows"][0]["windowId"])
    cap = bridge.call("window.capture")
    bridge.call("input.press", key="A", transport="rdp")
```

Pair `frame.start` with `AlongDeskFrameReader` for zero-copy high-FPS frame reads. For full C# examples see [Client Quickstart](client-quickstart.md).

Common error codes: `host_not_running`, `host_desktop_isolated`, `not_ready`, `session_changed`, `no_session`, `parent_only`, `wrong_session`, `busy`, `recovery_required`, `profile_disabled`, `profile_in_use`, `queue_full`, `live_resize_required`, `invalid_request`, `access_denied`, `timeout`, `operation_failed`. Missing Host pipes fail fast with `host_not_running` (`access_denied` on account/ACL mismatch), whereas `timeout` indicates an established RPC exceeded the wait deadline.
