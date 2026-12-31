# AlongDesk

**Give background apps a foreground of their own.**

[![Release](https://img.shields.io/github/v/release/HaoW-Tao/AlongDesk?label=Release)](https://github.com/HaoW-Tao/AlongDesk/releases)
[![Stars](https://img.shields.io/github/stars/HaoW-Tao/AlongDesk?style=flat&label=Stars&color=EAB308)](https://github.com/HaoW-Tao/AlongDesk/stargazers)
![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4)
![Architecture](https://img.shields.io/badge/Native%20Session-No%20Driver-2EA043)
![Agent Ready](https://img.shields.io/badge/AI%20Agent-MCP%20%C2%B7%20Skill%20%C2%B7%20SDK-7C3AED)
[![License](https://img.shields.io/badge/License-GPL--3.0-blue)](LICENSE)

**English** · [简体中文](README.zh-CN.md) · [Download release](https://github.com/HaoW-Tao/AlongDesk/releases) · [System requirements](#system-requirements) · [Quick start](#quick-start) · [Benchmarks](#benchmarks) · [Integration](#integration) · [Architecture](#architecture)

AlongDesk operates at the Windows session layer. Both sessions share the current user's installed applications, settings, and local files. Each has its own desktop handle, keyboard and mouse input, and foreground focus.

## Background execution and independent input

AlongDesk creates a separate Windows session on the same PC under your current user account. AI agents and automation tools can operate applications in the background session while you continue working in the main session.

Each session maintains its own cursor position, key state, and foreground window. Background clicks, drags, keyboard shortcuts, and window switching leave your physical input and foreground focus undisturbed.

Managed automation tasks use a US English keyboard layout in the background session by default. This prevents input method editors (IMEs) from intercepting shortcuts. AlongDesk restores the previous layout when the task ends and leaves the main session's input method unchanged.

When a sign-in prompt, verification challenge, or other task needs your attention, select **Pause and take over** to pause automation and release held keys and mouse buttons. Select **Resume automation** when you finish.

The viewer supports a regular window, always-on-top picture-in-picture (PiP), and a translucent click-through overlay. Hiding it in the system tray keeps the background session connected, with desktop composition and hardware-accelerated rendering available to its applications.

## Two Windows session routes

AlongDesk supports standard RDP child sessions and experimental Full headless interactive sessions. Both routes share the same viewer, GPU transport, automation runtime, and client interfaces.

### RDP · Standard child session

Windows provides a child session mechanism through its Remote Desktop control, allowing the current user to open a second interactive session on the same PC. AlongDesk uses this route by default for broad compatibility and straightforward setup.

RDP supports local accounts with blank passwords. Once connected, you can switch between native RDP graphics, GPU shared-texture previews, and Eco power-saving mode.

### Full · Native headless interactive session

Full builds on the experimental Windows `EXPERIMENTAL_WTSCreateHeadlessSession` API. Turning this low-level interface into a complete interactive session environment—with independent display, keyboard and mouse input, pre-mix audio routing, and automation—remains rare among open-source projects.

Microsoft's public documentation provides limited information about the function and its parameters. AlongDesk implements a temporary Session 0 service, a trusted in-session controller, display mode management, and direct cross-session GPU transport. Together, these components provide a **native interactive session independent of the RDP control stack**.

Signing in to a headless session can silence the main console session. AlongDesk includes [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork), an audio engine developed for this purpose. It routes playback streams across sessions before mixing and provides independent volume controls for the main and Full sessions.

The same host application handles authentication, session creation, disconnection, reconnection, and sign-out. You can switch routes without deploying a separate service or configuring another automation environment.

| Feature | RDP | Full |
|---|---|---|
| Session type | Standard child session | Native headless session |
| RDP control | Required | Unnecessary |
| Blank local password | Supported | Password required |
| Direct GPU transport | Optional | Enabled by default |
| Audio | RDP redirection | Per-session mixing |
| Automation interfaces | Fully supported | Fully supported |

[Session routes](docs/session-routes.md) · [Full implementation and validation](HeadlessSession/docs/design.md) · [Cross-session audio routing](HeadlessSession/docs/audio-relay.md)

## Cross-session GPU transport

Native RDP graphics depend on the Remote Desktop graphics pipeline and its frame scheduling. AlongDesk provides a separate GPU transport designed for high-resolution, high-refresh-rate previews on the same PC.

The background session captures GPU textures through Windows Graphics Capture (WGC) or DXGI Desktop Duplication. It shares those textures directly with the main session, avoiding full-frame CPU readback and video encoding or decoding.

The GPU transport also works with standard RDP child sessions. On systems with multiple GPUs, AlongDesk negotiates a graphics adapter available to both sessions.

| Preview mode | Best suited for |
|---|---|
| WGC | Sustained high-refresh-rate previews |
| DXGI low latency | Interactive control and lower latency |
| DXGI synchronized | Consistent frame pacing |
| Eco power saving | Low-load monitoring over RDP |
| Native RDP | Compatibility |

Both routes support preset and custom resolutions, including 16:9, 16:10, 21:9, 5K, and 8K modes. Custom dimensions range from 640 to 8192 pixels wide and 480 to 8192 pixels high.

You can enter a positive integer refresh rate beyond the available presets. The effective display mode and achievable frame rate depend on Windows, the graphics hardware and drivers, and the application's rendering performance.

The viewer supports aspect-ratio scaling, 1:1 pixel mapping, and cropping. It maps pointer coordinates to the displayed image automatically. Automation tools can capture individual windows while the viewer is active.

## Record and review a session

Select **Record** for synchronized video and keyboard and mouse events from the companion desktop or a chosen window. The default is 60 FPS at original size with the cursor. Automation and manual takeover remain available while recording. Install FFmpeg and ffprobe locally for this optional feature. [Controls and offline replay](docs/usage.md) · [Recording API and file formats](docs/interfaces.md)

For live verification, run the [`--recording-live` test](docs/release.md) once on RDP and once on Full. It checks desktop and single-window recordings against input received by an elevated test window in the companion session, leaving foreground focus on the main desktop undisturbed.

## Built-in background Computer Use

AlongDesk includes a background automation runtime for AI agents and desktop automation tools. The release ships with an MCP server, a command-line interface, a reusable agent skill, and Python and C# clients.

- **UI observation**: Uses structured information about buttons, menus, text fields, and lists whenever available. Agents can request individual window or full-session screenshots for custom canvases, games, and the system tray.
- **Compound actions**: Supports up to 16 steps in one request. An agent can open Save As, wait for the native file dialog, enter a filename, and confirm the save in a single sequence.
- **Execution receipts**: Records input dispatch, completed steps, and subsequent observations. After a timeout, connection loss, or unexpected dialog, agents can inspect existing results before retrying an operation.
- **Startup and instance isolation**: Can temporarily suppress standard sign-in startup entries when creating a session. Per-application profile directories help browsers and other single-instance applications run separately in both sessions.

For computer vision and real-time recognition, AlongDesk also provides a shared-memory window stream at up to 120 FPS. Applications can read consecutive frames independently of the GPU preview used for interactive viewing.

[Agent integration](docs/computer-agent.md) · [MCP server](docs/mcp-computer-use.md) · [Worker and extended capabilities](docs/executor-interface.md)

## System requirements

AlongDesk supports Windows 10 and 11 x64. The release includes the .NET 10 Desktop Runtime.

**Run the Host, Worker, recorder, input helpers and tests as administrator.** `alongdeskctl.exe` and `alongdesk-mcp.exe` inherit the caller’s privileges. An ordinary IDE or Python script can start them with redirected input and output. Use an elevated terminal for local operations that need administrator access.

The default RDP route supports both blank-password local accounts and password-protected accounts; Full requires Windows 11 25H2 and a non-empty Windows account password. A Windows Hello PIN cannot replace your account password, and you can inspect your environment through [Diagnose and repair](docs/diagnostics.md) in the host.

## Quick start

1. **Download the release.** Get the Windows x64 archive from [Releases](https://github.com/HaoW-Tao/AlongDesk/releases). Extract the entire archive into a dedicated directory, keeping the bundled runtime and supporting components.
2. **Connect a session.** Run `AlongDesk.exe` as administrator and select **Connect desktop · RDP**. Enter your Windows account password when prompted.
3. **Launch an application.** Once the background session is ready, select **Launch app…** or open an application from the background session's Start menu.

To enable the high-refresh-rate GPU transport over RDP, open **Settings / 设置…**, select **RDP GPU shared texture preview**, and save the settings.

Local accounts with blank passwords can connect directly over RDP. AlongDesk temporarily adjusts the local blank-password sign-in restriction when necessary and restores the original policy after sign-in.

When starting AlongDesk from an isolated terminal or an agent subprocess, run `.\alongdeskctl.exe host.start` to launch the host on the main session's interactive desktop.

<details>
<summary><b>Using a Full session</b></summary>

Before connecting, select **Switch to Full (experimental)** and then **Connect desktop · Full**. This changes the current route only. To make it persistent, save Full as the default route in settings.

You can also select Full from the command line.

```powershell
.\AlongDesk.exe --full
```

To select Full and connect automatically, run the following command.

```powershell
.\AlongDesk.exe --full --connect
```

Full enables cross-session audio routing by default and starts with the background session muted. Installing or updating the audio components may briefly restart Windows Audio.

Select native audio mode in settings to skip the audio plugin. If a background session is already signed in, save your work and end that session before switching routes.

</details>

### Common controls

| Control | Effect |
|---|---|
| Hide window | Hide the viewer in the tray and keep the session running |
| Show window | Restore the viewer from the tray |
| Pause and take over | Pause automation and release held inputs |
| Allow manual control | Disable view-only protection |
| Resume automation | Return control to the automation task |
| Stop automation | End the task and keep applications open |
| Disconnect (keep apps) | Stop automation and retain the background login |
| End child desktop | Sign out and close background applications |

If the viewer remains in view-only mode after pausing, select **Allow manual control**. You can also enable the global `Ctrl+Shift+Space` takeover shortcut in settings.

See the [user guide](docs/usage.md) for display settings, refresh rates, startup suppression, input methods, and audio options.

## Benchmarks

The following results come from 134 standard preview test cases recorded on December 25, 2026, using AlongDesk v1.0.0 on a single PC.

### Test environment

| Component | Configuration |
|---|---|
| Operating system | Windows 11 Pro 25H2, build 26200.9711 |
| CPU and RAM | Ryzen 7 9800X3D · 64 GB (2 × 32 GB) |
| GPU and driver | GeForce RTX 5070 Ti 16 GB GDDR7 · 616.64 |
| Display | 4K 240 Hz monitor |
| Sampling duration | 30 seconds |

A full-screen D3D11 scene in the background session encoded a unique ID into each frame, allowing the test harness to match frames across both composited outputs and measure visible updates and cross-session latency.

### Visible frame rate on the main display

RTX 5070 Ti 16 GB · 4K 240 Hz monitor · FPS

| Background display | Native RDP | RDP WGC | RDP DXGI | Full WGC |
|---|---:|---:|---:|---:|
| 1080p 144 Hz | 91.40 | 143.87 | 139.90 | 143.97 |
| 1080p 240 Hz | 105.77 | 237.17 | 234.57 | 239.03 |
| 1440p 165 Hz | 90.80 | 164.73 | 161.87 | 165.00 |
| 1440p 240 Hz | 102.10 | 239.93 | 232.60 | 238.73 |
| 4K 120 Hz | 70.30 | 119.90 | 117.83 | 120.00 |
| 4K 240 Hz | 85.07 | 239.97 | 234.27 | 238.67 |

With the background session configured for 4K at 240 Hz, native RDP delivered 85.07 visible FPS on the main display. The shared-texture transport reached **239.97 FPS** with RDP WGC and 238.67 FPS with Full WGC.

Across 40 resolution and refresh rate combinations covering 16:9, 16:10, and 21:9 aspect ratios, each route reached at least 99% of the target refresh rate in 39 cases using WGC.

### GPU utilization and power saving

The following comparison used the same RTX 5070 Ti 16 GB, with both the background session and monitor set to 4K at 240 Hz across all five RDP preview modes.

| Preview mode | Visible FPS | Average GPU utilization |
|---|---:|---:|
| Native RDP | 85.07 | 41.3% |
| WGC | 239.97 | 29.4% |
| DXGI low latency | 234.27 | 27.6% |
| DXGI synchronized | 219.17 | 28.3% |
| Eco power saving | 32.50 | 6.0% |

For extended background monitoring, select **WGC · View-only power saving**. In this test, Eco reduced the visible update rate to approximately 32.50 FPS and lowered average GPU utilization **from 29.4% to 6.0%** compared with WGC.

GPU utilization covers the entire graphics card, including the test harness and other running applications. Eco suspends redundant native RDP output and also affects the source application's frame submission rate.

### RAM and VRAM usage

On the Ryzen 7 9800X3D system with 64 GB of RAM and an RTX 5070 Ti 16 GB, the host's median private working set was **20.1 MiB** across 24 samples when started hidden with no background session connected.

The connected measurements below use WGC preview throughout. All values are median private working set and dedicated GPU memory usage for the AlongDesk process group, in MiB.

| Background display | RDP RAM | RDP VRAM | Full RAM | Full VRAM |
|---|---:|---:|---:|---:|
| 1080p 144 Hz | 222.0 | 129.8 | 81.4 | 83.9 |
| 1440p 240 Hz | 263.3 | 188.7 | 118.9 | 129.8 |
| 4K 240 Hz | 306.0 | 404.4 | 168.3 | 248.0 |

On the same system, Full's automatic mode selected DXGI at 1440p 240 Hz and used 116.6 MiB of RAM and 114.8 MiB of dedicated GPU memory.

These figures cover the host and its capture, automation, and supporting processes. Windows system processes and user applications in the background session consume additional resources.

<details>
<summary><b>Cross-session latency and transport comparison</b></summary>

Nine representative 16:9 display modes were tested on the Ryzen 7 9800X3D and RTX 5070 Ti 16 GB system described above with the 4K 240 Hz monitor.

**RDP child session**

| Preview mode | Mean target FPS achieved | Cross-session P50 | Cross-session P95 |
|---|---:|---:|---:|
| Native RDP | 66.3% | 6.01 ms | 13.56 ms |
| WGC | 99.8% | 3.72 ms | 5.17 ms |
| DXGI low latency | 97.9% | 2.74 ms | 4.94 ms |
| DXGI synchronized | 95.9% | 3.65 ms | 5.76 ms |
| Eco power saving | 18.3% | — | — |

**Full headless interactive session**

| Preview mode | Mean target FPS achieved | Cross-session P50 | Cross-session P95 |
|---|---:|---:|---:|
| Automatic | 99.2% | 1.21 ms | 4.33 ms |
| WGC | 99.8% | 1.20 ms | 4.36 ms |
| DXGI synchronized | 99.9% | 3.65 ms | 5.09 ms |

The frame rate percentage is the mean of each display mode's visible FPS divided by its target refresh rate. Each latency column reports the median of the corresponding per-mode percentile.

Cross-session latency measures the interval from composition in the background session to the first observation of the same frame in the main session. It excludes physical scanout and panel response time.

At 4K 240 Hz, median cross-session latency was 2.41 ms with RDP DXGI low latency and 2.07 ms with Full WGC.

Eco suspends native RDP output, preventing the same independent background readback. Cross-session latency is therefore unavailable for that mode.

</details>

<details>
<summary><b>Custom refresh rates and 8K background output</b></summary>

These tests used the same Windows 11 Pro 25H2 system with a Ryzen 7 9800X3D, RTX 5070 Ti 16 GB, and 64 GB of RAM. The viewer was moved off-screen while the harness sampled the background session's composited output independently.

| Route | Background display | Duration | Measured output |
|---|---|---:|---:|
| RDP | 3008×1692 @ 421 Hz | 10 seconds | 420.90 FPS |
| Full | 3008×1692 @ 421 Hz | 10 seconds | 418.90 FPS |
| Full | 7680×4320 @ 480 Hz | 40 seconds | 479.00 FPS |

These results demonstrate custom display modes and high-refresh-rate output within the background session. The physical monitor was limited to 4K at 240 Hz, and visible output on the main display remains subject to the display hardware.

</details>

<details>
<summary><b>Measurement methodology and local testing</b></summary>

Standard tests ran a D3D11 scene with unique frame IDs in the background session. The harness sampled both composited outputs and removed duplicate frames.

Matching frame IDs and timestamps provided cross-session latency measurements. Resource sampling recorded private working sets, dedicated GPU memory, and utilization across the entire NVIDIA GPU.

Each standard test case retained one valid 30-second run. Independent readback tools can coalesce consecutive updates, so a shortfall in observed FPS cannot be attributed entirely to dropped frames in the transport.

To compare preview modes on your PC, open the regular viewer while the background session is idle. Select **Compare previews**, choose a test frame rate, and select **Run comparison**.

You can also run the comparison from the command line.

```powershell
.\alongdeskctl.exe viewer.benchmark --params '{"fps":144}' --timeout 75
```

The built-in comparison uses a scrolling test pattern for local comparisons between preview modes. Its source and sampling method differ from the D3D11 experiments above.

Keep the viewer fully visible, opaque, unobstructed, and configured for aspect-ratio scaling during the test.

[RDP and GPU preview measurements](docs/rdp-child-session.md) · [Full and audio test results](HeadlessSession/docs/testing.md)

</details>

## Integration

Both session routes share the same automation interfaces. MCP clients can launch the bundled server directly, local agents can use the skill and CLI, and long-running applications can connect through the Python or C# client.

### MCP server

The release includes a standard stdio MCP server. The recommended `agent` toolset gives general-purpose AI agents 10 tools. Six manage automation tasks and four list recording sources, start recording, check progress and stop recording.

Replace the executable path below with the actual location of your extracted release.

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

In `agent` mode, the host maintains task context across calls and supports execution receipts and post-action screenshots. The default `all` toolset exposes 31 tools for finer-grained control.

[MCP configuration and tool reference](docs/mcp-computer-use.md)

### Agent skill and CLI

AlongDesk provides a shared [SKILL.md](SKILL.md) for Codex, DeepSeek Harness, Claude Code, and Antigravity. Install the skill from the extracted release directory using PowerShell 7:

```powershell
pwsh -NoProfile -File .\skills\alongdesk\install-skill.ps1 -Target all
```

Check the current host and background task status:

```powershell
.\alongdeskctl.exe computer.status
```

The installer deploys the skill to the user-level skill directories of the supported agents. From a source checkout, use `.\scripts\install-skill.ps1` as the installer path.

You can also create a managed task directly from the CLI without installing the skill.

```powershell
.\alongdeskctl.exe computer.open --json '{"openRequestId":"task-01"}'
```

[Agent integration guide](docs/computer-agent.md) · [Host and CLI reference](docs/interfaces.md)

### Python and C# SDKs

The Python client in `examples/alongdesk_client.py` supports direct Worker connections, UI observation, keyboard and mouse input, screenshots, and shared-memory window streams. Frames can be processed with NumPy, OpenCV, and other image-processing tools.

The C# client targets .NET 10. The release includes `sdk/AlongDesk.Client.dll` and runnable examples for integration into long-running applications and automation tools.

[Worker and Python interfaces](docs/executor-interface.md) · [C# client quick start](docs/client-quickstart.md)

## Comparison

| Feature | Virtual<br>desktops | Messages /<br>injection | VM | Modified<br>termsrv.dll | Native RDP<br>child session | AlongDesk |
|---|:---:|:---:|:---:|:---:|:---:|:---:|
| Independent input and focus | No | Varies | Yes | Yes | Yes | Yes |
| Reuse local environment | Yes | Yes | Setup | Yes | Yes | Yes |
| Native headless session | — | — | — | No | No | Full |
| Shared GPU textures | — | — | Varies | Extra setup | No | Yes |
| Session audio | Shared | Shared | Separate | Redirected | Redirected | Full mixer |
| Built-in Computer Use | No | No | No | No | No | Yes |
| No extra drivers | Yes | Varies | Varies | Yes | Yes | Yes |
| No system file changes | Yes | Varies | Yes | No | Yes | Yes |
| Separate OS sandbox | No | No | Yes | No | No | No |

A native Windows RDP loopback child session already provides independent input and foreground focus while sharing the current user's applications and files. AlongDesk adds cross-session GPU texture sharing, built-in automation, and manual takeover. Full also runs independently of the RDP control stack and offers separate volume controls for each session.

## Architecture

AlongDesk manages Windows sessions, cross-session graphics transport, keyboard and mouse input, and automation execution. WinPcmFork handles audio routing for Full sessions. External agents and clients implement application-specific logic.

```text
One Windows PC · Current user account
│
├── Main session
│   ├── Physical input, active input method and foreground apps
│   ├── AlongDesk.exe · Host and viewer
│   └── AI agent / MCP / CLI / SDK
│
│       ▲ Frames, UI information and execution receipts
│       │
│       │ WGC / DXGI capture
│       │ Cross-session D3D11 shared textures
│       │ Local IPC and input control
│       ▼
│
└── Background session · RDP or Full
    ├── Independent desktop, input queues and foreground focus
    ├── Windows applications, DWM composition and GPU rendering
    ├── WinPcmFork · Cross-session audio routing for Full
    └── alongdesk-worker.exe · Automation runtime
```

<details>
<summary><b>1. Host, Worker, and session lifecycle</b></summary>

`AlongDesk.exe` runs in the main session and manages credentials, connections, the viewer, GPU previews, and managed automation tasks.

`alongdesk-worker.exe` performs different roles according to its launch arguments, including background automation, RDP capture, and in-session control for Full. Each role starts on demand and manages its own communication and shutdown.

```mermaid
flowchart TB
    subgraph MAIN["Main session"]
        USER["User"]
        CLIENT["AI agent / MCP / CLI / SDK"]
        HOST["AlongDesk Host"]
        VIEW["GPU viewer"]
    end

    subgraph SERVICE["System service session"]
        BROKER["FullBroker"]
    end

    subgraph BACKGROUND["Background session"]
        SEAT["Full Seat"]
        WORKER["Worker"]
        CAPTURE["Capture"]
        APP["Windows applications"]
    end

    USER --> HOST
    CLIENT --> HOST
    HOST -->|"RDP child session"| APP
    HOST -->|"Full"| BROKER
    BROKER --> SEAT
    HOST <-->|"Local IPC"| WORKER
    WORKER --> APP
    APP --> CAPTURE
    CAPTURE -->|"Shared GPU textures"| VIEW
```

The viewer, automation task, and background Windows login have independent lifecycles.

| Action | Background login | Open applications | Automation |
|---|---|---|---|
| Hide window | Retained | Running | Running |
| Pause and take over | Retained | Running | Paused |
| Stop automation | Retained | Running | Stopped |
| Disconnect | Retained | Preserved | Stopped |
| End session | Signed out | Closed | Stopped |

Hiding the viewer allows unnecessary preview capture to stop. Reconnecting can reuse an existing login. Ending the session signs the user out of that session and releases its application resources.

[Host and session interfaces](docs/interfaces.md)

</details>

<details>
<summary><b>2. RDP and Full session creation</b></summary>

The RDP route enables Windows child sessions through `WTSEnableChildSessions`. It creates the Microsoft RDP ActiveX control on demand and connects through the local loopback address with the `ConnectToChildSession` property enabled.

The Full route dynamically checks the Windows headless session APIs through `FullHost.dll`. A protected runtime directory and a temporary system service handle the sign-in process.

```text
Main session · AlongDesk Host
    │
    ├── Check system exports and credentials
    ├── Prepare a protected runtime directory
    │
    ▼
Session 0 · FullBroker
    │
    ├── Bind to the active console
    ├── Create a Full headless interactive session
    ├── Validate the new session identity
    │
    ▼
Background session · Full Seat
    │
    ├── Display mode and input control
    ├── Audio state and automation receipts
    └── Establish trusted communication
```

The host and Full Seat communicate over named pipes. They verify process identity, session ID, and logon timestamp to ensure control requests reach the current login instance.

Disconnecting preserves the Full login and its controller. Signing out invokes the system stop API. Cleanup and audio recovery proceed after the login has been confirmed to have ended.

[Full implementation and validation](HeadlessSession/docs/design.md) · [Session routes](docs/session-routes.md)

</details>

<details>
<summary><b>3. Shared GPU textures and the 0.221 ms internal transfer measurement</b></summary>

Interactive viewing and automation capture use separate graphics channels. The viewer receives a preview of the entire session, while automation clients can read consecutive frames from individual windows.

```mermaid
flowchart LR
    SCENE["Background session graphics"]
    SCENE --> CAP["WGC / DXGI"]
    CAP --> GPU["D3D11 shared texture"]
    GPU --> VIEW["Main session swap chain"]
    CAP -.-> MEM["Shared-memory fallback"]
    MEM --> VIEW

    SCENE --> WIN["Per-window WGC"]
    WIN --> FRAME["Shared-memory frame stream"]
    FRAME --> CV["Python / C# / OpenCV"]
```

The capture and presentation endpoints use adapter LUIDs to identify a common GPU. The background session copies the image into a shared D3D11 texture. The main session acquires it through a keyed mutex and submits it to the swap chain.

DXGI capture supports GPU composition of a separate hardware cursor. The preview prioritizes the latest frame and can skip older unconsumed frames when the viewer is busy.

On the RDP route, DXGI can fall back to WGC and then native RDP graphics. Full's automatic mode tries DXGI first, followed by WGC with shared textures and, if necessary, rate-limited shared-memory transfer.

**Internal transfer timing**

The timing experiment used an RTX 5070 Ti 16 GB, a 4K 240 Hz monitor, and a 2560×1440 background session at 240 Hz in RDP DXGI low-latency mode.

A separate 7-second trace yielded 1,628 valid matched frames.

| Processing stage | Median time |
|---|---:|
| Acquire captured texture | 0.038 ms |
| Submit shared-texture copy | 0.010 ms |
| Cross-session texture handoff | 0.076 ms |
| Host copy and submission preparation | 0.081 ms |
| Total internal transfer | 0.221 ms |

The total is the median of the per-frame sums. It differs from the sum of the individual stage medians.

This measurement covers software processing from frame acquisition until immediately before the host calls the presentation API. Session refresh, Windows composition, and main-display scheduling add to the final visible latency.

[RDP and GPU preview implementation](docs/rdp-child-session.md) · [Earlier experimental results](docs/rdp-evidence.md)

</details>

<details>
<summary><b>4. WinPcmFork pre-mix audio routing</b></summary>

On the tested Windows system, signing in to a Full session caused Windows Audio to switch its primary audio session. The resulting audio policy muted playback streams from the original main session.

[WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) integrates an audio processing module into the Windows shared-mode audio engine. It separates playback streams before endpoint mixing and third-party audio effects, then uses system audio events to identify the session that owns each stream.

```text
Main session applications       Full session applications
    │                               │
    ▼                               ▼
Pre-mix stream separation       Full stream identification
    │                               │
Main session gain               Full session gain
    │                               │
Session 0 clock-matched relay       │
    │                               │
    └───────────────┬───────────────┘
                    ▼
       System effects and physical output
```

Main session audio stays enabled by default, while Full starts muted. Each session has independent gain control, existing per-application volume controls remain available, and both sessions share the physical speaker or headphone master volume.

Audio samples remain within the Windows audio engine for processing. The implementation requires neither a virtual audio driver nor injection into target applications.

When the default playback device changes, the host reports whether the audio route needs rebinding. After confirmed Full sign-out, it checks main session audio and attempts recovery when configured and necessary.

[Audio routing](HeadlessSession/docs/audio-relay.md) · [Audio tests and validation](HeadlessSession/docs/testing.md)

</details>

<details>
<summary><b>5. Computer Use runtime, compound actions, and receipts</b></summary>

The automation runtime supports managed and direct connections. In managed mode, the host retains task context and recent execution records for MCP and CLI agents. Direct connections support long-running Python and C# clients.

Actions and control signals use separate communication channels. Pause, cancellation, and input release can therefore be processed independently of ordinary actions.

```mermaid
flowchart TB
    AGENT["MCP / CLI"] --> HOST["Managed tasks and receipts"]
    HOST --> ACTION["Action channel"]
    HOST --> CONTROL["Control channel"]
    SDK["Python / C# SDK"] --> ACTION
    SDK --> CONTROL

    ACTION --> WORKER["Background Worker"]
    CONTROL --> WORKER

    WORKER --> UIA["UI Automation"]
    WORKER --> IMAGE["Window and session screenshots"]
    WORKER --> INPUT["Keyboard and mouse input"]
    WORKER --> STREAM["Independent window stream"]
```

Observation uses Windows UI Automation with batched property retrieval, pruning of irrelevant containers, and on-demand screenshots.

Compound actions support 1–16 steps. Within a sequence, `window.wait` can wait for a new modal dialog and transfer the active target so subsequent input reaches the intended window.

Each operation has an `operationId`. Its receipt reports input dispatch, completed steps, and subsequent observations separately. Clients can query existing receipts after a timeout or connection loss before deciding whether to retry.

The independent window stream uses the `ADFRM001` double-buffered shared-memory format and supports 1–120 FPS for external computer vision applications.

[Agent protocol](docs/computer-agent.md) · [Worker interfaces](docs/executor-interface.md) · [Input reference](docs/input.md)

</details>

## Usage boundaries

AlongDesk uses native Windows session and graphics capabilities. It requires no kernel driver installation, DLL injection into target applications, or modification of Windows Remote Desktop system files.

The main and background sessions run under the same Windows user account and share its file access and account permissions. Do not use the background session as a security sandbox for untrusted programs.

Some applications allow only one instance per user account. For browsers such as Chrome and Edge, use a separate profile directory to prevent an existing instance from taking over newly launched windows.

A single host and user account manage one background login session at a time. Save your work and end the current background session before switching routes.

[Security](SECURITY.md) · [Use cases](docs/scenarios.md) · [Diagnostics and repair](docs/diagnostics.md)

## Documentation and building

<details>
<summary><b>User guides and technical documentation</b></summary>

| Usage and configuration | Development and integration |
|---|---|
| [User guide](docs/usage.md) | [Agent integration](docs/computer-agent.md) |
| [Session routes and upgrades](docs/session-routes.md) | [MCP and Computer Use](docs/mcp-computer-use.md) |
| [Use cases](docs/scenarios.md) | [Host and CLI reference](docs/interfaces.md) |
| [Diagnostics and repair](docs/diagnostics.md) | [Worker and extended capabilities](docs/executor-interface.md) |
| [Keyboard, mouse, and input methods](docs/input.md) | [C# client quick start](docs/client-quickstart.md) |
| [Full user guide](HeadlessSession/README.md) | [Interface naming conventions](docs/interface-naming.md) |

| Implementation | Testing and release |
|---|---|
| [RDP child sessions and GPU previews](docs/rdp-child-session.md) | [RDP experimental results](docs/rdp-evidence.md) |
| [Full implementation and validation](HeadlessSession/docs/design.md) | [Full test results](HeadlessSession/docs/testing.md) |
| [Cross-session audio routing](HeadlessSession/docs/audio-relay.md) | [Build and release](docs/release.md) |

</details>

<details>
<summary><b>Build from source</b></summary>

Building requires Windows x64, PowerShell 7, a stable .NET SDK 10.0.x, Visual Studio C++ x64 Build Tools, Windows SDK 10.0.26100.0, and CMake 3.21 or later with CTest.

Initialize the WinPcmFork submodule from the repository root.

```powershell
git submodule update --init --recursive
```

Build the managed projects.

```powershell
dotnet build .\AlongDesk.sln -c Release
```

The packaging script builds both native components and generates the release archive.

```powershell
.\scripts\package.ps1 -OutputDirectory .\artifacts\release
```

See the [build and release guide](docs/release.md) for dependency requirements, native compilation, and release validation.

</details>

## License and thanks

AlongDesk is distributed under the [GPL-3.0-only](LICENSE) license. The [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) cross-session audio component is independently licensed under MIT.

[Third-party notices](THIRD_PARTY.md) · [Security](SECURITY.md)

Thanks: [LINUX DO](https://linux.do)
