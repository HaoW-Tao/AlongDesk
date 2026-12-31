# Worker and Client SDK Interface

**English** · [简体中文](executor-interface.zh-CN.md) · [README](../README.md) · [Host RPC & CLI](interfaces.md) · [Input Reference](input.md)

### Route and input receipts

Pick `route` at `host.start`, `session.connect` or `computer.open`. The same Worker uses `sessionRoute` on both desktops. `worker.status.inputTransports` describes the effective transport. For `transport:"rdp"` on Full, require `effectiveTransport:"sendInput"` and inspect `receipt.sequence`, `executed`, `heldKeys`, `heldButtons`, `errorCode` and `inputReleased`. A partial batch requires observation before another action. Hiding the viewer leaves the Worker connected.

Use `left/right/middle/x1/x2` and `horizontal:true` for side scrolling. Coordinates refer to the capture. Viewer bars and cropping never adjust Worker coordinates. `viewer.set {"relativeMouse":true}` is for human takeover (Ctrl+Alt+M, Esc to exit). Worker relative motion uses `input.move` with `mode:"relative"`.

Applies to AlongDesk 1.0.1 (protocol `0.9`). The Host, Worker, Client SDK, CLI bridge, and built-in `alongdesk-mcp.exe` are part of the core runtime. For keyboard/mouse transports and IME locking see [Input Reference](input.md); for agent workflows see [SKILL.md](../SKILL.md) and [Managed Agent Protocol](computer-agent.md).

Both routes expose the same Worker methods. `worker.status` reports `sessionRoute` and `inputTransports.effectiveRdp`. On Full, `transport:"rdp"` and `defaultTransport:"rdp"` use the authenticated Seat and report `effectiveTransport:"sendInput"`. Hiding the viewer leaves automation active. Disconnecting ends the Worker connection.

## Responsibilities and Entrypoints

| Capability | Owner | Entrypoint |
| --- | --- | --- |
| Child session, viewer window, profile isolation, process launch, messaging | Host | `alongdeskctl` or same-user named pipe JSON |
| Bidirectional clipboard redirection | Host RDP control | `redirectClipboard` in `settings.get/set` |
| Windows, screenshots, MMF video stream, keyboard/mouse, UIA, flight recorder, audio tap | Worker | Direct 1-hop pipe `AlongDesk-Worker-<SID>-<workerId>` (falls back to Host `message.*` relay) |
| Handshake, bounded waiting, cancellation/stop, result & PNG reading | `AlongDesk.Client` | Public single-assembly C# library |
| Persistent stdio bridge & built-in MCP / Computer Use | `alongdeskctl worker.bridge` / `alongdesk-mcp.exe` | Standalone bundled executables with zero external package dependencies |

For Host methods see [CLI and Host JSON Interface](interfaces.md). Changing `redirectClipboard` applies on the next connection (`appliedRedirectClipboard`, `clipboardReconnectRequired`). `input.type` injects Unicode directly without overwriting the clipboard.

## Direct Worker Protocol

Agents that spawn a fresh CLI process per step should use the [Managed Agent Protocol](computer-agent.md), where the Host retains task state across invocations. Only that path passes `--managed-computer`, handshakes with `ready.managedComputer` and caller process identity, validates window/focus/DPI/popup/element/lease state at execution time, and includes `dispatch` on errors. Direct SDK and `worker.bridge` callers use the standard Worker protocol below. Both modes share the single active Worker slot per child session and cannot transfer bindings between paths.

Direct action and control pipes drain their own responses independently. If a caller cancels a local wait, unread lines are buffered and matched by request ID before the next send; desynchronized pipes are closed rather than retried blindly.

1. Call `session.status` to obtain `instanceId`, `hostSessionId`, and `childSessionId`, and verify `ready: true`.
2. Generate a 32-digit hex GUID (`N` format) as `workerId`. The channel name is `alongdesk-<workerId>` (`Protocol.WorkerChannelPrefix`).
3. Set `elevated:true` in Host `process.launch` to start `alongdesk-worker.exe` inside the child session with the following command line.

