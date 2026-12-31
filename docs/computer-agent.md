# Managed Agent Protocol (Operating the Child Desktop from the Main Session)

**English** · [简体中文](computer-agent.zh-CN.md) · [README](../README.md) · [MCP Guide](mcp-computer-use.md) · [Agent Runbook](../SKILL.md)

### Choosing a route and sending pointer actions

For a new task on Full, send `{"openRequestId":"edit-01","route":"full"}` to `computer.open`. Omit `route` to use the active Host selection. Check `computer.status.sessionRoute`. Use the observed image for coordinates, excluding viewer letterboxing. With a fresh observation, `input.press` sends a key, `input.click` accepts `button` values `left/right/middle/x1/x2`, and `input.scroll` accepts `horizontal:true` with a signed `delta`. Full delivers `transport:"rdp"` through Seat (`effectiveTransport:"sendInput"`). Check dispatch and release evidence before retrying. For human control, pause first. Only the human needs `viewer.set` with `relativeMouse:true` or Ctrl+Alt+M. Esc releases capture.

Applies to `computerProtocol: 1`. Run the bundled `alongdeskctl.exe` from the main Windows session (one command per step while the Host retains the task Worker, selected window, and latest observation across CLI invocations), or run `alongdesk-mcp.exe --toolset agent` over stdio MCP with identical JSON parameters and receipts.

`host.start`, `session.connect` and `computer.open` accept `"route":"rdp"` or `"route":"full"`. Omit it to keep the effective Host route (factory default `rdp`). Check `sessionRoute` in `session.status` or `computer.status`. If you get `session_route_busy`, leave the existing login intact. Ask the owner before signing out. Include `route` consistently when retrying the same `openRequestId`.

