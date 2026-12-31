# MCP Server and Computer Use Guide

**English** · [简体中文](mcp-computer-use.zh-CN.md) · [README](../README.md) · [Managed Agent Protocol](computer-agent.md) · [Agent Runbook](../SKILL.md)

Use coordinates from the observation image, excluding viewer bars and window offsets. With `route:"full"`, legacy `transport:"rdp"` runs through Seat (`effectiveTransport:"sendInput"`). Check the receipt before retrying. `desktop_viewer` calls `viewer.set` for manual capture, equivalent to Ctrl+Alt+M on a focused GPU preview. Esc exits.

`desktop_click`, `desktop_drag` and managed pointer actions accept `button` values `left/right/middle/x1/x2`. Use `horizontal:true` for horizontal scrolling. The `computer` tool supports `x1_click`, `x2_click`, `mouse_down`, `mouse_up` and `drag` with the latter three taking `button`. Use `desktop_viewer` with `action:"set"` and `relativeMouse:true` only for an explicit human request. Esc releases capture.

`alongdesk-mcp.exe` speaks standard MCP over stdio (JSON-RPC 2.0) and shares the bundled `runtime/` folder with the Host. It supports both legacy `2025-11-25` initialization handshakes and stateless `2026-07-28` per-request metadata negotiation.

Use `computer_open` in `agent` or `desktop_host_start` in `all` with optional `route` (`rdp` or `full`). Check `sessionRoute` before acting. Both routes use the same tool names.

| Goal | Toolset | Scope |
| --- | --- | --- |
| General AI agent operating the child desktop | `--toolset agent` | **10 tools** including 6 for Host-managed automation and 4 for recording |
| Fine-grained / legacy MCP workflows | `all` (default), `semantic`, or `computer` | **31**, **30**, or **14** tools respectively, each including the same 4 recording tools. The MCP process owns the automation Worker |

Only one automation Worker can own the child desktop at a time. A second Worker receives `busy`. Recording can run alongside either managed or direct automation. Agents without MCP support can use `alongdeskctl.exe` directly via [SKILL.md](../SKILL.md).

## 1. Command-Line Flags (`alongdesk-mcp.exe`)

```powershell
.\alongdesk-mcp.exe [--host-session ID] [--worker PATH] [--allow-exe EXE]... [--allow-any-exe] [--default-transport sendInput|rdp] [--input-method preserve|plainLayout|ID] [--no-lock-input-method] [--toolset all|semantic|computer|agent]
```

| Flag | Default | Description |
| :--- | :--- | :--- |
| `--host-session <id>` | Caller's current session ID | Main interactive Windows session ID (same user account as Host) |
| `--worker <path>` | Auto-detected `alongdesk-worker.exe` | Explicit Worker executable path (classic toolsets only) |
| `--allow-exe <path>` | — | Repeatable executable allowlist entry |
| `--allow-any-exe` | Enabled when `--allow-exe` is omitted | Allows operating any child-session application (requires Host `allowUnrestrictedWorker: true`) |
| `--default-transport` | `sendInput` | `sendInput` (desktop apps / Unicode text) or `rdp` (scan-code keys & absolute pointer) |
| `--input-method` | `preserve` | Optional layout/IME lock for classic toolsets (`plainLayout` or specific profile ID) |
| `--no-lock-input-method` | Locked (`true`) | Switch layout once without periodic foreground re-locking |
| `--toolset` | `all` | `agent`, `all`, `semantic`, or `computer` |

Note: `--toolset agent` delegates Worker lifecycle and automatic `plainLayout` guarding to the Host, so it does not accept `--worker`, `--input-method`, or `--no-lock-input-method` at process launch.

## 2. Client Configuration (`mcpServers`)

### Recommended Managed Agent Toolset (`10` tools)

Run `alongdeskctl.exe computer.describe` locally to inspect exact paths, then register:

```json
{
  "mcpServers": {
    "alongdesk": {
      "command": "D:\\AlongDesk\\alongdesk-mcp.exe",
      "args": ["--toolset", "agent"]
    }
  }
}
```

### Full Classic Toolset (`31` tools)

```json
{
  "mcpServers": {
    "alongdesk": {
      "command": "D:\\AlongDesk\\alongdesk-mcp.exe",
      "args": ["--allow-any-exe"]
    }
  }
}
```

### Game / Scan-Code / Plain US Layout Preset

```json
{
  "mcpServers": {
    "alongdesk-game": {
      "command": "D:\\AlongDesk\\alongdesk-mcp.exe",
      "args": [
        "--allow-any-exe",
        "--default-transport", "rdp",
        "--input-method", "plainLayout"
      ]
    }
  }
}
```