~~~text
alongdesk-worker.exe --host-session <main> --session <child> --instance <instanceId> --channel alongdesk-<workerId> --owner-process <clientPid> --owner-started <clientStartUtcTicks> [--allow-exe <absoluteExePath> | --allow-any-exe] [--default-transport sendInput|rdp] [--flight-recorder] [--flight-recorder-capacity 8..128]
~~~

Pass repeatable `--allow-exe` flags or `--allow-any-exe` (requires Host `allowUnrestrictedWorker: true`). In addition to joining the Host relay, the Worker opens a 1-hop bidirectional named pipe `AlongDesk-Worker-<SID>-<workerId>` (up to 4 concurrent client connections, separated Action and Control lanes, optional inline `imageBase64` without disk writes) and advertises `directPipe` in its `kind: "ready"` handshake. `AlongDesk.Client` and `alongdeskctl worker.bridge` connect to `directPipe` automatically and fall back to `message.*` relay when absent.

4. When using the Host `message.send` relay, wrap Worker requests as follows:

~~~json
{
  "to": "child",
  "channel": "alongdesk-<workerId>",
  "payload": {
    "id": "<new32HexGuid>",
    "workerId": "<workerId>",
    "instanceId": "<instanceId>",
    "sessionId": 5,
    "method": "window.list",
    "params": {},
    "deadline": "<ISO8601UtcWithin120Seconds>"
  }
}
~~~

Pause, resume, status, cancel, and stop messages pass `control: true` on the outer `message.send` envelope so they use reserved control queue capacity. Replies arrive on `alongdesk-<workerId>-<commandId>` (`{id, ok, result, error}`), read via `message.receive` (`waitMs: 1000`) and acknowledged via `message.ack`. Check the sending session and `payload.id`. Commands are acknowledged before execution and never replayed automatically.

5. Typical sequence: list or wait for windows → `window.select` → `window.capture` → send input referencing `captureId` → observe again to verify.

Use the same build for the Host, Worker and clients. The Host and Worker require administrator privileges. The CLI (including `worker.bridge`) and MCP server inherit the caller’s privileges. External applications launched through `process.launch` default to standard privileges. Pass `elevated:true` to request administrator privileges or to run the bundled DemoApp. The Worker enforces its executable allowlist and queries only `processToken` handles it launched.

## Worker Methods

