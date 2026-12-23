# AlongDesk

**English** · [简体中文](README.zh-CN.md) · [Usage guide](docs/usage.md) · [Session routes](docs/session-routes.md)

AlongDesk gives you a companion desktop on the same Windows PC and a general-purpose **background Computer Use** runtime. Windows session isolation gives background apps their own cursor, keyboard state and foreground window. An agent can work through the CLI, Skill, MCP or SDK while you keep typing on the main desktop. The two sessions use the same installed software and files, so there is no VM image to maintain or second installation to manage. Watch in a window, picture-in-picture or a translucent click-through overlay, then pause and take over with a hotkey.

## One Host, two session routes

`AlongDesk.exe` manages one companion login at a time. Both routes share settings, a per-user DPAPI credential store, the GPU preview engine, Worker, CLI, SDK, MCP tools and Computer Use protocol.

| Route | When to choose it | Windows mechanism |
| --- | --- | --- |
| `rdp` (default) | Start here for broad compatibility. Local accounts with a blank password can connect directly. Use the native RDP picture or enable GPU shared textures. | `WTSEnableChildSessions` and the RDP ActiveX control |
| `full` (optional) | For high refresh and low latency on supported systems. Requires a Windows password. Request 60, 120, 144, 240 or 333 Hz and resize while connected. Check the actual mode Windows accepts. | Experimental `EXPERIMENTAL_WTSCreateHeadlessSession` and a GPU viewer |

Full negotiates the display adapter across integrated and discrete GPUs. Its default [audio relay](HeadlessSession/docs/audio-relay.md) gives each desktop a mixer entry. Full starts muted. After confirmed sign-out, the Host checks console playback and can recover persistent silence. Switching headphones or speakers triggers automatic plugin migration on the next routed connection, preserving third-party effects. Installation, migration and recovery can briefly interrupt playback and recording. Choose `fullAudioMode:"native"` to skip the relay.

## Where Windows isolates input

```text
Windows PC · one user account · shared files, profile and installed apps
├─ Main session · WinSta0\Default
│  ├─ Your foreground apps and physical input
│  └─ AlongDesk.exe · preview, settings and manual takeover
└─ Companion session · rdp OR full · its own WinSta0\Default
   ├─ Independent foreground window, cursor and keyboard layout
   └─ Apps and alongdesk-worker.exe · observation and actions
```

This isolates interaction. The account still has access to its files and network. Use `profileName` or an isolated browser data directory for single-instance apps. See [security boundaries](SECURITY.md).

## Background Computer Use

- **Observe** a selected window through UI Automation, or request a screenshot of a window or the whole companion desktop for custom canvases and games.
- **Act** with control patterns, Unicode text, shortcuts, clicks and drags. Batch steps with waits and receiver checks, then inspect the receipt and observe again.
- **Take over** with the toolbar or an optional global shortcut (default binding `Ctrl+Shift+Space`). The viewer blocks accidental input during automation. A task can temporarily lock a plain US keyboard layout.

## Preview and manual control

Smart sizing centers the desktop or crop without stretching. Switch between WGC, DXGI and synchronized DXGI. RDP also offers a native picture, view-only eco mode and an optional frame buffer redirection (FBR) setting for the next connection. [Compare previews](docs/usage.md#compare-previews) tests three Full modes or five RDP modes with an idle desktop and a visible viewer. Source rates up to 333 FPS are test requests, not measured throughput.

Use five mouse buttons and both wheel axes. For 3D camera control, focus an interactive GPU preview after its first frame and press **Ctrl+Alt+M**. **Esc** releases the local cursor. Losing focus or resuming automation also exits capture. Games can reject synthetic input.

## Getting started

1. On Windows 10 or 11 x64, extract `AlongDesk-0.9.1-win-x64.zip` completely. Keep the bundled .NET 10 `runtime/` beside the executables.
2. Run `AlongDesk.exe` as administrator. Choose **Connect desktop** for the default route. `AlongDesk.exe --full` selects Full for this launch. Add `--connect` for automatic login.
3. If prompted, enter your Windows password, distinct from your Hello PIN. Saving it is optional. At **Ready**, use **Launch app…** or the companion Start menu. [Usage and preferences](docs/usage.md)

## Session controls

| Action | What remains running |
| --- | --- |
| Hide to tray | Apps and automation continue. Double-click the tray icon to return. |
| Disconnect | Apps stay signed in. The automation Worker stops. Reconnect to resume viewing. |
| End desktop | Signs out and closes all companion apps. Save work first. |
| Exit Host | RDP can leave apps running. A live Full desktop offers hide or sign out and exit. `host.quit` returns `full_session_active` until Full ends. |

## Diagnostics and repair

After a failed connection open [Diagnose and repair](docs/diagnostics.md) from the toolbar or tray. With the Host closed, run `alongdeskctl.exe diagnostic.check` or `audioPlugin.status` for read-only results. Review sharing and audio impact before approving a repair. The archive includes `AlongDesk-环境诊断与修复.cmd` for standalone troubleshooting.

## Integration

- **CLI and Skill** — Start with `alongdeskctl.exe computer.describe` and the [agent runbook](SKILL.md), also packaged under `skills/alongdesk/`.
- **MCP over stdio** — `alongdesk-mcp.exe --toolset agent` exposes six managed tools. `--toolset all` exposes 27 tools. Both routes use the same names.
- **C# and Python** — Use `sdk/AlongDesk.Client.dll` or `examples/alongdesk_client.py` with `worker.bridge`. Worker features include a shared-memory frame stream, flight recorder and audio sampling.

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

## Build from source

Use Windows x64, PowerShell 7, stable .NET SDK 10.0.x, Visual Studio C++ x64 tools and Windows SDK 10.0.26100.0. In the repository root run the following [build and release](docs/release.md) commands.

```powershell
.\native\build.cmd
.\HeadlessSession\build.cmd --native-only
dotnet build .\AlongDesk.sln -c Release
.\scripts\package.ps1 -OutputDirectory .\artifacts\release
```

## License

Source code is licensed under [GPL-3.0-only](LICENSE). See [THIRD_PARTY.md](THIRD_PARTY.md) and [SECURITY.md](SECURITY.md) for component notices and security boundaries.