## 3. Using `--toolset agent`

| Tool | Purpose & Parameters |
| --- | --- |
| `computer_status` | Empty args inspect Host readiness and `computerFeatures`, or run `probe: "host_image"` / `"image"`. With `computerId` or `openRequestId`, returns task state, `inputMethodGuard`, and optional `operationId` receipt |
| `computer_open` | Requires unique `openRequestId`; optional `allowedExecutables` (omitted = full child desktop), `defaultTransport`, `inputMethod` (default `"plainLayout"`, restored on close; pass `"preserve"` for IME composition), `idleSeconds` (`30..86400`), and `timeoutSeconds` (`5..180`). Starts Host in `--view-only` mode when cold-starting and locks the viewer input shield while automation runs |
| `computer_observe` | Requires `computerId`. Use `scope: "desktop"` for full child-desktop capture, `scope: "windows"` to list windows, or `scope: "selected"` (`mode: "auto"|"tree"|"image"|"both"`) for cached pruned UIA trees and window screenshots. Returns `observationId` |
| `computer_act` | Requires `computerId`, unique `operationId`, and either `method` + `params` or compound `steps` (`1..16` items supporting in-batch `window.wait` modal handoff, `element.wait`, `expect.receiver`, `expect.focused`, and partial-progress receipts), plus `observationId` and optional `after` |
| `computer_control` | Requires `computerId` and `action: "pause"|"resume"|"cancel"` (`cancel` also takes active `operationId`) |
| `computer_close` | Closes `computerId`, releases inputs, restores original child IME and viewer click gate, and leaves child apps running. For temporary cold-started sessions/tests, follow up via `alongdeskctl` with `session.logoff` (before quitting Host) and `host.quit` |

### Recording in all toolsets

These tools call the Host directly. They need neither a Worker nor a `desktopId` or `computerId`. List sources and start recording in a ready companion session. Record only with the user's permission. A recording can include sensitive screen content and key events.

| Tool | Host RPC | Use |
| --- | --- | --- |
| `recording_sources` | `recording.sources` | Pass `{}` to list the desktop and visible, non-minimized windows. Use a returned `windowId` as `target` for a single window. |
| `recording_start` | `recording.start` | Pass `{}` for the full child desktop at 60 FPS, original size and visible cursor. Optional fields are `target` (`"desktop"` or a window ID), integer `fps` (1–240), `maxHeight` (0 or a positive even integer), `captureCursor`, `outputDirectory` and `note`. |
| `recording_status` | `recording.status` | Pass `{}` to read `active`, live `current` duration, frame and event counters, and the `last` recording summary. |
| `recording_stop` | `recording.stop` | Pass `{}` to finish encoding and verify video timing and the SQLite index. Check `status` and use `files` to open the completed recording and local review page. |

A window recording keeps the video running during focus loss. It records input while the window or a related popup in the same process is in the foreground. Input events identify `manual`, `automation` or `session` as their source. Pausing automation, handing over to a person or closing the Worker leaves the recording active. The Host finalizes it before disconnect, sign-out or exit. The separate `desktop_recorder` tool controls the Worker's in-memory flight recorder.

### Verifying Image Delivery

Call `computer_status` with `{"probe": "host_image"}` when Host is running (or `{"probe": "image"}` offline) to receive a small synthetic PNG containing a blue circle and 4 digits. Read the digits and circle center `(x, y)` fractions (`0..1`) and call `computer_status` again with `probe`, `probeId`, and `answer: { code, x, y }` to confirm `passed: true`.

### Typical Session Flow

```jsonl
{"name":"computer_open","arguments":{"openRequestId":"task-01"}}
{"name":"computer_observe","arguments":{"computerId":"c1","scope":"windows"}}
{"name":"computer_act","arguments":{"computerId":"c1","operationId":"sel-1","method":"window.select","params":{"windowId":"w1"},"after":{"mode":"auto"}}}
{"name":"computer_act","arguments":{"computerId":"c1","operationId":"act-1","observationId":"o1","steps":[{"method":"element.setValue","params":{"elementId":"e1","value":"Enterprise"}},{"method":"input.press","params":{"key":"ENTER"}}],"after":{"mode":"tree"}}}
{"name":"computer_close","arguments":{"computerId":"c1"}}
```

Full action schemas, `expect.focused` / `expect.receiver` guards, `diffFrom` / `annotate` / `keyframes`, and recovery rules match [Managed Agent Protocol](computer-agent.md).

## 4. MCP Protocol Negotiation