| Method | Parameters | Result and Semantics |
| --- | --- | --- |
| `window.list` | Optional `processId`, `titleContains`, `maxResults` (`1..128`, default `32`) | Up to `maxResults` allowed visible windows plus `truncated` |
| `window.wait` | `processId` or `titleContains`; optional `maxResults`, `timeoutSeconds` (`1..90`), `requireForeground` | Waits for a matching visible window (`requireForeground: true` requires foreground focus and anchors the receiver inside managed batches) |
| `window.select` | `windowId` | Commits the selection only after verifying the target is in the foreground and restored |
| `window.get` | `{}` | Actual `bounds`, `state`, title, process info, and foreground state of the selected window |
| `window.set` | `bounds:{x,y,width,height}` and/or `state:"normal"\|"minimized"\|"maximized"` | Returns actual `window` and `applied`; invalidates prior capture and element IDs |
| `window.capture` | `source:"screen"\|"window"\|"desktop"` (default `screen`); optional `crop`, `maxWidth`, `maxHeight`, `returnImageBase64`, `writeFile` | Single-pass crop/downscale/PNG encode in Worker (returns physical source `width/height` and delivered `imageWidth/imageHeight`), `captureId`, `imageOrigin`, `window`, `capturedAt` |
| `frame.start / status / stop` | `source:"client"\|"window"`, `maxFps:1..120` | Starts, queries, or stops the zero-copy double-buffered WGC shared-memory stream (`Global\AlongDesk-Frame-<SID>-<workerId>`) |
| `recorder.status / set / clear / export` | `enabled`, `capacity` (`8..128`), `outputPath`, `overwrite` | Controls the action flight recorder and exports a ZIP with `manifest.json`, `frames/*.jpg`, and standalone `viewer.html` |
| `audio.status / sample` | `durationMs:50..5000`, `includeWavBase64` | Queries and silently samples child-session loopback audio (peak, RMS, 3-band energy, and optional WAV) |
| `element.list` | `includeDocumentText` (default `false`), `filter:"interactive"\|"all"`, `maxNodes` (`1..128`), `maxDepth` (`0..16`) | Batch-cached UIA tree of the selected window with `elementId/parentId`, control type, name, value, state, screen-pixel `bounds`, `truncated/complete/reason`, `focusedElement`, `selectedText`, and optional `documentText` |
| `element.get` | `elementId` | Re-queries live attributes of a registered element in the selected window without invoking actions |
| `element.find` | `selector`, `maxNodes` (`1..4096`, default `4096`), `maxDepth` (`0..16`, default `16`) | Returns the unique matching `ElementInfo`; returns `element_not_found`, `ambiguous_element`, or `element_search_incomplete` otherwise |
| `element.check` | `selector`, optional `check`, `windowId`, `maxNodes`, `maxDepth` | Non-destructive read-only predicate check (preserves existing element IDs, compares full untruncated attributes and ancestors), returning `{matched,complete,matchCount,reason}` |
| `element.wait` | Same as `find`; `timeoutSeconds` (`1..90`, default `15`) | Polls until matched; preserves active element references inside managed batches when `_keepManagedObservation: true` |
| `element.invoke` | `elementId` | Invokes `InvokePattern` |
| `element.setValue` | `elementId`, `value` (up to `4000` chars, no NUL) | Sets text via `ValuePattern` (for `ComboBox`, also matches and selects an option by display text); rejects read-only controls |
| `element.toggle` | `elementId` | Toggles once via `TogglePattern` (check `toggleState` first) |
| `element.select` | `elementId` | Selects an item via `SelectionItemPattern` |
| `element.expand / collapse` | `elementId` | Expands or collapses combo boxes, tree items, or disclosure panels via `ExpandCollapsePattern` (tree nodes report `expandState`) |
| `input.click` | `captureId,x,y`; optional `button:left/right/middle/x1/x2`, `count:1..12`, `durationMs`, `transport` | Injects mouse clicks |
| `input.hover` | `captureId,x,y`; `durationMs` (`0..5000`, default `600`) | Moves to `(x,y)` and waits without clicking |
| `input.type` | `text` (up to `4000` chars); optional `captureId`, `keepCapture`, `intervalMs` | Unicode text injection (batched chunks when `intervalMs == 0`); verifies selected window foreground focus when `captureId` is omitted |
| `input.press` | `key` or `scanCode/extended`; optional `captureId`, `keepCapture`, `mode`, `transport`, `durationMs`, `repeatCount`, `intervalMs` | Presses a single key or up to 4-key chord while preserving held modifiers |
| `input.keyDown / keyUp` | `key` or `scanCode/extended`; `down` accepts `captureId`, `keepCapture`, `mode`, `transport`, `repeat` | Holds or releases a key across calls; `keyUp` only releases keys held by this Worker |
| `input.mouseDown / mouseUp` | `button`; `down` requires `captureId,x,y,transport` | Holds or releases a mouse button across calls; `mouseUp` requires no capture |
| `input.move` | `captureId`; `x,y` or `path`; `durationMs`, `transport` (or relative `mode:"relative",dx,dy`) | Moves pointer without changing held state |
| `input.scroll` | `captureId,x,y,delta`; optional `horizontal`, `count`, `intervalMs`, `transport` | `+120` scrolls one wheel notch up (or right when `horizontal: true`) |
| `input.drag` | `captureId,x,y`; `endX,endY` or `path`; `durationMs` (`0..5000`), `button`, `transport` | Presses at start, drags along path, and releases |
| `process.launch` | Allowed `executable`; optional `arguments`, `workingDirectory`, `environment`, `elevated` | Launches process and returns `processToken`, initial PID, and `processStartedAt` |
| `process.get` | `processToken` | Returns `running/exited/unknown` and exit code (does not accept arbitrary PIDs) |
| `process.wait` | `processToken`; `timeoutSeconds` (`1..90`, default `15`) | Waits for exit; returns `timedOut: true` on timeout without killing the process |
| `clipboard.get` | Optional `expectedSequence` | Reads child-session Unicode text, `sequence`, `available`, and `truncated` |
| `clipboard.set` | `text`; optional `expectedSequence` | Writes Unicode text and returns new `sequence` (`clipboard_changed` on sequence mismatch) |
| `worker.status` | `{}` | Worker version, supported methods, state, `activeMethod`, `inputReleased`, WGC support, and limits |
| `worker.pause` | `{}` | Closes action gate, cancels in-flight work, and releases held inputs (`paused: true, inputReleased: true`) |
| `worker.resume` | `{}` | Reopens action gate and invalidates prior window/capture/element references without replaying cancelled actions |
| `worker.cancel` | `{}` | Cancels the currently running command over the control lane and releases held inputs while keeping the Worker alive |
| `worker.stop` | `{}` | Cancels active work, releases inputs, and stops the Worker while leaving apps, Host, and child session running |

