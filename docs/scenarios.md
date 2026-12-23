# Scenarios and Dual-Desktop Pipelines

**English** · [简体中文](scenarios.zh-CN.md) · [README](../README.md) · [Host & CLI Reference](interfaces.md) · [Managed Agent Protocol](computer-agent.md)

The most direct use of AlongDesk is running GUI workloads that require active focus inside the child session while continuing your normal work on the main desktop. Beyond single tasks, processes in both sessions can coordinate over local named pipes and shared files to form a pipeline.

## Practical Patterns

| Pattern | Main Session | Child Session | Notes |
| --- | --- | --- | --- |
| Daily work + background GUI agent | Coding, writing, browsing, reviewing progress | Repetitive GUI forms, exports, dialogs | Main desktop keeps physical cursor and focus; instant manual takeover when needed |
| Data export & processing pipeline | Cleans previous batch, runs analytics/LLM | Drives legacy GUI-only software to export next batch | Exchanges file paths and batch IDs directly over the shared filesystem |
| Legacy line-of-business batching | Schedules jobs and validates outputs | Opens projects one by one, handles modal prompts, exports files | Works for apps compatible with interactive remote/child sessions |
| Document & media conversion | Runs CLI/API post-processing | Drives desktop editors/typesetting apps for format export | Use direct headless CLIs first when available; reserve child GUI for UI-bound steps |
| Human-in-the-loop review | Reviews intermediate results, approves or edits parameters | Executes long GUI sequences and pauses at decision checkpoints | Pause/resume via `computer.control`, `worker.pause`, or takeover hotkey |
| Desktop UI regression testing | Compiles builds and collects artifacts/logs | Launches candidate GUI app and runs automated interaction checks | Shares user account and installed environment (not a clean-OS VM) |

## Session-Level Parallelism

```mermaid
flowchart LR
    subgraph Main["Main Session"]
        A["Coordinator / Agent / Data Pipeline"]
        H["AlongDesk Host"]
        U["Human Work or Review"]
    end
    subgraph Child["Child Session"]
        B["AlongDesk Worker / Child Script"]
        T["Target GUI Application"]
        B --> T
    end
    A <-->|"RPC / MCP / CLI"| H
    H <-->|"Named Pipe"| B
    A <-->|"Direct Worker Pipe / Shared Files"| B
    U --> H
```

Two threads in a single session cannot hold independent foreground windows or keyboard focus. Parallel GUI execution comes from having **two distinct Windows interactive sessions**, each with its own foreground window and input queue.

Within a single child session, multiple GUI tasks still share that child session's foreground focus and should execute sequentially. Windows allows one active, connected Child Session per parent interactive session, and signing out of the parent session terminates the child session ([Microsoft Child Sessions overview](https://learn.microsoft.com/en-us/windows/win32/termserv/child-sessions)).

## Example Pipeline Flow

1. The main-session coordinator prepares input files and assigns a `jobId` and output path.
2. Once the companion desktop is `ready`, it launches or selects the target application via `computer.act` (or `AlongDeskWorkerBridge` / `AlongDeskClient`).
3. The child-session Worker drives the UI, exports the output file to disk, and returns completion status (or exchanges custom messages via `message.send` / `message.receive` / `message.ack`).
4. While the child session starts the next batch, the main session processes the exported file on the shared filesystem.
5. If an unexpected dialog requires human judgment, automation pauses so the user can inspect and intervene in the viewer window before resuming.

## Transport Choices

| Mechanism | Role | Trade-off |
| --- | --- | --- |
| Host pipe + Direct Worker duplex pipe | RPC control, managed `computer.*`, 1-hop low-latency UIA/input/capture | Separates control (`worker.cancel`/`pause`) from action execution |
| WGC zero-copy shared-memory ring (`frame.start`) | `Global\AlongDesk-Frame-<SID>-<WorkerId>` | Lets Python/C# read 30–60 FPS BGRA frames without repeated PNG encoding |
| Per-app profile sandboxes (`profileName`) | `%LOCALAPPDATA%\AlongDesk\profiles\<name>` | Overrides `APPDATA`/`LOCALAPPDATA`/`TEMP` per process to avoid profile lock collisions |
| Optional text clipboard redirection | `redirectClipboard` in Settings | Off by default so child automation does not overwrite the user's main clipboard |

## Operational Boundaries

- **Shared account and locks**: machine-wide services, registry keys, or kernel/global mutexes are still visible across sessions; `profileName` or app-native profile flags (`--user-data-dir`) resolve user-data lock collisions for apps that support them.
- **Shared hardware**: both sessions share CPU, GPU, RAM, disk, and network bandwidth.
- **Active display connection**: keep the Host connected (hidden to tray or in `pip`/`ghost` mode) while GUI automation runs; disconnecting, locking the workstation, or sleeping suspends interactive rendering.
- **Idempotency**: track side-effectful business steps by `operationId` / `jobId` and inspect application state before retrying interrupted actions.
