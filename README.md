# AlongDesk

**English** · [简体中文](README.zh-CN.md) · [Usage guide](docs/usage.md) · [Session routes and upgrades](docs/session-routes.md)

Both routes share GPU preview with aspect fitting, cropping and five-button input. Full can change resolution and refresh rate while connected. See [viewer controls](docs/usage.md) for horizontal scrolling and optional Ctrl+Alt+M mouse capture.

AlongDesk 0.9.1 offers two ways to open a second desktop. **Connect desktop** uses the RDP child session by default, retaining 0.9.0 preferences, credentials and automation. Existing integrations can keep using `alongdeskctl.exe`, the SDK or MCP.

`AlongDesk.exe --full` selects [Full](HeadlessSession/README.md) in the same bilingual Host. Add `--connect` to sign in. The default route is `rdp`. Full shares the Windows password store, supports manual input and uses GPU preview. Both routes support Worker automation, MCP and Computer Use. Full login can interrupt console audio.

Full [relays compatible shared playback](HeadlessSession/docs/audio-relay.md) from existing and new console apps. In the Windows volume mixer on each desktop, use **AlongDesk · 主桌面** or **AlongDesk · Full** for that desktop and the usual app entries for individual levels. Full starts muted as a group. The speaker master is shared. Setup and updates briefly restart Windows Audio. Use `Open.ps1 -KeepFullAudio` to start Full unmuted or `-NativeMainAudio` to skip routing.

On the next routed Full connection, AlongDesk moves its effect to the current default output, preserving third-party effects. A matching installation skips the service restart. Installation, migration, reset and removal briefly interrupt playback and recording. Close Full before using Settings or the elevated local CLI to reset or remove the plugin.

## RDP preview options

**Settings → RDP frame buffer redirection (FBR)** offers **System default**, **On** and **Off**. The default leaves the optional property untouched. Changes apply on the next connection. The status bar and [Host API](docs/interfaces.md) report control readback and fallback.

