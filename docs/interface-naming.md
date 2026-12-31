# Interface Naming Conventions

**English** · [简体中文](interface-naming.zh-CN.md) · [README](../README.md) · [Host & CLI Reference](interfaces.md) · [Worker Interface](executor-interface.md)

## Route and transport names

- `host.start`, `session.connect` and `computer.open` accept `route` (`rdp` or `full`). `sessionRoute` is the preference in settings and the effective route in status. `host.capabilities.sessionRoutes` lists choices. `fullSession` reports `installed`, `supported` and `automation`. A live Full login blocks `host.quit` with `full_session_active`.
- `rdpRefreshHz`, `fullRefreshHz`, `fullCaptureMode`, `fullAudioMode`, `fullKeepAudio` and `fullRecoverAudioOnExit` belong to `settings.set` (`rdpFrameIntervalMs` remains supported for compatibility). `display.set.refreshHz` is a runtime request (preset or custom positive `Hz`). `viewer.benchmark.fps` sets a built-in scrolling test source. Full omits RDP and eco. `viewer.get` and `viewer.set` expose `relativeMouse`.
- `transport` selects how to deliver input. On Full, `transport:"rdp"` returns `effectiveTransport:"sendInput"`. A login keeps its `sessionGeneration` across changes to `previewGeneration`. [Parameters and defaults](interfaces.md)
- `session.status.fullAudioRebindRequired` describes the live WinPcmFork binding. `fullAudioStatus` reports the last exit check. `audioPlugin.status.legacyInstalled` retains the `legacy` alias.
- Local probes are `diagnostic.check` and `audioPlugin.status`. `diagnostic.repair`, `diagnostic.restore`, `audioPlugin.reset` and `audioPlugin.uninstall` require an elevated local CLI and `confirm:true`.

- `session.connect.fullAudioMode` overrides one login. `session.status.appliedFullAudioMode` reports the effective mode. `display.pending` distinguishes a deferred change from `modeMatched:false`.
- Use `diagnosticCode` and `diagnosticStage` on API errors, `connectionFailure.code` and `connectionFailure.stage` on session status, and `issues[].code` plus `remediations[].id` on the diagnostic report. These identifiers are stable across languages. `recoveryCode` and `recoveryDomain` identify unfinished restoration. `diagnosticVersion` versions the report independently of the protocol.

Applies to AlongDesk 1.0.1 (protocol `0.9`). Method and field names are designed so callers can tell which object an operation targets without redundant aliases.

## Core Rules

1. Methods use `singularObject.action`, such as `window.list` or `input.type`. Object names reflect the domain entity rather than a specific LLM vendor or downstream application.
2. `viewer` always refers to the Host viewer window on the main desktop; `window` always refers to an application window inside the child desktop.
3. Collection queries use `list`, reading state/properties uses `get`, mutating properties uses `set`, lifecycle state uses `status`, and bounded polling uses `wait`.
4. Input actions use `click`, `hover`, `type`, `press`, `scroll`, `drag`, `move`, `keyDown`, `keyUp`, `mouseDown`, and `mouseUp`. `type` inserts deterministic Unicode text; `press` sends physical keys or key chords. Input routing is selected via `transport` (`"sendInput"` or `"rdp"`), without `rdp.*` or `hid.*` method aliases.
5. Requests identify the `method` and use `lowerCamelCase` keys in `params`. Responses use `id`, `ok`, `result` and `error`. Error codes use `snake_case`.
6. New options extend existing methods via explicit parameters unless the target entity or lifecycle differs.

## Method Namespaces and Targets