**Shortest path: discover capabilities → open task → list windows → select window → observe (tree or image) → act & verify → close task.** If a [Worker Bridge / C# SDK](executor-interface.md) or [classic MCP toolset](mcp-computer-use.md) is already driving the child desktop, stay on that channel rather than interrupting an active Worker.

## 1. Environment and Capability Discovery

`computer.describe.diagnostics` advertises local CLI commands, supported routes, languages and repair actions. It adds no MCP tools. On failure, use the optional `diagnosticCode` and `diagnosticStage` and run `alongdeskctl diagnostic.check`. Explain the cause, scope, consequences and rollback from the selected available remediation. Obtain approval for that action before changing `params.confirm` to `true` on the local CLI. If the user has no saved credential, direct them to the interactive Host. Preserve active tasks and sessions. Verify the receipt and recheck [diagnostics](diagnostics.md) before resuming.

- **Isolated focus and escaping sandbox black holes**: Using AlongDesk requires no vendor-specific native Computer Use plugin (such as Codex `@oai/sky`) and never competes for the user's physical cursor or foreground focus. If the agent shell runs inside an isolated sandbox desktop (such as `WinSta0\exebox-*`), never spawn interactive GUI apps directly inside the sandbox shell (where they are invisible and reject `SendInput`); launch and control them inside the child desktop via AlongDesk `process.launch`.
- **Multi-instance browsers and native file dialogs**: Prefer host browser tools for pure web tasks; when a workflow requires unattended Windows Open/Save file dialogs or cross-app desktop integration, launch the browser in the child session with a dedicated `--user-data-dir` and `allowExistingInstance: true` (for Edge/Chrome, add `--guest --force-renderer-accessibility` to skip first-run sync prompts and expose web DOM nodes in the UIA tree) so single-instance forwarding does not redirect the tab back to the main desktop.
- **Local binary discovery**: The caller must run under the same Windows account as the Host. Standalone copied skills can locate binaries via `%LOCALAPPDATA%\AlongDesk\install.json` (`home/cli/mcp/host/version/updatedAt`, updated on ordinary Host startup. `--portable`, `--preview-test` and this build’s offline `computer.describe` leave it unchanged).
- **Semantics first, pixels on demand**: Prefer UI Automation (UIA) structured JSON for standard controls (no vision model required) and request PNG captures for custom canvases, charts, or visual layouts. Child-session image coordinates use child-desktop pixels, independent of main-desktop viewer scaling.
- **CLI conventions**: Examples below use PowerShell 7 (`pwsh`) with `$ctl` pointing to `alongdeskctl.exe`. Each command prints a single-line UTF-8 JSON envelope (`result` on `ok: true`, `error.code` / `error.message` on failure). Pass input via `--params`, `--json`, `--stdin`, or `--params-file` (`--timeout` `1..300` seconds).

```powershell
$ctl = 'D:\Tools\AlongDesk\alongdeskctl.exe'
& $ctl computer.describe
'{"method":"computer.observe"}' | & $ctl computer.describe --stdin
& $ctl computer.status
```

`computer.describe` runs offline and returns version, protocol number, `computerFeatures`, bundled binary paths, method schemas, and MCP launch templates. Calling `computer.status` without an ID checks Host availability (`state: "host_not_running"` when stopped; otherwise inspect `ready`, `connected`, `hostDesktopInteractive`, `occupied`, `takeoverActive`, and `childSessionId`) without allocating a Worker.

### Optional Image Readability Probe

Verify that your agent runtime can inspect local PNGs and compute normalized coordinates before opening a child session:

```powershell
'{"probe":"image"}' | & $ctl computer.describe --stdin
```

Inspect the PNG at `result.image.path`, read the 4-digit code inside the blue circle (preserving leading zeros), compute the circle center relative to full image width and height, and submit:

```powershell
'{"probe":"image","probeId":"<probeId>","answer":{"code":"0123","x":0.5,"y":0.25}}' | & $ctl computer.describe --stdin
```

`passed: true` requires both `readable: true` (exact code) and `geometry: true` (point inside target circle), after which the temporary image is deleted (2-minute TTL; when a running Host advertises `hostImageProbe`, `"probe": "host_image"` works via ID-less `computer.status` / MCP `computer_status` as well).

## 2. Opening a Task and Selecting a Window

```powershell
$openId = [guid]::NewGuid().ToString('N')
@{ openRequestId = $openId } | ConvertTo-Json -Compress | & $ctl computer.open --stdin
```

Record `openRequestId` before sending so retries across separate shell invocations can recover an already registered task idempotently. Always run an ID-less `computer.status` first to record whether Host and a child session already existed beforehand. When Host is not running yet, `computer.open` wakes and connects it automatically in in-memory `--view-only` mode (or you can pre-launch silently via `host.start {"connect":true,"waitReady":true,"viewOnly":true,"hidden":true,"suppressStartup":true}` for background or smoke-test runs).

| Parameter | Purpose |
| --- | --- |
| `openRequestId` | Required non-empty random string per task (up to `128` chars) used for idempotent open recovery |
| `allowedExecutables` | Optional array of absolute EXE paths; when omitted, the entire child desktop (taskbar, system tray, and any application) is allowed |
| `defaultTransport` | `"sendInput"` (default) or `"rdp"` for scan codes and absolute pointer events (use `sendInput` for Unicode text. Side buttons, horizontal wheel and relative movement also work with `rdp`) |
| `inputMethod` | `"plainLayout"` by default (locks a plain US English keyboard layout for the task and restores the user's previous IME on close); pass `"preserve"` to keep the current IME |
| `timeoutSeconds` | Connection readiness budget, default `60` (`5..180`), separate from CLI `--timeout` |
| `idleSeconds` | Automatic idle reclamation timeout, default `900` (`30..86400`), ticking only while ready with no active operation, held inputs, or human takeover |

Once `state: "ready"` returns a `computerId`, enumerate visible windows (if another task owns the child desktop, `busy` is returned—leave that task undisturbed):

```powershell
'{"openRequestId":"<openId>"}' | & $ctl computer.status --stdin
'{"computerId":"<computerId>","scope":"windows","maxResults":32}' | & $ctl computer.observe --stdin
```

`scope: "windows"` lists visible allowed windows (`processId`, `titleContains`, `maxResults: 1..128`) without changing focus. Launch missing apps via `process.launch` in `computer.act`, then list and select the target window:

```powershell
'{"computerId":"<computerId>","operationId":"select-1","method":"window.select","params":{"windowId":"<windowId>"},"after":{"mode":"auto"}}' | & $ctl computer.act --stdin
```

`window.select` restores and focuses the target window; when `after.status == "ok"`, `result.after` immediately provides `observationId` along with `tree` and/or `image`.

### Automatic In-Memory Task Guards

While a managed task is active, `computer.open` enables two non-invasive guards without modifying persistent `settings.set` files on disk:

1. **In-memory viewer input shield**: While a managed task is active (`takeoverActive: false` and not paused), the Host blocks accidental manual mouse/keyboard forwarding inside the viewer window in memory and checks/locks the toolbar **View only** button (`viewerProtected: true`) without altering the user's saved `viewOnly` setting on disk; cold-starting Host through `computer.open` also launches in `--view-only` mode. Pausing, closing the task, or clicking **Pause and take over** releases the shield immediately.
2. **IME keystroke guard and automatic restoration**: Locks `inputMethod: "plainLayout"` by default so East Asian IME candidate popups never swallow shortcuts or formulas, reporting live state in `inputMethodGuard` (`requested`, `previous`, `effective`, `locked`, `status`, `restoration`) and restoring the prior IME on `computer.close` (or keeping `preserved` if the user manually changed IME during takeover).

### Child-Session Process Inspection and Short CLI Output Capture

Because main and child sessions share the filesystem, perform pure file and data work directly in the main-session shell. To inspect child-session app groups or filter processes by `childSessionId`:

```powershell
$status = & $ctl computer.status | ConvertFrom-Json
$childSessionId = $status.result.childSessionId
@{ sessionId = $childSessionId } | ConvertTo-Json -Compress | & $ctl application.list --stdin
Get-Process | Where-Object SessionId -eq $childSessionId | Select-Object ProcessName, Id, SessionId
```

To run a short command inside the child session and capture decoded output directly without temporary files, pass `"captureOutput": true` and `"waitSeconds": 10` (`1..45` s) to `process.launch` (auto-decodes UTF-8, UTF-16LE, or system code page and returns `stdout`, `stderr`, `exitCode`, `outputTruncated`, and `streamsComplete`):

```powershell
& $ctl computer.act --json '{"computerId":"<computerId>","operationId":"cmd-ver","method":"process.launch","params":{"executable":"C:\\Windows\\System32\\cmd.exe","arguments":"/d /c ver","captureOutput":true,"waitSeconds":10}}'
```

If no GUI interaction is needed and the child session is already `ready`, you can also call [Host `process.launch`](interfaces.md) directly without allocating a Worker.

## 3. Observing the Full Child Desktop or Selected Window

```powershell
& $ctl computer.observe --json '{"computerId":"<computerId>","scope":"desktop","maxWidth":1280}'
& $ctl computer.observe --json '{"computerId":"<computerId>","mode":"tree","selector":{"automationId":"EnablePreview"}}'
& $ctl computer.observe --json '{"computerId":"<computerId>","mode":"image","clientOnly":true,"maxWidth":1440}'
```

- **`scope: "desktop"` (full child-desktop observation)**: Requires no prior `window.select`. Captures, crops, and downscales the entire child desktop in a single pass (`crop`, `maxWidth`/`maxHeight`) and anchors `foregroundWindow` as the initial keyboard receiver when pre/post focus is stable. Ideal for taskbar, Start menu, system tray, cross-window drag-and-drop, and non-standard floating overlays.
- **`scope: "selected"` (default, window observation)**: Reads the selected window's batch-cached UIA tree (`filter: "interactive"` prunes empty layout wrappers, scans up to 4096 nodes, returns up to 128 interactive nodes at default depth 14, and includes same-session cross-process WebView2 / XAML Islands children; `filter: "all"` returns up to 64 nodes at default depth 4; `selector` searches return up to 256 matches at depth `0..16`) and/or window capture, reporting both `truncated` and `complete`.

| `mode` | Behavior |
| --- | --- |
| `auto` | Reads bounded UIA first; automatically supplements an image when client-area semantics are sparse (e.g., outer chrome only), the tree is truncated, or `clientOnly` / `crop` is requested |
| `tree` | UIA controls only |
| `image` | Screenshot and geometry only (for canvases, video, and custom-drawn surfaces) |
| `both` | Captures both UIA tree and screenshot (recoverable single-channel faults are reported in `degraded`) |

**Observation lifetime**: Only the latest published target observation (`observationId`) is valid for actions (up to ~2 minutes). Re-observing, acting, switching windows, pausing, cancelling, or human takeover invalidates prior observations. Never fabricate internal `captureId` values or reuse coordinates from older images.

### UIA Controls and Selectors

- When `treeFocusDigest` is active, `tree` includes top-level `focusedElement` and `selectedText` (up to `512` chars); passing `includeDocumentText: true` without `selector` populates `documentText` (up to `4096` chars) and `documentTextTruncated`. Password controls redact name, value, selection, and document text.
- `selector` matches exact case-sensitive `automationId`, `name`, integer `controlType`, `className`, recursive `ancestor`, and top-level zero-based `index`. Multiple hits return `ambiguous_element`; incomplete traversal returns `element_search_incomplete`. Combine `name` with `className` (e.g., `{"name":"Save","className":"MenuFlyoutItem"}`) when menu items and text labels share names.

### Images, Cropping, and Coordinate Spaces

`source: "screen"` captures the visible child-desktop region (including same-thread owned menus and popups); `source: "window"` captures an isolated WGC window frame (excluding owned popups). `clientOnly: true` restricts to client bounds, `crop: {x,y,width,height}` specifies **child-session physical screen pixels**, and `maxWidth`/`maxHeight` downscale proportionally without upscaling.

| `params.coordinateSpace` | Meaning |
| --- | --- |
| `image_pixels` | Default. Integer pixel coordinates with `(0,0)` at the top-left of the delivered primary image; pass `viewWidth` and `viewHeight` if your host further downscaled the image before model inspection |
| `image_fraction` | Normalized `[0, 1)` floats across delivered image width and height (`floor(x × sourceRect.width)`) |
| `client_pixels` | Integer physical pixels relative to the window's client-area origin (must fall inside the captured region) |
| `normalized_1000` | Closed interval `0..1000` across client-area bounds (compatible with classic `computer` toolset) |

```powershell
'{"computerId":"<computerId>","operationId":"canvas-1","observationId":"<observationId>","method":"input.click","params":{"x":400,"y":225,"coordinateSpace":"image_pixels","viewWidth":800,"viewHeight":450,"button":"left"},"after":{"mode":"image"}}' | & $ctl computer.act --stdin
```

Temporary CLI images live under `%LOCALAPPDATA%\AlongDesk\computer\<computerId>\` (~2-minute TTL, cleaned on `computer.close`); pass `exportPath` on `computer.observe` to atomically export a persistent PNG copy.

### Diffs, Annotated Overlays, and Before/After Keyframes

```powershell
'{"computerId":"<computerId>","mode":"both","diffFrom":"<prevObservationId>","annotate":true,"keyframes":true}' | & $ctl computer.observe --stdin
```

- `diffFrom`: Compares against a retained observation of the same window. `tree.format: "delta"` emits only added/changed nodes (`diff.tree` reports `added / changed / moved / removedPreviousIndices`); `diff.image` computes pixel-level `changedPixels` and `changedBounds` when source region and dimensions match.
- `annotate: true`: Produces a read-only numbered overlay `annotatedImage` (`labels` map numbers to current `elementId`s).
- `keyframes: true`: Produces a read-only side-by-side `comparison` image (before on left, after on right). Always measure action coordinates from the unannotated primary `image`.

## 4. Submitting Single Actions or Compound `steps` and Verifying Receipts

`computer.act` requires `computerId`, `operationId`, and either:
- **Single action**: `method` + `params`; or
- **Compound batch**: `steps` (`1..16` items of `{method, params, expect?}`, optional `stepDelayMs: 0..2000`, default `40` ms), supporting inline `window.wait` (defaults to `requireForeground: true` in batches) and non-destructive `element.wait` (preserves existing `elementId`s from the active observation).
  - Under `scope: "desktop"`, the Worker tracks the keyboard target with a tri-state receiver model (`anchored` / `pending` / `unknown`), waiting up to 150 ms after clicks for foreground activation convergence; under both `scope: "desktop"` and `scope: "selected"`, hitting a foreground modal or file dialog via `steps[].window.wait` automatically anchors and hands off keyboard focus (and in `scope: "selected"`, restores the original parent window once the modal closes—eliminating multi-turn `modal_active` round-trips). Unannounced focus drift halts keyboard steps immediately with `focus_changed`.
  - On mid-batch cancellation, takeover, or error, receipts preserve `stepResults`, `completedSteps`, `haltedAtStep`, `haltStepDispatch`, and `notSentFromStep`, aggregating top-level `dispatch` strictly over side-effecting steps.

Generate a fresh `operationId` for every new action (re-sending the same `operationId` with identical payload returns the in-flight or cached receipt; differing payloads return `operation_conflict`).

### Example 1: Pre-Action `expect` + Post-Action `after.check`

```json
{
  "computerId": "<computerId>",
  "operationId": "preview-on-1",
  "observationId": "<observationId>",
  "method": "element.toggle",
  "params": { "elementId": "<elementId>" },
  "expect": { "toggleState": "off" },
  "after": {
    "mode": "tree",
    "selector": { "automationId": "EnablePreview" },
    "check": { "toggleState": "on" }
  }
}
```

If the toggle became `"on"` between observation and execution, the Worker returns `dispatch: "not_sent"` and `result.alreadySatisfied: true` rather than flipping it back off.

### Example 2: Invoking a Button and Waiting for a New Window

```json
{
  "computerId": "<computerId>",
  "operationId": "open-report-1",
  "observationId": "<observationId>",
  "method": "element.invoke",
  "params": { "elementId": "<openReportButtonId>" },
  "after": {
    "scope": "windows",
    "titleContains": "Report",
    "wait": { "method": "window.wait", "params": { "titleContains": "Report", "timeoutSeconds": 10 } },
    "check": { "titleContains": "Report" },
    "requireChange": true
  }
}
```

`after.waitResult` records the wait match while `after.windows` lists current windows; `requireChange: true` compares against the pre-action window baseline so pre-existing windows do not trigger a false positive. Select the new `windowId` explicitly afterward.

### Supported Actions and Preconditions

| `method` | Key Parameters and Observation Requirements |
| --- | --- |
| `process.launch` | No observation needed. Pass an absolute `executable` path. External apps use standard privileges by default. Set `params.elevated` to `true` to run as administrator. The bundled DemoApp requires this flag. Other options include `arguments`, `workingDirectory`, `profileName`, `profileRedirectTemp`, `redirectUserProfile`, `allowExistingInstance`, `captureOutput`, `waitSeconds` |
| `window.select` | No observation needed. Selects and focuses `windowId` from `scope: "windows"` |
| `window.set` | Observation required. Pass `state: "normal" \| "minimized" \| "maximized"` or `bounds: {x,y,width,height}` |
| `element.invoke / setValue / toggle / select / expand / collapse` | Requires `elementId` from the active tree and matching UIA pattern. `setValue` takes `value` (replaces edit text or selects a matching `ComboBox` option by text); `expand / collapse` operates combo boxes and tree nodes |
| `input.type / press` | Observation and valid focus required. `type` injects Unicode `text`; `press` sends `key` chords (e.g., `CTRL+S`) or `scanCode`/`extended` |
| `input.click / hover / scroll` | Primary image observation and `x, y` required. `click` accepts `button`, `count`, `durationMs`; `scroll` takes `delta` (`+120` = one notch up) |
| `input.move / drag` | Primary image observation required. `move` takes `x, y`, `path`, or `mode: "relative", dx, dy`; `drag` takes start `x, y` plus `endX, endY` or `path` (`1..128` points) |
| `input.keyDown / mouseDown` | Observation required (plus primary image and coordinates for mouse). Lease `holdMs` defaults to `10000` (`1..120000`); extend via a new `operationId` with `renew: true` without re-pressing |
| `input.keyUp / mouseUp` | No observation needed. Releases a key or button currently held by this task |

See [Input Reference](input.md) for key names, scan codes, and transport details.

### UI Changes During Input

When editing spreadsheet cells (such as Excel), verify the cell's prior value, press `F2` via `input.press`, observe the active edit caret/selection, call `input.type` under the fresh `observationId`, and verify after committing.

- **Batched low-latency Unicode typing**: When `intervalMs: 0` (default), `input.type` batches contiguous UTF-16 characters into chunked `SendInput` calls (splitting automatically across newlines and tabs), cutting multi-line typing latency dramatically while still verifying foreground window, geometry, and optional `expect.focused`.
- **Owned-popup tolerance and modal focus handoff**: In managed mode, transient same-thread owned popups (such as `ComboLBox` dropdowns, tooltip animations, or drag hints) appearing or closing do not trigger false `window_changed` / `stale_capture` errors; every pointer action still verifies live `WindowFromPoint` hit-testing against the target window or owned popup and rejects occluding windows with `window_occluded`. When a standalone modal dialog becomes the foreground window, include `window.wait` inside the same `steps` batch for seamless focus handoff and automatic parent-window restoration on dialog close.
- **Pre-execution `expect` guards**:
  - `expect.focused` (or `steps[i].expect.focused`): for `input.type / press / keyDown`, assert one or more of `automationId`, `name`, `nameContains`, `controlType`, `className`, `editable` (mismatch aborts with `focus_changed` and `dispatch: "not_sent"` for that step).
  - `expect.receiver`: assert `{windowId?, processId?, titleContains?, className?}` on keyboard or pointer targets (keyboard steps also accept `focusedElementId`).
  - UIA write assertions: check `name`, `automationId`, `className`, `controlType`, `enabled`, `focused`, `value`, `selected`, or `toggleState` right before invoking the pattern.

### Post-Action Observation and Receipt Fields

`after` accepts all `computer.observe` fields plus `wait` (`window.wait` or `element.wait`), `check`, and `requireChange: true`. When a pre-action UIA tree had `complete: false` due to `filter: "interactive"` pruning, the Host automatically runs a non-destructive Worker `element.check` against the unpruned tree to verify the pre-action baseline without invalidating element IDs; if baseline completeness still cannot be established, `verification` honestly reports `"unknown"` (`verificationReason: "baseline_incomplete"`).

Always inspect the receipt fields even when the CLI envelope reports `ok: true` (`result.receipt` when queried via `computer.status`):

| Field | Interpretation |
| --- | --- |
| `state` | `running` (in flight) or `finished` (settled) |
| `dispatch` | `not_sent` (no side-effecting input emitted), `dispatched` (sent), `partial` (subset of steps/characters emitted), or `unknown` (transport outcome uncertain) |
| `result / error` | Single-step output or batch progress (`totalSteps`, `completedSteps`, `haltedAtStep`, `haltStepDispatch`, `notSentFromStep`, `stepResults`) and error details |
| `after.status` | `skipped`, `ok`, or `error` (post-observation errors do not undo an already dispatched action) |
| `verification` | `matched`, `unmatched`, or `unknown` (read alongside `matchedBefore`, `matchedAfter`, and `verificationReason`) |
| `next` | Recommended next action: `computer.status`, `inspect_before_retry`, `check_result`, or `continue` |

## 5. Timeout Recovery, Human Takeover, and Closing

```powershell
'{"computerId":"<computerId>","operationId":"preview-on-1"}' | & $ctl computer.status --stdin
'{"computerId":"<computerId>","action":"cancel","operationId":"preview-on-1"}' | & $ctl computer.control --stdin
'{"computerId":"<computerId>","action":"pause"}' | & $ctl computer.control --stdin
'{"computerId":"<computerId>","action":"resume"}' | & $ctl computer.control --stdin
'{"computerId":"<computerId>"}' | & $ctl computer.close --stdin
```

- **Lost reply or partial execution**: Query `computer.status` with the original `operationId` first—never re-submit a click or toggle just to get a screenshot. If `dispatch: "dispatched"` and `after.status: "error"`, only re-run `computer.observe`; if `dispatch: "partial"`, inspect actual text/UI state and send only the missing suffix under a new `operationId`.
- **Human takeover**: `pause` releases held inputs for manual intervention; wait until the user finishes before calling `resume`, re-listing windows, and re-observing.
- **Closing the task and baseline-aware teardown**: Always call `computer.close` when done and verify `state: "closed"`, `stopped: true`, `inputReleased: true`, and `applicationsPreserved: true` (closing automation preserves child-session apps). The Host caches the 16 most recent completed receipts in memory.
  - If a user child session already existed before your task (or the user wants child apps left open), stop after `computer.close`.
  - For an authorized temporary desktop cleanup, verify `sessionRoute`, `childSessionId` and `sessionGeneration` in `session.status`. Run `session.logoff`, confirm that login ended, then quit a Host started by this task. A live Full login returns `full_session_active` on `host.quit`. The RDP child field in `system.inspect` cannot confirm Full sign-out.

## 6. MCP Managed Entrypoint (`--toolset agent`)

Run `alongdesk-mcp.exe --toolset agent` over stdio MCP for 10 tools. The six managed tools are `computer_open`, `computer_status`, `computer_observe`, `computer_act`, `computer_control` and `computer_close`. They accept the same JSON parameters as the CLI. The first `content` item is the JSON receipt text, followed by the primary `type: "image"` PNG block and optional annotated or keyframe comparison images.

The Host also provides `recording_sources`, `recording_start`, `recording_status` and `recording_stop` independently of the task. Closing the MCP connection releases its managed task. A recording continues through Worker shutdown, so call `recording_stop` to finalize it and retrieve the file paths. See [recording tools](mcp-computer-use.md#recording-in-all-toolsets).

## 7. Common Error Reference

| Error Code | Next Step |
| --- | --- |
| `host_not_running / not_ready / version_mismatch` | Verify matching build binaries, interactive Host desktop (`host.start`), and child-session readiness |
| `busy / paused / computer_unavailable / session_changed` | Check active task/takeover state and `computerId`; do not preempt another active client |
| `stale_observation / stale_capture / stale_element / image_required` | Run a fresh `computer.observe` (pointer actions require `mode: "image"` or `"both"`) |
| `focus_changed / window_changed / modal_active / window_occluded` | Re-list windows to inspect popups, occlusion, and focus; re-select or hand off modals via in-batch `window.wait` |
| `outside_observation / invalid_request` | Check `coordinateSpace`, `viewWidth/viewHeight`, crop bounds, and parameter types |
| `precondition_failed / ambiguous_element / element_search_incomplete` | Observe live control state and refine `selector` with `ancestor`, `className`, or `automationId` |
| `capture_too_large / invalid_capture / attachment_unavailable / attachment_expired` | Request a smaller region or `maxWidth`, and verify temp directory permissions and observation TTL |
| `timeout / operation_conflict / receipt_unavailable` | Check the original `operationId` receipt and live UI state before issuing a new step |