**Toolbar → [Compare previews](docs/usage.md#compare-previews)** compares WGC and both DXGI modes on Full. On RDP it also tests the native viewer and view-only eco. In about 20 seconds it marks the highest visible FPS and lowest P95 latency. Choose any valid result to apply.

**RDP GPU shared texture preview** defaults off. Full uses GPU preview automatically. Choose WGC, low-latency DXGI, synchronized DXGI or view-only WGC power saving. Power saving requests a pause in native graphics during unattended viewing without a Worker. On RDP a child helper handles side buttons, horizontal scrolling and relative motion on demand. A custom connection interval temporarily affects concurrent remote logins on the machine. See [measurements and limits](docs/rdp-child-session.md).

Run `AlongDesk.exe --portable` to keep preferences separate and skip installation and on-demand task registration. `--preview-test` uses temporary test preferences. Builds share the single-instance lock and pipe. Check the active Host before switching builds.

## RDP child sessions

AlongDesk builds on Windows Child Sessions to create a second interactive desktop on the same PC and present it inside an ordinary window.

Where it branches in the Windows architecture:

```text
Hardware & Windows Kernel
└── Same Windows User Account (shared filesystem, installed apps, user profile)
    │
    ├── Main Session (Session 1) ── bound to physical display, keyboard, and mouse
    │   └── Default Desktop (WinSta0\Default)
    │       └── Main desktop processes & windows (daily work; Win+Tab virtual desktops live here too)
    │
    └── Child Session ── AlongDesk branches here and renders inside a window on the main desktop
        └── Independent Default Desktop (WinSta0\Default) ── own foreground focus, cursor, and keyboard layout
            └── Child desktop processes & windows (background apps, scripts, and Computer Use automation)
```

- **Compared with VMs or Windows Sandbox**: branching occurs below the OS and account layer—no system image to maintain, no reinstalling applications, and direct access to local files.
- **Compared with `Win + Tab` virtual desktops or hidden desktops in the same session**: branching occurs at the Session layer, with its own session ID and input queue, so background clicks and keystrokes never steal your physical cursor or active window.

Open the window at any time to view or take over manually, switch it to picture-in-picture or a click-through translucent overlay, or hide it to the system tray while background tasks continue running.

## Universal Background Computer Use

AlongDesk includes a complete Windows desktop perception and execution layer, enabling AI agents to operate arbitrary Windows software inside an isolated background desktop without external Computer Use plugins:

- **Dual semantic and visual observation**: reads pruned UI Automation (UIA) control trees, focus state, and document text first (covering standard desktop apps as well as WebView2 / XAML interfaces) to avoid unnecessary screenshot overhead; provides per-window (WGC) and full child-desktop captures with multi-space coordinate mapping for custom canvases, games, the taskbar, and system tray.
- **Cross-modal compound execution**: batches control actions, bulk Unicode typing, shortcuts, and coordinate clicks/drags into a single `steps` request, with in-batch waiting and automatic focus handoff for modal prompts and native Windows File Open/Save dialogs.
- **Background isolation and instant takeover**: blocks accidental clicks in the viewer window and locks a plain US keyboard layout as needed during automation so IME popups do not intercept shortcuts, restoring original settings on completion; pause and take over manually at any time via the toolbar or hotkey.

## Getting Started

1. Requirements: **Windows 10 or Windows 11 (x64)**. The release archive bundles the .NET 10 desktop runtime—extract `AlongDesk-0.9.1-win-x64.zip` completely and keep the `runtime` folder alongside the executables.
2. Right-click `AlongDesk.exe` and select **Run as administrator** (or run `alongdeskctl.exe host.start` when launching from a restricted terminal or isolated desktop environment).
3. Click **Connect desktop**. Passwordless local accounts connect immediately; accounts using a password or Windows Hello PIN prompt once for the Windows password on first connection (encrypted locally via Windows DPAPI by default for subsequent connections, and clearable anytime in Settings). The desktop is ready once the status reads **Ready**.
4. Launch applications from the child desktop Start menu or **Launch app…** on the toolbar. To prevent login startup programs from launching again inside the child desktop, enable **Settings → Skip login startup apps when creating a new child desktop** before connecting.

## Session Controls

- **Hide window**: minimize to the system tray while keeping the display connected and applications/automation running; double-click the tray icon to reopen.
- **Disconnect and keep apps**: close the display connection and stop the automation Worker while leaving open programs running in the child session.
- **End the child desktop**: sign out of the child session and close all programs inside it (save your work first).

See the [Usage Guide](docs/usage.md) for resolution presets, PiP/ghost overlay modes, audio redirection, clipboard sharing, and input-method options.

If a connection fails, open [Diagnose and repair](docs/diagnostics.md) on the toolbar or tray. Run `alongdeskctl diagnostic.check` for a read-only check with the Host closed. Review sharing impact before any repair.

## Integration

- **CLI & Agent Skill (`alongdeskctl.exe`)**: provide [SKILL.md](SKILL.md) (or `skills/alongdesk/`) from the package to any agent capable of running local commands (such as Claude Code, Codex, or Antigravity) to observe, act, and recover state across processes with zero extra setup. See [Managed Agent Protocol](docs/computer-agent.md).
- **MCP Server (`alongdesk-mcp.exe`)**: connect over standard stdio to MCP-capable hosts. `--toolset agent` is recommended (6 managed tools returning inline screenshots alongside action receipts), while the full 27-tool mode remains supported. See [MCP & Computer Use Guide](docs/mcp-computer-use.md).
- **C# & Python APIs**: use `sdk/AlongDesk.Client.dll`, the persistent direct-pipe bridge `alongdeskctl worker.bridge`, and `examples/alongdesk_client.py`. High-frequency vision and debugging workflows can optionally enable shared-memory WGC video streams, flight recording, and silent child-session audio sampling. See [C# Quick Start](docs/client-quickstart.md) and [Worker Interface Reference](docs/executor-interface.md).

For routine web tasks, prefer browser tools in the main session. When running a browser inside the child desktop (for example, unattended interaction with native Windows file dialogs), pass an isolated `--user-data-dir` or `profileName` because both sessions share the user profile directory and single-instance browsers would otherwise merge into the main desktop.

## Documentation

| Document | Scope |
| :--- | :--- |
| [Usage Guide](docs/usage.md) | Installation, connection, PiP/ghost overlay modes, IME, audio, and exit behavior |
| [Managed Agent Protocol](docs/computer-agent.md) | Cross-process child-desktop control via `alongdeskctl`, parameters, and recovery |
| [MCP & Computer Use](docs/mcp-computer-use.md) | `alongdesk-mcp.exe` flags, client configuration, and toolsets |
| [Host & CLI Reference](docs/interfaces.md) | Session lifecycle, viewer modes, profile sandboxes, and settings RPCs |
| [Worker & Extensions](docs/executor-interface.md) | Direct pipe, shared-memory frame stream, flight recorder, and silent audio tap |
| [Keyboard, Mouse, IME & RDP](docs/input.md) | `sendInput` vs. `rdp` scan-code transport and keyboard layout locking |
| [C# Client & Examples](docs/client-quickstart.md) | `AlongDesk.Client` typed SDK and runnable QuickStart examples |
| [Logs & Diagnostics](docs/diagnostics.md) | Local logs, sanitized bundles, standalone diagnostics and guided repair |
| [Scenarios & Dual-Desktop Pipelines](docs/scenarios.md) | Collaboration patterns and architectural boundaries |

## Build from Source

On Windows x64 with PowerShell 7 **.NET SDK 10.0.x**, Visual Studio C++ x64 tools and the Windows SDK, run from the repository root:

```powershell
dotnet build .\AlongDesk.sln -c Release
.\scripts\package.ps1
```

Build archives are written to `artifacts/`. See [Build & Release](docs/release.md).

## License

Source code is licensed under [GPL-3.0-only](LICENSE). See [THIRD_PARTY.md](THIRD_PARTY.md) and [SECURITY.md](SECURITY.md) for component notices and security boundaries.