| Object | Methods | Target |
| --- | --- | --- |
| `computer` | `describe` | Local CLI offline capability discovery and synthetic image probe |
| `computer` | `open / status / observe / act / control / close` | Main-session CLI or MCP `computer_*` -> Host managed runtime ([Managed Agent Protocol](computer-agent.md)) |
| `session` | `status / connect / disconnect / logoff` | Host |
| `session` | `wait` | `alongdeskctl` client polling helper over `session.status` |
| `inputMethod` | `list / set` | Host (queries or locks keyboard layouts / IMEs inside the child session without altering main-desktop defaults) |
| `viewer` | `show / hide / get / set / benchmark` | Host viewer window (`normal / pip / ghost` modes, crop, summon, and takeover) |
| `recording` | `sources / start / status / stop` | Host-managed synchronized video and input in the child session |
| `display` | `set` | Host (session resolution or viewer smart-sizing) |
| `profile` | `list / delete` | Host per-app isolated profile directories |
| `host` | `capabilities / quit` (`host.start` is local CLI) | Host (`host.start` launches/escapes `AlongDesk.exe` onto `WinSta0\Default`) |
| `worker` | `bridge` | `alongdeskctl worker.bridge` persistent stdio JSON-RPC bridge |
| `worker` | `status / pause / resume / cancel / stop` | Host (registered Worker control) or direct Worker pipe |
| `worker` | `register / unregister` | Internal child-to-Host registration |
| `frame` | `start / status / stop` | Worker zero-copy WGC shared-memory video stream |
| `recorder` | `status / set / clear / export` | Worker flight recorder |
| `audio` | `status / sample` | Worker silent child-session WASAPI loopback audio tap |
| `settings` | `get / set` | Host |
| `process` | `launch / get / wait` | Host or Worker unified launch & process tracking |
| `application` | `list / terminate` | Host child-session application groups by executable path |
| `event` | `read` | Host bounded event ring |
| `message` | `send / receive / ack` | Host bidirectional session message queue |
| `startup` | `restore` | Host startup-suppression recovery |
| `system` | `inspect` | Local CLI read-only environment inspection |
| `audioPlugin` | `status / reset / uninstall` | Local CLI, elevated confirmation for changes |
| `diagnostic` | `check / repair / restore / export` | Local CLI checks, confirmed administrator repairs and recovery, sanitized ZIP export |
| `window` | `list / wait / select / get / set / capture` | Worker |
| `element` | `list / get / find / check / wait` | Worker UIA queries |
| `element` | `invoke / setValue / toggle / select / expand / collapse` | Worker UIA pattern actions |
| `clipboard` | `get / set` | Worker child-session Unicode clipboard |
| `input` | `click / hover / type / press / scroll / drag / move / keyDown / keyUp / mouseDown / mouseUp` | Worker (`input.forward` is internal Worker → Host forwarding to RDP or Full Seat) |

## Product and Runtime Identifiers

| Scope | Canonical Identifier |
| --- | --- |
| Brand | AlongDesk |
| Solution / C# Namespace | `AlongDesk.sln` / `AlongDesk` |
| Executables | `AlongDesk.exe` / `alongdeskctl.exe` / `alongdesk-worker.exe` / `alongdesk-mcp.exe` |
| Public .NET SDK | `AlongDesk.Client.dll` (`AlongDesk.AlongDeskClient`) |
| Python Helpers | `AlongDeskClient`, `AlongDeskWorkerBridge`, `AlongDeskFrameReader` in `examples/alongdesk_client.py` |
| Host Named Pipe | `AlongDesk-<UserSID>-<HostSessionId>` |
| Direct Worker Pipe | `AlongDesk-Worker-<UserSID>-<WorkerId>` (fallback relay channel `alongdesk-<WorkerId>`) |
| Data Directory | `%LOCALAPPDATA%\AlongDesk` |

## Identity and Time Fields

- `openRequestId` & `operationId`: caller-generated idempotency keys for opening a managed task and submitting an action.
- `computerId` & `observationId`: Host-managed task handle and actionable observation handle (`captureId` and `desktopId` belong to direct Worker callers).
- `instanceId`: unique per Host process run.
- `hostSessionId` / `childSessionId` / `sessionId`: numeric Windows Session IDs (read dynamically, never hard-coded).
- `windowId`: composite `HWND:ProcessId:ProcessStartedAtTicks` identity.
- `processToken`: opaque handle returned by `process.launch` (`processStartedAt` uses UTC ticks; timestamps like `capturedAt`, `deadline`, `releaseAt`, and `expiresAt` use ISO-8601 UTC, while lease timeouts use monotonic clocks).
- `elementId`: per-observation UIA control handle invalidated on subsequent mutations, window switches, or pause/resume.

Duration parameters always carry explicit unit suffixes such as `timeoutSeconds` or `durationMs`. See [C# Client & Examples](client-quickstart.md) for typed SDK mappings.