## Core Mechanisms and 0.9 Extensions

### Zero-Copy WGC Shared-Memory Frame Stream (`frame.start / status / stop`)

Designed for high-frame-rate computer vision pipelines (OpenCV, YOLO, custom trackers). After selecting a target window, call `frame.start` (`{"source":"client"|"window","maxFps":30}`, cropping to client area by default). The Worker maps a double-buffered section `Global\AlongDesk-Frame-<SID>-<workerId>` ACL-restricted to the current user SID. `frame.status` returns `mappingName`, `totalBytes`, `width`, `height`, `stride`, `originX`, `originY`, and `sequence`:

| Byte Offset | Struct (`<8sIIIIIIiiQqQ`) | Field | Meaning |
| --- | --- | --- | --- |
| `0..8` | `char[8]` | `Magic` | Literal `"ADFRM001"` |
| `8..12` | `uint32` | `Version` | `1` |
| `12..16` | `uint32` | `Flags` | `bit0` = running, `bit1` = client-area crop |
| `16..28` | `uint32 × 3` | `Width / Height / Stride` | Frame dimensions and bytes per row (`Width * 4`) |
| `28..32` | `uint32` | `ActiveSlot` | Complete readable slot `0` or `1`; pixel offset `64 + ActiveSlot * SlotCapacityBytes` |
| `32..40` | `int32 × 2` | `OriginX / OriginY` | Child-session screen pixel origin of the top-left corner |
| `40..48` | `uint64` | `Sequence` | Incremented after writing a slot and flipping `ActiveSlot`; matching pre/post reads guarantee tear-free frames |
| `48..56` | `int64` | `TimestampUtcTicks` | Frame write timestamp in UTC ticks |
| `56..64` | `uint64` | `SlotCapacityBytes` | Capacity in bytes of each frame slot |

In Python, `AlongDeskFrameReader(mapping_name, total_bytes).read_latest()` in `examples/alongdesk_client.py` reads the BGRA buffer directly so `numpy.frombuffer(..., dtype=np.uint8).reshape((h, w, 4))` can consume frames without copying.

### Action Flight Recorder (`recorder.status / set / clear / export`)

Disabled by default (enable via Host `enableFlightRecorder`, Worker `--flight-recorder`, or runtime `recorder.set` with ring capacity `8..128`, default `32`). Records per-step timestamps, latency, outcome, window bounds, pointer coordinates, and compressed JPEG thumbnails while redacting `clipboard.set` payloads. `recorder.export` (`{"outputPath":"...zip","overwrite":true}`) writes a self-contained ZIP containing `manifest.json`, `frames/step-*.jpg`, and an offline `viewer.html` timeline.