- **Legacy (`2025-11-25`)**: `initialize` -> `notifications/initialized` -> `tools/list` -> `tools/call`.
- **Stateless (`2026-07-28`)**: send per-request `_meta` directly without stateful initialization:

```jsonl
{"jsonrpc":"2.0","id":1,"method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}
{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}}}
```

The first `content` block in each tool response contains JSON text, followed by standard `image/png` content blocks whenever screenshots are produced. `notifications/cancelled` cancels an in-flight `computer_act` using its task and operation ID. Closing stdin automatically cleans up tasks owned by that MCP connection.

## 5. Classic Toolsets (`all`, `semantic`, `computer`)

1. **Check or start Host**: call `desktop_status`; if not running or isolated (`hostDesktopInteractive: false`), call `desktop_host_start` (`{"connect": true, "hidden": false, "waitReady": true}`).
2. **Start Worker**: call `desktop_start` (caches `desktopId`, `clientBounds`, and latest `captureId` for subsequent calls).
3. **Launch or select window**: use `desktop_launch`, `desktop_windows` / `desktop_wait_window`, and `desktop_select` (or `computer` with `action: "select_window"`).
4. **Interact**:
   - **Structured UI**: `desktop_elements` (`list` / `find` / `wait` / `get`) + `desktop_element_act` (`invoke` / `setValue` / `toggle` / `select` / `expand` / `collapse`, including direct `ComboBox` option matching via `setValue`).
   - **Visual / Canvas / DirectX**: unified `computer` tool (`screenshot`, `left_click`, `right_click`, `middle_click`, `x1_click`, `x2_click`, `double_click`, `triple_click`, `mouse_move`, `left_click_drag`, `left_mouse_down/up`, `scroll`, `type`, `key`, `hold_key`, `wait`) with `image_pixels`, `client_pixels`, or `normalized_1000` coordinates and `observeAfterMs` (`0..5000`) single-turn post-action screenshots.
5. **Clean up**: call `desktop_stop` (or close stdin) to release held inputs and stop the Worker while preserving child apps.

## 6. Reference: All 26 `desktop_*` Tools

| Tool | Underlying RPC | Summary |
| :--- | :--- | :--- |
| `desktop_host_start` | `host.start` | Launches/escapes Host onto `WinSta0\Default` (`connect`, `hidden`, `viewOnly`, `waitReady`) |
| `desktop_status` | `session.status` | Queries Host, child session, viewer, audio tap, and registered Worker status |
| `desktop_viewer` | `viewer.get/set/show/hide` | Controls `normal / pip / ghost` mode, `opacity`, `clickThrough`, `crop`, `summonToCurrentDesktop`, `takeover`, `relativeMouse` |
| `desktop_input_method` | `inputMethod.list/set` | Lists or locks child keyboard layout / IME (`plainLayout`, `none`, `locked`, `scope`, `clear`) |
| `desktop_start` / `desktop_stop` | `worker.start/stop` | Starts or stops the direct-pipe Worker |
| `desktop_pause` / `desktop_resume` | `worker.pause/resume` | Pauses automation for manual takeover or resumes |
| `desktop_windows` / `desktop_wait_window` | `window.list/wait` | Lists visible windows or waits up to 90s for a match |
| `desktop_select` / `desktop_window_set` | `window.select/set` | Selects/focuses a window or updates `normal/minimized/maximized` state and `bounds` |
| `desktop_capture` | `window.capture` | Captures `screen` or `window` PNG (optional `clientOnly: true`) |
| `desktop_click` / `move` / `drag` / `scroll` | `input.*` | Pointer operations using latest `captureId`, `keepCapture`, and `transport` |
| `desktop_text` / `key` / `key_hold` | `input.type/press/keyDown/keyUp` | Unicode typing, key chords/scan codes, and cross-call held keys |
| `desktop_elements` | `element.list/find/wait/get` | Cached UIA queries (`selector`, `maxNodes`, `maxDepth`) |
| `desktop_element_act` | `element.invoke/setValue/toggle/select/expand/collapse` | Executes UIA control pattern actions |
| `desktop_clipboard` | `clipboard.get/set` | Reads or writes child-session Unicode clipboard |
| `desktop_launch` | `process.launch` | Launches apps with optional `profileName` isolation, `elevated`, `allowExistingInstance` |
| `desktop_recorder` | `recorder.status/set/clear/export` | Controls flight recorder and exports offline timeline ZIP (`viewer.html`) |
| `desktop_audio` | `audio.status/sample` | Samples silent child-session WASAPI loopback audio (peak, RMS, band energy, optional WAV) |
