# AlongDesk

### Give background apps a foreground of their own.

**One Windows PC, two independent desktops — let AI agents and automation work in their own desktop while you keep your mouse, keyboard, and window focus.**

[![Release](https://img.shields.io/github/v/release/HaoW-Tao/AlongDesk?label=Release)](https://github.com/HaoW-Tao/AlongDesk/releases)
[![Stars](https://img.shields.io/github/stars/HaoW-Tao/AlongDesk?style=flat&label=Stars&color=EAB308)](https://github.com/HaoW-Tao/AlongDesk/stargazers)
![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4)
![Architecture](https://img.shields.io/badge/Driverless-Zero%20Injection-2EA043)
![Agent Ready](https://img.shields.io/badge/AI%20Agent-MCP%20%C2%B7%20Skill%20%C2%B7%20SDK-7C3AED)
[![License](https://img.shields.io/badge/License-GPL--3.0-blue)](LICENSE)

**English** · [简体中文](README.zh-CN.md) · [Download for Windows](https://github.com/HaoW-Tao/AlongDesk/releases) · [Benchmarks](#measured-performance-breaking-past-native-rdp) · [Architecture Deep Dive](#architecture--systems-engineering-click-to-expand) · [Quick Start](#quick-start) · [Connect AI Agents](#connect-ai-agents-and-code) · [Usage Guide](docs/usage.md)

AlongDesk branches a second full interactive desktop directly at the **Windows Session layer** under your existing user account. Both desktops share your installed software, sign-in profiles, and local files without VM images or environment rebuilds — while the companion desktop gets its own cursor, keyboard queue, and foreground window focus, powered by **multi-path cross-session D3D11 GPU shared-texture transport**, **independent full-featured input (with 3D relative mouse and IME isolation)**, a built-in **background Computer Use runtime**, and per-desktop audio routing on the `full` route via our self-developed **[WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork)** pre-mix audio engine:

| 🖥️ Main Desktop · `Session 1` (Your Everyday Foreground) | ⚡ Companion Desktop · `Session N` (Dedicated Background Foreground) |
| :--- | :--- |
| **Keep 100% of your mouse, keyboard & focus**: code, join calls, chat, or play fullscreen games with zero IME or clipboard interference | **Its own cursor & active window**: independent focus, 5-button mouse, dual-axis wheel, `Ctrl+Alt+M` 3D relative mouse, and US keyboard lock |
| **4 live viewing postures**: standard window, always-on-top PiP, **translucent click-through Ghost overlay**, or hidden in the system tray | **Full GPU rendering even when hidden**: minimizing or hiding the viewer never stalls companion DWM composition or 3D hardware acceleration |
| **Instant human takeover**: click **Pause and take over** on the toolbar whenever a login or prompt needs you, then resume in one click | **Built-in AI Computer Use**: millisecond pruned UIA control trees + on-demand vision + native File-dialog focus handoff + idempotent receipts |

---

## Why AlongDesk?

Running AI Computer Use, GUI automation, or unattended desktop workflows on Windows usually forces an ugly compromise: run on your main desktop and lose your physical cursor and active window focus, or boot a VM / Windows Sandbox that burns gigabytes of RAM and lacks your apps, credentials, and files. Built-in `Win + Tab` virtual desktops do not solve this either — they still share a single Windows Session, cursor, and foreground queue, so one background click immediately steals focus from what you are typing.

| Capability | `Win + Tab` Virtual Desktops | Window Messages / DLL Injection | VM / Windows Sandbox | Patched `termsrv.dll` / Virtual Drivers | **AlongDesk** |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Independent cursor, keyboard queue & foreground focus** | ❌ Shared focus & cursor | ⚠️ Stalls or drops input minimized | ✅ | ✅ | **✅ Native session-level isolation** |
| **Immediate access to existing apps, profiles & files** | ✅ | ✅ | ❌ Reinstall & sync files | ✅ | **✅ Zero reinstall, shared account** |
| **Runtime overhead (no guest OS required)** | Minimal | Minimal | ❌ Multi-GB RAM & VRAM | Low | **✅ Lightweight host (`20 MiB` idle)** |
| **High-refresh cross-session GPU preview (>60 Hz)** | — | — | ⚠️ Depends on GPU passthrough | ❌ Capped by RDP graphics stack | **✅ WGC / DXGI + D3D11 shared textures** |
| **Independent per-desktop audio control** | ❌ | ❌ | ✅ | ⚠️ Basic redirection only | **✅ Self-developed [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) ([`full` route](#4-per-desktop-independent-audio-routing-full-route))** |
| **Built-in AI Computer Use (MCP / Skill / SDK)** | ❌ | ❌ | ❌ Custom bridge required | ❌ | **✅ UIA-first + vision + receipts + takeover** |
| **Zero kernel drivers, zero injection, zero OS file patches** | ✅ | ❌ Triggers anti-cheat / crashes | ✅ | ❌ Breaks on Windows Update | **✅ Pure native Windows mechanisms** |
| **OS / account security sandbox against untrusted code** | ❌ | ❌ | ✅ | ❌ | ❌ *Shares current user account* |

---

## Core Advantages

### 1. One Host, Two Native Session Routes (`rdp` + `full`)

A single `AlongDesk.exe` Host unifies two native Windows session backends. Both routes support **common presets as well as custom resolutions (`640–8192` × `480–8192`, spanning 16:9, 16:10, 21:9 ultrawide, `5K`, and `8K`) and custom refresh rates (`Hz`)**, while sharing settings, local DPAPI encrypted credentials, the cross-session GPU preview engine, Worker, CLI, SDK, MCP tool names, and Computer Use protocol (see [Session Routes and Upgrading](docs/session-routes.md)):

| Route | Positioning & Best Fit | Underlying Mechanism & Runtime Highlights |
| :--- | :--- | :--- |
| **`rdp`** (default) | Broadest Windows compatibility; start here | Built on `WTSEnableChildSessions` and an on-demand RDP ActiveX control. Supports **passwordless local accounts**, automatically configures connection refresh pacing from your preset or custom `Hz` (restoring registry state once connected), and switches live between native RDP, GPU shared-texture previews, and `Eco` view-only power saving. |
| **`full`** (optional) | Native headless high-refresh display & per-desktop audio | Built on `EXPERIMENTAL_WTSCreateHeadlessSession`, a temporary Session 0 Broker, and an in-session authenticated Seat with zero RDP controls. Supports preset and custom resolutions and refresh rates (verified against Windows display readback) and enables per-desktop audio routing by default. |

### 2. Multi-Path, High-Performance Cross-Session Display Transport

- **Dual WGC + DXGI GPU capture with layered fallback**: Captures companion desktop frames via **WGC (`Windows Graphics Capture`)** or **DXGI Output Duplication** (with HLSL shader hardware cursor composition), coexisting cleanly alongside downstream window-level WGC capture tools. Retains native `rdp` fallback, view-only `Eco` power saving (pausing redundant background native output), and `full` `Auto` multi-stage negotiation (`Same-GPU DXGI` → `WGC GPU` → `CPU shared-memory` fallback).
- **Zero-encode cross-session D3D11 shared textures**: Captured GPU textures hand off directly into the main-session swap chain via a cross-session D3D11 keyed-mutex shared texture — eliminating full-frame CPU readbacks and video codecs (`0.221 ms` median internal capture-to-Host-`Present` preparation at `2K 240Hz`).
- **Multi-GPU `AdapterLUID` negotiation, adaptive pacing & no software FPS cap**: Automatically negotiates a common hardware adapter across iGPU + dGPU / multi-GPU setups; opaque RDP WGC viewers dynamically adapt presentation pacing to the host monitor's refresh rate and incoming frame supply. No artificial refresh-rate whitelist restricts your setup — throughput scales directly with your hardware and Windows display scheduling.

### 3. Independent Full-Featured Input, 3D Relative Mouse & IME Isolation

- **Independent cursor, focus & smart viewport mapping**: The companion desktop maintains its own active window, pointer coordinates, and held-key state; smart aspect-ratio scaling, 1:1 pixel mode, and cropped viewports map clicks and drags accurately without distortion.
- **5-button mouse, dual-axis scroll & 3D relative mouse capture**: Both routes support five mouse buttons (`left/right/middle/x1/x2`), vertical/horizontal scrolling, and `sendInput` / `rdp` scan-code channels. Focus an interactive GPU preview and press **`Ctrl+Alt+M`** to confine the local cursor and stream unscaled relative motion for 3D games and DCC viewports (**`Esc`** or focus loss releases immediately).
- **Task-scoped US keyboard lock & click-shielded human takeover**: Automation locks a plain US keyboard layout in the companion desktop by default (restoring on close) so East Asian IME candidate popups never swallow shortcuts while your main desktop keeps its normal IME; automatically shields the viewer against stray clicks during tasks and lets you step in anytime via toolbar **Pause and take over** (or an optional global hotkey, preset `Ctrl+Shift+Space`).

### 4. Per-Desktop Independent Audio Routing (`full` Route)

Creating a Windows `full` headless interactive session normally zeroes out the primary console's policy audio gain, muting your main desktop. AlongDesk integrates **[WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork)** — our self-developed, MIT-licensed, driverless, zero-injection pre-mix PCM fork engine mounted at the front of `audiodg.exe`'s shared-mode SFX chain with zero-drift Session 0 same-clock relay:

- **Separate Windows Volume Mixer sliders**: Exposes independent **`AlongDesk · 主桌面`** (Main Desktop) and **`AlongDesk · Full`** master sliders inside Windows Volume Mixer while preserving per-application volume controls and third-party audio effects.
- **Muted start, automatic endpoint migration & recovery**: Full starts muted by default so background apps never startle you (first-time installation or update of the audio effect briefly restarts `Windows Audio` once); switching headsets or speakers automatically migrates the binding on the next routed login, and confirmed sign-out probes console output and recovers audio services if persistent silence is detected (see [Cross-Session Audio Relay](HeadlessSession/docs/audio-relay.md)).

### 5. Background Computer Use Built for Real Workflows

- **UIA-first semantics + on-demand vision**: Prefetches and prunes empty containers from Windows UI Automation trees (Win32, WPF, WinForms, WebView2, and XAML) in milliseconds to save vision tokens, falling back to per-window WGC or full companion-desktop screenshots for custom canvases, tray icons, and games.
- **Compound `steps`, native File dialog handoff & idempotent receipts**: Chain 1–16 steps in one request with automatic focus handoff across modal popups and native Windows *Open / Save As* file dialogs. Query `dispatch` receipts by `operationId` after timeouts so agents never blindly replay side-effect clicks.
- **Startup suppression & per-app profile sandboxes**: Optionally suppresses standard login startup entries on new companion sessions (restoring automatically after readiness) and isolates per-app `AppData` / `Temp` folders via `profileName` for side-by-side multi-instance execution under one Windows account.

### 6. Guided Environment Diagnostics & Controlled Remediation

A built-in bilingual **Diagnose & Repair** center (toolbar, tray, offline CLI `alongdeskctl.exe diagnostic.check`, and standalone `AlongDesk-环境诊断与修复.cmd`) inspects RDP service chains, LSA Guest mapping, Microsoft account `Windows Hello`-only sign-in restrictions, Full Broker startup stages, GPU fallback reasons (such as ~30 FPS memory-transfer fallback), and audio endpoint changes. Every system repair clearly explains its root cause, impact scope, and whether and how it can be rolled back before explicit confirmation — never silently rewriting sign-in policies — backed by an out-of-process `--watch-policy` guardian for temporary policy leases and sanitized ZIP bundle export (see [Logs and Diagnostics](docs/diagnostics.md)).

---

## Measured Performance: Breaking Past Native RDP

> **v1.0.0 Testbed**: Windows 11 Pro 25H2 (`26200.9711`) · Ryzen 7 9800X3D · GeForce RTX 5070 Ti · 64 GB RAM · Primary display `3840×2160 @ 240 Hz` · Main-desktop preview viewport `1280×720`. A full-screen D3D11 dynamic scene stamps a unique ID onto every frame for **30 seconds** per tier; frame IDs are read back after composition on both desktops and matched 1:1 (reporting **main-display visible distinct FPS** and **companion-composited → main-composited cross-session median latency**).

### Head-to-Head on the Same Hardware: AlongDesk GPU Transport vs. Native Windows RDP

The legacy Windows RDP graphics stack hits severe frame-skipping ceilings at high resolutions and refresh rates (dropping to `85.1 FPS` at `4K 240Hz`). Switching to AlongDesk's cross-session D3D11 shared-texture pipeline sustains target refresh rates across both `rdp` and `full` routes while cutting cross-session delivery latency down to **1–3 ms**:

| Companion Display Tier | Native Windows RDP | AlongDesk `rdp` · WGC (Full-Rate) | AlongDesk `rdp` · DXGI (Low-Latency) | AlongDesk `full` · Headless GPU (WGC) |
| :--- | :---: | :---: | :---: | :---: |
| **`1920×1080 @ 144 Hz`** | 91.4 FPS · `5.13 ms` | **143.9 FPS** · `1.85 ms` | **139.9 FPS** · `2.56 ms` | **144.0 FPS · `1.16 ms`** |
| **`1920×1080 @ 240 Hz`** | 105.8 FPS · `5.15 ms` | **237.2 FPS** · `5.03 ms` | **234.6 FPS · `2.28 ms`** | **239.0 FPS · `2.62 ms`** |
| **`2560×1440 @ 165 Hz`** | 90.8 FPS · `6.63 ms` | **164.7 FPS** · `2.57 ms` | **161.9 FPS** · `2.82 ms` | **165.0 FPS · `1.48 ms`** |
| **`2560×1440 @ 240 Hz`** | 102.1 FPS · `6.01 ms` | **239.9 FPS** · `5.34 ms` | **232.6 FPS · `3.19 ms`** | **238.7 FPS · `1.96 ms`** |
| **`3840×2160 @ 120 Hz`** | 70.3 FPS · `11.33 ms` | **119.9 FPS** · `3.72 ms` | **117.8 FPS · `2.32 ms`** | **120.0 FPS · `1.02 ms`** |
| **`3840×2160 @ 240 Hz`** | 85.1 FPS · `9.46 ms` | **240.0 FPS** · `8.40 ms` | **234.3 FPS · `2.41 ms`** | **238.7 FPS · `2.07 ms`** |

- **80-tier matrix coverage + custom dimensions & Hz without artificial caps**: Across **40 tiers per route** from `720p@60Hz` to `4K@240Hz` (covering 16:9, 16:10 laptop, and `3440×1440` 21:9 ultrawide aspect ratios), both routes reached **≥ 99% of target visible distinct FPS in 39 / 40 tiers**. Arbitrary custom modes were also verified live, including **`3008×1692 @ 421 Hz`** (~`420 FPS` distinct output) and **`8K (7680×4320) @ 480 Hz`** (`479.0 FPS` sustained 40-second companion output on `full`, with the `240Hz` main monitor receiving a locked `239.9 FPS`).
- **`0.221 ms` internal GPU transport overhead**: Across `1,628` stage-timed frames at `2K 240Hz`, AlongDesk's entire internal pipeline — capture acquire, GPU copy, cross-session keyed-mutex handoff (**`0.076 ms`**), and Host `Present` preparation — takes just **`0.221 ms` median** (~**2.5%** of the dual-desktop 240 Hz refresh budget).
- **Minimal idle & active footprint**: Disconnected Host private working set is **`20.1 MiB`**; active `2K 240Hz` preview uses **`117–271 MiB` RAM / `115–189 MiB` VRAM** across AlongDesk processes; switching an `rdp` background monitor to view-only `Eco` drops whole-GPU load in the `4K 240Hz` benchmark from **`29.4%` to `6.0%`**.

<details>
<summary><b>📊 Click to expand: Per-route scheme comparison tables, RAM/VRAM breakdown & 1-command local benchmark</b></summary>

#### 1. `rdp` Route — All 5 Preview Schemes Compared (9 Representative 16:9 Tiers)

| Metric | Native RDP | **WGC GPU (Recommended Default)** | **DXGI Low-Latency (Interactive)** | DXGI Synchronized | Eco (View-Only Power Save) |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Mean target visible FPS attainment** | 66.3% | **99.8%** | 97.9% | 95.9% | 18.4% (throttled) |
| **Mean 1-second FPS floor attainment** | 60.3% | **98.8%** | 93.8% | 93.8% | 17.7% |
| **Cross-session latency (P50 / P95)** | 6.01 / 13.56 ms | 3.72 / 5.17 ms | **2.74 / 4.94 ms** | 3.65 / 5.76 ms | — (native output paused) |
| **Source-to-main total (P50 / P95)** | 13.97 / 18.10 ms | 12.46 / 13.65 ms | **9.73 / 12.27 ms** | 18.71 / 21.00 ms | 33.59 / 36.45 ms |
| **Best suited for** | Compatibility fallback without shared GPU | Everyday viewing & locked full-rate smoothness | Live mouse/3D control or parallel window-level WGC tools | Paced queue comparison | Low-power unattended monitoring |

#### 2. `full` Route — All 3 GPU Schemes Compared (9 Representative 16:9 Tiers)

| Metric | **Auto (Selects DXGI Low-Latency)** | **WGC GPU** | DXGI Synchronized |
| :--- | :---: | :---: | :---: |
| **Mean target visible FPS attainment** | 99.2% | **99.8%** | **99.9%** |
| **Mean 1-second FPS floor attainment** | 95.0% | 97.8% | **98.9%** |
| **Cross-session latency (P50 / P95)** | **1.21 / 4.33 ms** | **1.20 / 4.36 ms** | 3.65 / 5.09 ms |
| **Source-to-main total (P50 / P95)** | 8.97 / **11.66 ms** | **8.66** / 11.79 ms | 10.93 / 12.73 ms |
| **Best suited for** | Default choice (tries same-GPU DXGI → WGC GPU → CPU memory fallback) | High-resolution locked full-rate viewing | Synchronized queue comparison |

#### 3. AlongDesk Process-Group RAM & Dedicated VRAM Footprint (Median)

| Workload / Display Tier | `rdp` Route (RAM / Dedicated VRAM) | `full` Route (RAM / Dedicated VRAM) | Scope |
| :--- | :---: | :---: | :--- |
| **Idle Host (disconnected)** | **20.1 MiB** / `0 MiB` | **20.1 MiB** / `0 MiB` | Management window open, no companion session |
| **`1920×1080 @ 144 Hz` active preview** | 222–226 MiB / 113–130 MiB | **76–81 MiB** / **76–84 MiB** | Sum of private working sets across Host + capture/Seat + helpers |
| **`2560×1440 @ 240 Hz` active preview** | 263–271 MiB / 174–189 MiB | **117–119 MiB** / **115–130 MiB** | ~`1.3 GiB` total system RAM if counting Windows companion OS processes |
| **`3840×2160 @ 240 Hz` active preview** | 306–311 MiB / 309–404 MiB | **126–168 MiB** / **216–248 MiB** | Continuous 4K 240 Hz full-load preview |

#### 4. Verify on Your Own Machine in One Command

With a ready, unobstructed, and idle companion desktop, click **Compare previews** on the toolbar or run:

```powershell
.\alongdeskctl.exe viewer.benchmark --params '{"fps":144}' --timeout 75
```

This renders a built-in GDI frame-numbered test pattern and measures visible distinct FPS and P95 latency across five RDP modes or three Full modes on your hardware. See [RDP Child Session Measurements](docs/rdp-child-session.md) and [Full Session & Audio Verification](HeadlessSession/docs/testing.md) for methodology details.

</details>

---

## Architecture & Systems Engineering (Click to Expand)

AlongDesk places its isolation boundary **below your Windows user account and filesystem, yet above the desktop surface and input queue** — separating concerns cleanly across `AlongDesk` (session lifecycle, GPU display, input & Computer Use), `WinPcmFork` (pre-mix cross-session audio), and downstream agents or automation apps:

```text
One Windows PC · One User Account (shared files, profiles & apps)
│
├── Main Session · WinSta0\Default (your everyday desktop)
│   ├── Physical mouse, keyboard & foreground apps (never interrupted)
│   └── AlongDesk.exe Viewer ◄──────┐  Window / PiP / Ghost / Tray
│                                   │
│                     [ Multi-Path WGC / DXGI Capture ]
│                     [ Cross-Session D3D11 Shared Texture ]
│                     [ Multi-GPU LUID & Pacing Control ]
│                                   │
└── Companion Session · WinSta0\Default ─┘  rdp Child OR full Headless
    ├── Independent focus, cursor, 5-button / 3D mouse & US layout lock
    ├── Self-developed WinPcmFork audio relay (full, separate sliders)
    └── alongdesk-worker.exe ◄── MCP / CLI Skill / 120FPS window stream
```

Expand any blueprint below to inspect the cross-session process topology, frame-timing budget, pre-mix audio graph, and dual-pipe automation engine:

<details>
<summary><b>🧩 1. Cross-Session Process Topology & 5 Decoupled Runtime Roles of <code>alongdesk-worker.exe</code></b></summary>

AlongDesk coordinates across four Windows OS boundaries — **Main Session (`Session 1`)**, **System Services (`Session 0`)**, **Companion Session (`Session N`)**, and the **Windows Audio Engine (`audiodg.exe`)**:

```mermaid
flowchart TB
    subgraph External["External Callers"]
        USER["Human Viewer & Manual Takeover"]
        AGENT["AI Agent · MCP / CLI Skill"]
        SDK["Downstream App · C# SDK / Python"]
    end

    subgraph MainSession["Main Desktop · Session 1"]
        HOST["AlongDesk.exe · Unified Host"]
        COORD["SessionCoordinator · Dual-Route Manager"]
        COMP["ComputerSessions · Managed Agent State"]
        VIEW["GpuPreview · D3D11 Swap-Chain Viewer"]
        SPK["DesktopSpeaker · Audio Route Controller"]
    end

    subgraph ServiceSession["System Service · Session 0"]
        BROKER["FullBroker.exe · Temporary Broker"]
        RX["WinPcmFork Same-Clock Receiver"]
    end

    subgraph CompanionSession["Companion Desktop · Session N"]
        SEAT["Full Seat · In-Session Controller"]
        CAP["PreviewCapture · WGC / DXGI Producer"]
        WORK["WorkerLoop · UIA / Input / Stream Engine"]
        APPS["Browsers / Games / Desktop Apps"]
    end

    subgraph AudioGraph["Windows Audio Engine · audiodg.exe"]
        APO["WinPcmForkEffect.dll · Pre-Mix SFX Fork"]
    end

    USER --> HOST
    AGENT --> HOST
    SDK --> HOST
    SDK -.->|"Dual Direct Pipes / 120FPS Shared Memory"| WORK

    HOST --> COORD
    HOST --> COMP
    HOST --> VIEW
    HOST --> SPK

    COORD -->|"WTSEnableChildSessions"| APPS
    COORD --> BROKER
    BROKER -->|"WTSCreateHeadlessSession"| SEAT
    BROKER --> RX

    SEAT --> APPS
    COMP --> WORK
    WORK --> APPS
    APPS --> CAP
    CAP -->|"Cross-Session D3D11 Keyed-Mutex Texture"| VIEW

    SPK --> APO
    RX --> APO
    APPS --> APO
```

To guarantee that **closing the preview window or stopping an AI agent never kills running companion apps or audio routing**, `alongdesk-worker.exe` splits into **5 isolated runtime roles** with independent lifetimes:

| Runtime Role | Location | Lifetime | Responsibility |
| :--- | :--- | :--- | :--- |
| **`--full-seat`** | Companion (`full`) | Entire Full login | Verifies pipe PID/SessionId/LogonTime handshake; handles display mode requests, mixer sync, manual input, and batch receipts |
| **`--rdp-preview`** | Companion | While GPU viewer is visible | Captures desktop frames via WGC / DXGI into the cross-session D3D11 shared texture; exits immediately when hidden |
| **`--pointer-seat`** | Companion (`rdp`) | On demand for extended pointer | Delivers X1/X2 side buttons, horizontal scroll, and unscaled 3D relative mouse motion beyond legacy RDP ActiveX limits |
| **`--launch-helper`** | Companion | Per-launch transient | Applies environment overrides, `profileName` sandbox directory redirection, and cross-session process creation |
| **Standard `WorkerLoop`** | Companion | During active automation | Hosts separate Action & Control pipes, pruned UIA trees, window captures, `ADFRM001` 120 FPS frame streams, and silent audio tap |

</details>

<details>
<summary><b>🔀 2. Dual Session Engine: Unifying <code>rdp</code> Child Sessions & <code>full</code> Headless Sessions with Crash-Safe Leases</b></summary>

`SessionCoordinator` abstracts both Windows session creation mechanisms behind `ISessionBackend`, so every CLI command, MCP tool, SDK call, and GPU preview mode works identically above the session layer:

```mermaid
flowchart LR
    API["Unified Surface · CLI / MCP / SDK / UI"] --> CO["SessionCoordinator"]
    CO --> RDP["RdpSessionBackend"]
    CO --> FULL["FullSessionBackend"]

    RDP --> R1["Crash-Guarded Hz & Blank-Password Leases"]
    R1 --> R2["WTSEnableChildSessions + ActiveX"]
    R2 --> DESK["Isolated Companion Desktop (Own WinSta0)"]

    FULL --> F1["FullHost.dll + ACL-Protected Run Folder"]
    F1 --> F2["Session 0 FullBroker.exe"]
    F2 --> F3["EXPERIMENTAL_WTSCreateHeadlessSession"]
    F3 --> F4["Authenticated Full Seat Handshake"]
    F4 --> DESK
```

- **Zero-residue temporary leases on `rdp`**: Requesting a high refresh rate (e.g. `144` / `240` / `480 Hz`) or connecting a passwordless local account writes `DisplayRefreshRate` / `DWMFRAMEINTERVAL` (`max(1, 1000 / hz)` ms) or the local blank-password sign-in allowance **only for the few seconds needed to establish the connection**, restoring original values immediately upon readiness, failure, or timeout — backed by a 20-second timer, startup recovery journal, and an out-of-process `--watch-policy` guardian that restores state even if the Host process is forcibly terminated.
- **Zero-RDP native headless path on `full`**: Host stages immutable native binaries inside ACL-restricted `%ProgramData%\AlongDesk\FullRuns\Full-<guid>`, spawns temporary Session 0 `FullBroker.exe` to create the headless session, and binds `--full-seat` by cross-checking named-pipe peer PID, Session ID, and logon timestamp — eliminating the RDP ActiveX stack completely.

</details>

<details>
<summary><b>⚡ 3. Cross-Session GPU Graphics Pipeline & the <code>0.221 ms</code> Frame-Lifecycle Budget</b></summary>

AlongDesk cleanly decouples **human interactive desktop viewing** from **high-frequency machine-vision window streaming** into non-interfering pipelines:

```mermaid
flowchart LR
    SCENE["Companion DWM / Target App Windows"]

    SCENE -->|"Monitor WGC / DXGI"| CAP["PreviewCapture (AlongDesk.Preview.dll)"]
    CAP -->|"Same-LUID GPU CopyResource"| SHARED["Cross-Session D3D11 Keyed-Mutex Texture"]
    CAP -.->|"No Shared GPU (~30FPS Fallback)"| SHM_FALL["Cross-Session Shared Memory"]
    SHARED --> SWAP["Host DXGI Swap Chain (Adaptive / Immediate)"]
    SHM_FALL --> SWAP

    SCENE -->|"Compatibility Fallback"| AX["Native RDP ActiveX Control"]

    SCENE -->|"Window-Level CreateForWindow"| FSTREAM["Worker FrameStreamService"]
    FSTREAM -->|"ADFRM001 v1 Double-Buffered SHM (1-120 FPS)"| CV["Python numpy / OpenCV / C# SDK"]
```

- **Where does every millisecond go across two Windows Sessions?** (Hardware-timestamped median breakdown across `1,628` paired frames at `2560×1440 @ 240 Hz`, DXGI Low-Latency):

```text
T0 Companion app submits new frame
 │  ├─ Companion display refresh & DWM wait .... 4.305 ms (tracks child Hz)
T1 Companion desktop frame ready
 │  ├─ [AlongDesk] DXGI / WGC frame acquire .... 0.038 ms ┐
 │  ├─ [AlongDesk] GPU copy to shared texture .. 0.010 ms │ Total AlongDesk
 │  ├─ [AlongDesk] Cross-session Mutex handoff . 0.076 ms │ 0.221 ms (~2.5%)
 │  └─ [AlongDesk] Host copy, crop & prep ...... 0.081 ms ┘
T2 Host calls swap-chain Present(0)
 │  └─ Main-desktop DWM pickup & 240Hz window .. 4.328 ms (min: 1.023 ms)
T3 Main-desktop composited image updated
```

- **Why frames never pile up into multi-second lag**: Single-slot keyed-mutex handoff paired with an `8 ms` producer lock-timeout skip and `Present(0)` + `SetMaximumFrameLatency(1)` ensures stale frames are dropped rather than queued whenever the host display is busy; the next capture immediately picks up Windows' coalesced latest frame. Opaque RDP WGC viewers also run `PreviewPacing`, engaging smooth 1-frame synchronized presentation when frame supply reaches `97%` of the host monitor's Hz and dropping back to immediate submission below `85%` or on stalls.

</details>

<details>
<summary><b>🔊 4. Solving Headless Console Silence: Self-Developed <code>WinPcmFork</code> Pre-Mix Audio Architecture (<code>full</code> Route)</b></summary>

- **The Windows OS problem**: Creating an interactive `full` headless session shifts Windows audio session focus away from the primary console and zeroes out your main desktop's policy gain — silencing your PC without a kernel virtual audio driver or invasive per-process DLL hooks.
- **AlongDesk × WinPcmFork driverless architecture**: Our MIT-licensed engine [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) mounts `WinPcmForkEffect.dll` transparently at the **front of `audiodg.exe`'s shared-mode SFX chain** (ahead of third-party spatial/sound-card effects and endpoint mixing), pairing `AudioSrv ETW` stream-to-session attribution with a Session 0 same-clock receiver to deliver zero-drift in-engine relay and a 3-tier volume hierarchy:

```text
Main-Desktop Apps (Music / Web / Calls)  Full Apps (Games / Web)
              │                                    │
              ▼                                    ▼
   audiodg.exe · WinPcmForkEffect       audiodg.exe · WinPcmForkEffect
   ├─ Keeps per-app Volume sliders      ├─ "AlongDesk · Full" gain (muted)
   ├─ "AlongDesk · 主桌面" master gain  └─ Keeps per-app Volume sliders
   └─ Pre-mix fork ─► Session 0 Same-Clock Receiver ┐
                                                    ▼
                            Third-Party Effects & Physical Speaker Master
```

- **Zero user-space PCM copying**: Audio samples never leave `audiodg.exe`; Host (`DesktopSpeaker`) and `Full Seat` exchange only lightweight volume, mute, and default-endpoint change flags (`fullAudioRebindRequired`) across 11 native `WPF_*` C APIs, followed by an automatic post-logoff `probe` check that recovers audio services if persistent console silence is detected.

</details>

<details>
<summary><b>🤖 5. Dual-Mode Computer Use Engine, Action/Control Pipes & Session Lifecycle State Machine</b></summary>

AlongDesk serves both **stateless turn-by-turn AI agents (MCP / CLI)** and **persistent high-frequency clients (C# / Python)** while separating long-running actions from instant preemption via independent named pipes:

```mermaid
flowchart TB
    subgraph AgentMode["Managed Mode · For AI Agents"]
        MCP_CLI["alongdesk-mcp (6 Tools) / alongdeskctl computer.*"]
        HOST_CS["Host ComputerSessions · Persistent Context & Idempotent Receipts"]
    end

    subgraph DirectMode["Direct Mode · For High-Frequency Tooling"]
        SDK_PY["AlongDesk.Client (.NET 10) / Python worker.bridge"]
    end

    MCP_CLI --> HOST_CS
    HOST_CS --> WC["WorkerClient"]
    SDK_PY --> WC

    WC -->|"Action Pipe"| LOOP["Companion WorkerLoop"]
    WC -->|"Dedicated Control Pipe (Instant Pause / Cancel / Input Release)"| LOOP

    LOOP --> UIA["Batch-Prefetched Pruned UIA Trees"]
    LOOP --> STEP["1-16 Compound steps + Native File-Dialog Handoff"]
    LOOP --> IME["Task-Scoped US Keyboard Lock (plainLayout) + Viewer Click Shield"]
```

- **Decoupled viewer, Worker, and session lifetimes**: Hiding the window, pausing an agent, or disconnecting the viewer never tears down your companion apps unless you explicitly end the desktop:

| User or Agent Action | Companion Login | Running Companion Apps | Automation Worker | `full` Audio Routing |
| :--- | :---: | :---: | :---: | :---: |
| **Hide to tray / switch to click-through Ghost** | ✅ Preserved | ✅ Full DWM & GPU rendering continues | ✅ Runs at full speed | ✅ Preserved |
| **Click "Pause and take over"** | ✅ Preserved | ✅ Open for manual mouse/keyboard | ⏸️ Paused & held keys released | ✅ Preserved |
| **Stop automation / `computer.close`** | ✅ Preserved | ✅ Preserved | ⏹️ Stopped & IME lock restored | ✅ Preserved |
| **Disconnect (`session.disconnect`)** | ✅ Signed in | ✅ Preserved (~`0.5s` reattach) | ⏹️ Stopped | ✅ Keeps device binding |
| **End desktop (`session.logoff`)** | 🔴 Signed out | 🔴 Closed | ⏹️ Stopped | 🔄 Unbinds & verifies console audio |

</details>

---

## Real-World Parallel Workflows

- **Uninterrupted AI Agent Computer Use**: Let Claude Desktop, Codex, Cursor, Claude Code, DeepSeek Harness, or Antigravity drive browsers, enterprise desktop apps, and native *Open / Save As* file dialogs inside the companion desktop while you keep coding, writing, or gaming on your main screen without a single stolen click.
- **Minimized-proof game & vision automation**: Stream `ADFRM001` shared-memory window frames at up to `120 FPS` straight into Python `numpy` / OpenCV or C# tools with 5-button and scan-code input; even with AlongDesk hidden in the system tray, 3D apps inside the companion desktop retain active foreground focus and full GPU frame rates.
- **Side-by-side heavy GUI batch jobs**: Run video exports, CAD/3D renders, client data pulls, or focus-sensitive test suites in the companion desktop, pin a translucent click-through `Ghost` HUD in the corner of your monitor to watch progress, and pause/take over instantly if a dialog needs human judgment.

---

## Quick Start

1. **Extract**: On **Windows 10 or Windows 11 (x64)**, extract `AlongDesk-1.0.0-win-x64.zip` completely, keeping the bundled .NET 10 `runtime/` folder beside the executables (zero separate runtime installs).
2. **Launch & connect**: Right-click `AlongDesk.exe` and choose **Run as administrator**, then click **Connect desktop** for the default `rdp` route (enable **GPU shared-texture preview** in Settings or the toolbar for high-refresh low-latency viewing). Pass `AlongDesk.exe --full` to select the `full` route (add `--connect` for automatic sign-in, or run `alongdeskctl.exe host.start` from an isolated terminal).
3. **Sign in & run apps**: Passwordless local accounts connect immediately on `rdp`; password-protected accounts (`full` requires a non-empty Windows password; a Windows Hello PIN cannot substitute for it) prompt once and can optionally store the credential locally via Windows DPAPI after verified sign-in. Once **Ready**, launch apps from **Launch app…** or the companion Start menu.

### Everyday Viewing & Control Cheat Sheet

| Control / Shortcut | Effect |
| :--- | :--- |
| **Window / PiP / Click-Through Ghost** | Switch live between a standard window, always-on-top picture-in-picture, and a **translucent click-through overlay** |
| **`Ctrl+Alt+M` (`Esc` to release)** | Capture/release unscaled relative mouse motion inside a focused interactive GPU preview for 3D camera control |
| **Pause & Take Over (Toolbar / Optional Hotkey)** | Click **Pause and take over** on the toolbar (or enable the optional global hotkey in Settings, preset `Ctrl+Shift+Space`) to pause automation, release held keys, and act manually |
| **Hide to tray / Disconnect / End desktop** | Hide to tray keeps everything running; Disconnect stops Worker while keeping companion apps alive; End desktop signs out |

See the [Usage Guide](docs/usage.md) for preset/custom resolutions and refresh rates, startup suppression, IME policies, and audio options.

---

## Connect AI Agents and Code

Both `rdp` and `full` routes expose the exact same integration surface (pass `"route": "full"` when opening or connecting; omitting `route` keeps the active route, defaulting to `"rdp"` on fresh installs):

### 1. MCP Server (Claude Desktop / Cursor / Windsurf / Cline)

Ships with a zero-dependency stdio MCP server `alongdesk-mcp.exe`. `--toolset agent` is recommended for general AI agents (6 Host-managed tools — `computer_open / status / observe / act / control / close` — returning action receipts and post-action screenshots in one turn; `--toolset all` exposes all 27 granular tools):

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

### 2. CLI & Agent Skill (Codex / DeepSeek Harness / Claude Code / Antigravity)

No persistent MCP setup required: point any shell-capable agent at [SKILL.md](SKILL.md) (mirrored under `skills/alongdesk/` with Codex `agents/openai.yaml`), or run the bundled installer to register `alongdesk` across your local agent skill directories:

```powershell
# Register across Codex, DeepSeek Harness, Claude Code, and Antigravity user skill directories (use .\scripts\install-skill.ps1 from source)
pwsh -NoProfile -File .\skills\alongdesk\install-skill.ps1 -Target all

.\alongdeskctl.exe computer.describe
.\alongdeskctl.exe computer.status
.\alongdeskctl.exe computer.open --json '{"openRequestId":"task-01"}'
```

### 3. Python & C# (.NET 10) High-Frequency Vision Stream & Typed SDK

- **Python**: Pair `examples/alongdesk_client.py` with `alongdeskctl.exe worker.bridge` and `AlongDeskFrameReader` to read an independent window-level `ADFRM001` shared-memory stream at up to **120 FPS** (zero-encode `numpy` / OpenCV arrays), plus offline flight-recorder bundles and silent companion audio sampling.
- **C# (.NET 10)**: Reference `sdk/AlongDesk.Client.dll` directly for a strongly typed client API; runnable examples ship under `examples/QuickStart/` (see [C# Client & Examples](docs/client-quickstart.md)).

---

## Design Principles and Scope

- **Zero drivers, zero injection, full background rendering**: AlongDesk installs no kernel drivers, injects no DLLs into target processes, and never patches OS files such as `termsrv.dll`. Companion apps retain full DWM composition and GPU acceleration even when hidden in the system tray.
- **Interaction isolation, not a security sandbox**: Both sessions run under the same Windows user account and share filesystem and network permissions (see [Security Boundaries](SECURITY.md)). Launch single-instance apps such as Chrome or Edge with `profileName` or an isolated `--user-data-dir` so windows open inside the companion desktop rather than merging into your main desktop.
- **Platform boundaries**: Windows session semantics support one active companion desktop per Host / user account at a time. The optional `full` route relies on experimental Windows headless-session exports and requires a non-empty Windows password; unsupported OS builds or passwordless local accounts use the default `rdp` route.

---

## Documentation & Build

<details>
<summary><b>📚 Click to expand: Full Bilingual Documentation & API Reference Index (11 Guides)</b></summary>

| Document | Scope |
| :--- | :--- |
| [Usage Guide](docs/usage.md) | Installation, connection, preset/custom resolution & Hz, PiP/ghost overlay modes, relative mouse, IME, and audio |
| [Session Routes & Upgrading](docs/session-routes.md) | `rdp` vs. `full` comparison, display mode requests, per-desktop mixer, and upgrading from `0.9.0` |
| [Managed Agent Protocol](docs/computer-agent.md) | Cross-process companion-desktop control via `alongdeskctl`, compound `steps`, and recovery |
| [MCP & Computer Use](docs/mcp-computer-use.md) | `alongdesk-mcp.exe` flags, client configuration templates, and `agent` / `all` toolsets |
| [Host & CLI Reference](docs/interfaces.md) | Session lifecycle, GPU preview & benchmark RPCs, profile sandboxes, diagnostics, and settings |
| [Worker & Extensions](docs/executor-interface.md) | Direct pipe, 120 FPS window-level shared-memory stream, flight recorder, and silent audio tap |
| [Keyboard, Mouse & IME](docs/input.md) | `sendInput` vs. `rdp` scan-code transport, 5-button/horizontal scroll, and US layout locking |
| [C# Client & Examples](docs/client-quickstart.md) | `AlongDesk.Client` typed SDK and bundled runnable QuickStart examples |
| [RDP Child Session & GPU Measurements](docs/rdp-child-session.md) | RDP compatibility route, adaptive WGC pacing, FBR, and multi-mode FPS/power records |
| [Logs & Diagnostics](docs/diagnostics.md) | Structured diagnostics, guided controlled repair, policy watcher, and sanitized bundle export |
| [Scenarios & Dual-Desktop Pipelines](docs/scenarios.md) | Human-agent collaboration patterns and architectural boundaries |

</details>

<details>
<summary><b>🛠️ Click to expand: Build and Package from Source</b></summary>

Requirements: Windows x64, PowerShell 7, stable .NET SDK 10.0.x, Visual Studio C++ x64 build tools, Windows SDK 10.0.26100.0, and CMake 3.21+ with CTest. Initialize the pinned `third_party/WinPcmFork` submodule before offline builds, then run from the repository root (see [Build and Release](docs/release.md)):

```powershell
git submodule update --init --recursive
.\native\build.cmd
.\HeadlessSession\build.cmd --native-only
dotnet build .\AlongDesk.sln -c Release
.\scripts\package.ps1 -OutputDirectory .\artifacts\release
```

</details>

---

## Support & License

If AlongDesk helped reclaim your physical mouse, keyboard, and window focus from background tasks, consider giving the repository a **Star ⭐** and sharing it with developers building Windows AI agents, Computer Use workflows, or desktop automation.

Source code is licensed under [GPL-3.0-only](LICENSE) (our self-developed pre-mix audio submodule [WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) is licensed independently under MIT). See [THIRD_PARTY.md](THIRD_PARTY.md) and [SECURITY.md](SECURITY.md) for component notices and security boundaries.