### Silent Child-Session Audio Tap (`audio.status / sample`)

Enable `enableAudioTap: true` on the Host and reconnect once so the child session exposes an active audio playback endpoint; when `redirectAudio: false`, the Host mutes `AlongDesk.exe` locally via `ProcessAudioMute` (toggling `redirectAudio` thereafter mutes/unmutes live without reconnecting). `audio.status` reports endpoint format; `audio.sample` (`{"durationMs":250,"includeWavBase64":false}`) captures CoreAudio WASAPI loopback samples inside the child session and returns `silent`, `peak`, `rms`, `dbFs`, `lowBandEnergy`, `midBandEnergy`, `highBandEnergy`, and optional base64 PCM WAV data.

### Human Takeover

Takeover flow: `worker.pause` → verify `paused: true, inputReleased: true` → Host `viewer.show` (disable `viewOnly` if enabled) → manual user interaction → `worker.resume` → re-select window and capture a fresh observation.

Worker states are `ready`, `busy`, `pausing`, `paused`, and `release_failed`. Pausing closes the action gate and waits up to 5 seconds for in-flight work. A timeout returns `pause_unconfirmed`. An unverified release returns `input_release_unconfirmed`. While paused, regular methods return `worker_paused` while `status/resume/pause/stop` remain available on the independent control lane. Cancellation, pause, stop, client exit and action errors release held inputs, except that a failed `window.select` or `window.capture` leaves existing holds alone.

### Process Tracking and Environment

Launch cancellation propagates from Worker to Host: cancelling before submission aborts startup cleanly, whereas cancelling after submission registers the created process and returns `cancellationRequested: true` (`launch_unconfirmed` if outcome is uncertain—check Host `application.list` before retrying). The Host tracks up to 128 process records using live process handles and start timestamps so recycled PIDs never collide; stopping a Worker leaves launched applications running. `environment` is a per-launch map of string or `null` overrides (`null` removes a variable for that child process) without altering user or system environment variables.

### Windows and UI Automation

