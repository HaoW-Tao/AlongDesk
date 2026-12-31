# Session routes and upgrades

**English** · [简体中文](session-routes.zh-CN.md) · [Home](../README.md) · [Host API](interfaces.md)

## Choosing a desktop

`AlongDesk.exe` manages one companion login at a time. Both routes share preferences, credentials, GPU preview, Worker and automation APIs. Your choice determines how Windows creates and presents the desktop.

| Feature | `rdp` (default) | `full` (optional) |
| --- | --- | --- |
| Creation | `WTSEnableChildSessions` and RDP ActiveX | `EXPERIMENTAL_WTSCreateHeadlessSession`, temporary Broker and in-session Seat |
| Sign-in | Blank local passwords supported through a temporary policy lease that restores the original value | Windows password required. A blank password returns `full_password_required` |
| Display | Native RDP or GPU preview with `gpuPreview:true` | GPU by default. `fullCaptureMode:"auto"` prefers same-adapter DXGI, then WGC and, if needed, limited-rate memory transfer |
| Audio | Optional RDP redirection and silent sampling | `fullAudioMode:"relay"` provides separate mixer controls by default. `native` skips the plugin |
| Startup suppression | Optional, restored about 90 seconds after ready | Optional, restored about 45 seconds after ready |

## Selection, connection and reattachment

`AlongDesk.exe --route rdp` and `AlongDesk.exe --route full` select a route for this launch. `--full` is shorthand for `--route full`. Add `--connect` for automatic login. A second launch wakes the existing Host. Use `settings.set` with `sessionRoute` to persist a preference.

- `host.start`, `session.connect` and `computer.open` take an optional `route`. Omit it to retain the current route. Inspect `host.capabilities.sessionRoutes`, `fullSession.installed` and `fullSession.supported`. Static checks cannot guarantee login success.
- Verify `sessionRoute`, `childSessionId` and `sessionGeneration` in `session.status`. Hiding keeps automation alive. Disconnect stops the Worker and preserves apps and Full Seat. Reconnect to the login and restart automation. Live display changes rebuild only the preview.
- A conflicting route returns `session_route_busy`. Save work and obtain permission before using `session.logoff` to end the other desktop. While Full is active, `host.quit` returns `full_session_active`. Check Windows sessions after `full_logoff_unconfirmed`.

## Credentials and automation

Both routes use `%LOCALAPPDATA%\AlongDesk\session-credential.dat`. If missing, the Host decrypts a usable legacy `HeadlessSession\Private\<SID>.dat` with current-user DPAPI, saves it in the shared format and deletes the old file after success. A new Full password is saved only when requested and after creation and the trusted Seat handshake. A Windows Hello PIN cannot substitute for the password.

For a one-time Full login use `session.connect` with `{"route":"full","fullAudioMode":"native"}` or `"relay"`. Read `appliedFullAudioMode` to verify it. A live Full login retains its audio routing until sign-out. In [diagnostics](diagnostics.md), `retryNative` skips independent desktop mixing and `retryRdp` gives up the Full display. Both require an idle Host. Neither CLI retry persists preferences. The UI can save the selected default after verification. Neither route silently changes `DevicePasswordLessBuildVersion`. The confirmed `passwordless` action has its own restore target.

Both routes support the same Worker, CLI and SDK calls. All [MCP toolsets](mcp-computer-use.md) include four Host recording tools. The `agent` toolset has 10 tools including six for managed automation, and `all` has 31. On Full, Seat executes legacy `transport:"rdp"` requests and returns `effectiveTransport:"sendInput"` with a batch receipt. See [input](input.md) and [managed automation](computer-agent.md).

## Compatibility launchers and display settings

`HeadlessSession\Open.ps1` forwards options to the Host. `Open Desktop.cmd` selects Full, `Connect Directly.cmd` requests login and `View Only Test.cmd` sets view-only and suppresses startup items. `Play Audio.cmd` is a single-file playback utility. See the [Full guide](../HeadlessSession/README.md).

Both routes support preset and custom resolutions (`640–8192` × `480–8192`, including 5K and 8K presets) and refresh rates (`Hz`). On `rdp`, `rdpRefreshHz` (`0` for system default, or any positive `Hz`) applies on connect or reconnect. For a runtime Full request, use `display.set {"width":1920,"height":1080,"refreshHz":144,"live":true}` with any positive `refreshHz` (omit `live` to defer until the next connection). Windows may retain the active mode during an existing Full login (`display.modeMatched: false`); read the actual size, rate, origin and orientation in `session.status.fullDisplay`.

## Audio and recovery

The mixer entries are **AlongDesk · 主桌面** and **AlongDesk · Full**. Full starts muted and the speaker master is shared. Set `fullKeepAudio:true` to keep sound on. The next routed login migrates WinPcmFork while preserving third-party effects. When `session.status.fullAudioRebindRequired` is true, the default output changed. Save work and sign out of Full before a new routed login. Disconnecting and reattaching keeps the old device. Installation, migration and recovery can briefly interrupt playback and recording. With the default `fullRecoverAudioOnExit:true`, recovery requires confirmed sign-out and persistent console silence. See [audio routing](../HeadlessSession/docs/audio-relay.md).

## Upgrading from 0.9.0

1. Finish automation, close the previous Host and replace the complete extracted directory. Keep the same location for existing paths. A running Host can still own the shared pipe. Verify `host.capabilities.hostVersion` and `session.status.sessionRoute` before starting work.
2. Keep the CLI, Host, Worker and MCP from the same release. The wire protocol stays `0.9`, the computer protocol stays `1` and the frame header stays `ADFRM001` version 1. Existing .NET 10 and Python clients use the same public calls. Readers with strict schemas should allow the added status fields. Clients that pin a build number must accept 1.0.1. Refresh vendored copies separately.
3. `host.capabilities.fullSession.installed` checks the native payload and Worker. It cannot predict Windows login support. `automation` is true. For both routes the new fields and `viewer.benchmark` are documented in [Host interfaces](interfaces.md). GPU preview affects the viewer only. The Worker frame stream retains its separate 120 FPS ceiling. A comparison temporarily covers the child desktop and requires idle automation.

4. Keep custom Workers paired with their matching builds. Port any private operations to the consuming application before switching. A .NET 8 project can call the CLI bridge, or retarget to .NET 10 to use the SDK. See [Client examples](client-quickstart.md).