- `window.select` and `window.capture` never inject keyboard or mouse events. A failed selection retains the Worker's previous selection, capture and UIA references. Check the actual foreground before continuing. Normal focus, geometry and expiry checks still apply.
- For `focus_not_acquired` or a capture-time `focus_changed`, inspect `error.details` (`ApiException.Details` in C#). It reports `stage`, `anchorFocused` and snapshots of `target` and `foreground` with `hwnd`, `pid`, `className`, `ownerHwnd`, `enabled` and `minimized`. Handles are hexadecimal strings. An empty foreground has `hwnd: "0"` and `pid: 0`.
- `window.get/set` operate on the currently selected window using child-session screen pixels (`width/height` `64..16384`, `x/y` `-32768..32768`, intersecting the child desktop). Pass `state: "normal"` explicitly when resizing minimized or maximized windows.
- UIA queries prefetch the selected window's Control View via `IUIAutomationCacheRequest` (`TreeScope_Element | TreeScope_Children`), supporting cross-process child hosts within the same child session (such as WebView2, XAML Islands, and common file dialogs; when `--allow-exe` is configured, UIA writes also verify the owning executable of cross-process child controls). Per-provider timeout is 1 second with a 5-second total query budget.
- `filter: "interactive"` scans up to 4096 nodes and returns up to 128 interactive nodes (max depth 16), distinguishing display truncation (`truncated`) from exhaustive negative evidence (`complete`). Password fields redact name and value; `list/find` truncate `name`/`value` to `128`/`256` chars and `automationId`/`className` to `96`/`64` chars, while read-only `element.check` matches against full untruncated attributes and unpruned ancestors.
- `list/get/find/wait` return `supportedPatterns` (`Invoke`, `Value`, `Toggle`, `SelectionItem`, `ExpandCollapse`), `readOnly`, `toggleState`, `selected`, and `expandState`. Selectors match exact case-sensitive `automationId`, `name`, `controlType`, `className`, recursive `ancestor`, and zero-based `index` (`index` is not allowed inside `ancestor`).
- UIA write methods relocate elements in `O(1)` by native HWND or `RuntimeId`, verify process identity, `enabled`, and pattern availability, and clear capture/element references afterward. Missing patterns, disabled controls, and read-only controls return `pattern_not_supported`, `element_disabled`, and `element_read_only` without falling back to coordinate clicks.

### Clipboard

Unicode text only: `clipboard.set` accepts up to `4000` characters without NUL; `clipboard.get` truncates longer payloads with `truncated: true`. `expectedSequence` is checked while holding the window-station clipboard (`clipboard_changed` on mismatch, `clipboard_busy` after ~500 ms contention). When `redirectClipboard` is active on the Host connection, child-session writes also update the main-desktop clipboard.

## C# Public Client SDK

Reference `src/Client/AlongDesk.Client.csproj` or `sdk/AlongDesk.Client.dll` from the release archive to use `AlongDeskClient`, typed request/response models, and `ApiException.Code`. Runnable examples are in [Client Quickstart](client-quickstart.md).

`StartWorkerAsync` inspects Host state and completes the Worker handshake; `CallWorkerAsync` attaches the opaque `desktopId` binding automatically; `CallHostAsync` invokes Host JSON RPC methods; `DisposeAsync` and `StopWorkerAsync` stop the owned Worker while preserving running applications. `window.capture` populates both `WorkerResult.Result` and decoded PNG bytes in `WorkerResult.Image`.

## Capture, Input, and Lifecycle Boundaries

- Image coordinates are child-session PNG pixels, independent of main-desktop viewer scaling.
- Captures include same-process, same-thread owned popups/menus/tooltips (`imageOrigin`, `surfaces`), shading gaps between parent and popup gray (non-clickable) and marking tooltips `inputAllowed: false`. Modal dialogs blocking the parent return `modal_active`.
- `captureId` expires after at most 2 minutes and is consumed by default on each input; pass `keepCapture: true` to reuse it while window geometry and focus remain unchanged.
- `source: "screen"` uses `CopyFromScreen` (may show occluding windows); `source: "window"` captures an independent WGC frame (returns `capture_unsupported` / `capture_unavailable` when minimized or unsupported without silent fallback, and excludes owned popups—use `screen` or `desktop` for menus). Both modes enforce focus and live `WindowFromPoint` occlusion checks before input.
- `input.press` supports `F1..F24`, `KP_0..KP_9` / `NUMPAD_0..NUMPAD_9`, `KP_ENTER/ADD/SUBTRACT/MULTIPLY/DIVIDE/DECIMAL`, `CONTROL_L/R`, `ALT_L/R`, `SHIFT_L/R`, `WIN_L/R`, `PAGE_UP/DOWN`, `BACK_SPACE`, `MENU/APPS`, and named punctuation. For RDP scan-code input and IME locking see [Game Keys and Chinese IME Composition](input.md#4-game-keys-and-chinese-ime-composition).
- Each Worker processes one regular action at a time (`busy` on concurrent action calls) while control commands use a separate lane. The Worker exits automatically if the Host instance or child session changes.
- File-backed captures default to `%LOCALAPPDATA%\AlongDesk\captures\<channel>\capture.png` (capped at 16 MP / 24 MB; direct-pipe callers can pass `returnImageBase64: true, writeFile: false` to skip disk I/O). When transport outcome of a mutating command is uncertain, the client stops the Worker rather than risking duplicate input; cancelling a read-only wait/query sends `worker.cancel` to keep the Worker alive.

Common error codes: `app_not_allowed`, `wrong_session`, `session_changed`, `not_ready`, `busy`, `modal_active`, `focus_not_acquired`, `focus_changed`, `window_changed`, `window_occluded`, `stale_capture`, `input_busy`, `invalid_capture`, `timeout`, `worker_stopped`, `stop_unconfirmed`.
