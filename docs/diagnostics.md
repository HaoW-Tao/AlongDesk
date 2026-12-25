# Logs and Diagnostic Bundles

**English** · [简体中文](diagnostics.zh-CN.md) · [README](../README.md) · [Host & CLI Reference](interfaces.md)

## Choose the check by route

Run `alongdeskctl.exe diagnostic.check` for system and runtime evidence on either route or `alongdeskctl.exe audioPlugin.status` for Full endpoint and routing state. The release contains `AlongDesk-环境诊断与修复.cmd` at its root. Its RDP repairs cannot supply missing Full exports. For Full, check `host.capabilities.fullSession`, the selected route and the trusted [release layout](release.md). Do not grant broad write access to `%ProgramData%\AlongDesk\FullRuns\Full-<guid>\`. SYSTEM and Administrators control the run files. The user can read and execute them and write to `logs\`. Treat any retained run directory as private.

For WinPcmFork, `legacyInstalled:true` explains `ready:false` until the next routed login, reset or uninstall. A `full.audio_rebind_required` log entry marks a changed default output. When `session.status.fullAudioRebindRequired` is true, the default output changed. Save work and sign out of Full before a new routed login. Disconnecting and reattaching keeps the old device. See [plugin status and commands](interfaces.md#local-diagnostics-and-audio-plugin).

The Host's `--watch-policy` process guards pending LSA changes. Do not edit or delete the recovery journal to force a retry. [Security boundaries](../SECURITY.md)

Applies to AlongDesk 1.0.0 (protocol `0.9`). AlongDesk writes structured local metadata logs and provides `alongdeskctl diagnostic.export` with no telemetry or automatic upload.

## Local Logs

- **Directory**: `%LOCALAPPDATA%\AlongDesk\logs`
- **Files**: `host.jsonl`, `worker.jsonl`, `cli.jsonl`, each with rotated `.1` through `.3` archives (up to 2 MiB per file, bounded to 24 MiB total per user account).
- **Schema**: each record stores UTC `timestamp`, `component`, `requestId` (GUID), allowlisted `method`, `stage` (`dispatch`, `execute`, `reply`, `export`, etc.), `elapsedMs`, stable `errorCode`, and allowlisted `eventName`.
- **Redaction boundary**: request/response payloads, exception messages and stack traces, executable paths, command arguments, environment variables, window titles, UIA text, clipboard contents, typed characters, and screenshots are never written to these logs.
- **Temporary managed captures**: screenshots created during `computer.*` sessions live under `%LOCALAPPDATA%\AlongDesk\computer\<computerId>\`, expire after roughly two minutes, and are cleaned up on `computer.close` or subsequent sweeps (explicitly exported copies at `exportPath` belong to the caller; see [Managed Agent Protocol](computer-agent.md)).

## Exporting a Sanitized Bundle

```powershell
@{ outputPath = "$PWD\AlongDesk.diagnostic.zip" } | ConvertTo-Json -Compress |
    .\alongdeskctl.exe diagnostic.export --stdin
```

`diagnostic.export` runs locally without requiring a running Host (`--host-session` is not accepted). Only `outputPath` (ending in `.zip` inside an existing directory) is accepted, and existing files are never overwritten.

Archive contents:

- `environment.json`: AlongDesk/protocol/Windows/.NET runtime versions, OS architecture, and boolean capability checks (interactive desktop, elevation, RDP ActiveX registration, Child Session policy). Contains no username, SID, machine name, IP address, PID, session ID, or installed app list. The ZIP keeps six entries. Only this file gains `diagnosticVersion` and a sanitized `diagnostics` summary of Full, audio, startup and `issueCodes`.
- `logs/host.jsonl`, `logs/worker.jsonl`, `logs/cli.jsonl`: reserialized allowlisted metadata records in chronological order.
- `summary.json` & `README.txt`: export timestamp, record counts, and privacy notes.

Sanitization removes content and identifiers, though method names, timestamps, and durations still reflect usage timing—review the ZIP locally before sharing.

## Environment diagnostics and repair

Run scripts/package-diagnostics.ps1 to build dist/AlongDesk-环境诊断与修复.cmd and its ZIP. Distribute just the generated CMD. Double-click, approve the Windows elevation prompt and review each finding. Type Y to apply and recheck an action or N to skip. Optionally retest the connection. Review and share only the TXT containing settings, event timeline and actions.

The standalone tool checks FullRuns trust, the Hello-only setting and counts startup journals without printing identities. With sibling executables it runs `alongdesk-worker.exe --check-full-support` and `alongdeskctl.exe audioPlugin.status`. Missing components are skipped. Classic trials explicitly request RDP and skip a selected, active or unconfirmed Full session.

- Repairs can set disabled RDP services to manual, start TermService, enable child sessions, restore the service DLL path, register mstscax.dll and remove incorrect localhost aliases from hosts. Starting TermService may restore previously allowed RDP listening. Keep service path and hosts backups private.
- Missing files or a failed retest offer targeted SFC checks on four files. Missing services offer a full SFC scan. The script cannot undo SFC repairs.
- The source script `scripts/AlongDesk-Diagnostics.ps1` defaults to read-only in 64-bit Windows PowerShell 5.1 or PowerShell 7. Run elevated with -Repair for guided repair or add -WhatIf for preview. -Minutes accepts 1–240 (default 30). -OutputDirectory defaults to the script directory with Desktop and TEMP fallbacks. -RestoreChildDisabled reverses a prior enable after closing child sessions. The source CMD requires its sibling PS1.

## Connection diagnosis

The toolbar and tray open **Diagnose and repair**. RDP and Full failures appear immediately in a visible interactive window when no background task is active. The panel shows the failed stage first and fills in checks asynchronously. Blocking issues come first, then degradations and warnings. Expand passed and reference checks for additional information and available backups. Recheck or export a ZIP without leaving the panel. Closing it cancels the scan only. Timeout notices leave the connection attempt running.

When ready, the toolbar counts warnings. Open the sidebar to compare requested and actual refresh rates. `display.pending:true` means the request is deferred. A 144 Hz desktop can still show about 30 FPS when CPU transfer is limited to one frame per 34 ms. The sidebar expands to full width on narrow windows and closes before a preview benchmark. Review the confirmation with Cancel focused. On first use the Host can prompt for credentials. Saving the default route or audio mode is optional and occurs only after successful verification.

If this attempt enabled child sessions, found no existing child and disconnected with 516 before connecting, AlongDesk rebuilds the control and retries once after 400 ms. Both disconnect and retry are recorded. A timeout or ordinary disconnect preserves the saved password. An explicit credential rejection or a new Windows credential prompt during login can invalidate it.

### Local CLI

Run `alongdeskctl diagnostic.check` after a failure or when investigating a warning. With no arguments it reads `session.status` from an existing Host in the same Windows session for up to 1.5 seconds. A missing or unresponsive Host yields `runtimeAvailable:false`. No Host is started. This deadline only covers the runtime read. `includeRuntime:false` skips IPC entirely. `route` accepts `rdp` or `full`. The default is the active route, then the saved preference, then `rdp`. `language` accepts `zh-CN` (default) or `en`.

```powershell
.\alongdeskctl.exe diagnostic.check
.\alongdeskctl.exe diagnostic.check --params '{"route":"full","includeRuntime":false,"language":"en"}'
```

Report version `diagnosticVersion:1` retains `checks`, `policy`, `sharing`, `evidence`, `backup`, `pending`, `managed` and `restoreTo`. Use `route`, `language`, `runtimeAvailable`, `passwordlessBackup`, `connectionFailure` and `observations[]` for context. A null observation means unknown. Offline `savedCredential` indicates a stored file only. The probe never decrypts it or attempts sign-in. A failure can include `stage`, `code`, `exitCode`, `win32Error`, `hResult` and `seatExitCode`. API errors can carry `diagnosticCode` and `diagnosticStage` alongside the original code and message.

Each `issues[]` item identifies `domain`, `component`, `code`, `severity`, `confidence`, `title` and `cause`. Review its `remediations[]`. Choose an available `automatic`, `workaround` or `manual` option. Read `title`, `impact[]`, `scope`, `rollback`, `requiresAdmin`, `requiresHost`, `requiresConfirmation` and any `blockedReason` to the user. Use `settingsUri` for guided Windows settings. For an approved repair, take the exact `method` and `params`, replace `confirm:false` with `true` and inspect `verification` and the result. Never append confirmation to a method that does not accept it. Check again after any change. Local commands reject `--host-session`. There are no `diagnostic.*` Host RPCs.

| Confirmed operation | What changes and how to verify |
| --- | --- |
| `diagnostic.repair` · `passwordless` | For a restricted Microsoft account, back up `DevicePasswordLessBuildVersion=2`, write 0 and verify. Companion login can use the account password. Daily PIN unlock remains available. To restore use `diagnostic.restore` with `{"action":"passwordless","confirm":true}`. Omitting the action restores Classic policy. |
| `diagnostic.repair` · `startupRestore` | Restore only records owned by confirmed exited processes. Leave live or unknown owners and external changes untouched. Restored programs may run at next login. Check `verified`, `restored`, `skipped` and `remaining`. |
| `diagnostic.repair` · `retryNative` or `retryRdp` | Make one real connection on an idle interactive Host. Native audio removes independent desktop mixing. RDP gives up Full high-refresh display. Check `verified:true`, `resolvedBy:"workaround"` and `persistent:false`. CLI repair timeout defaults to 195 seconds. |
| `audioPlugin.reset` or `audioPlugin.uninstall` | Stop using the router first. A service restart can interrupt playback and recording across the PC. Send `{"confirm":true,"verify":true}` to get `installed`, `verified` and the `verification` status snapshot. Removal cannot restore a legacy build. |

The following examples are separate decisions. Each repair or restoration requires explicit approval and local administrator rights.

```powershell
.\alongdeskctl.exe diagnostic.repair --params '{"action":"enableChild","confirm":true}'
.\alongdeskctl.exe diagnostic.repair --params '{"action":"classic","mode":"temporary","confirm":true}'
.\alongdeskctl.exe diagnostic.restore --params '{"confirm":true}'
```

Component actions include `TermService`, `UmRdpService`, `SessionEnv`, `serviceDll`, `activeX`, `enableChild` and `hosts`. They can run without a Host. The viewer also offers a reconnect after repair. Enabling TermService can restore an already permitted RDP listener.

### Guest mapping and recovery

A value of `ForceGuest=1` can interfere with local authentication. A 516 socket error alone does not establish this cause. Review Guest status, share and printer counts, and incoming and outgoing SMB connections. Active or unknown SMB activity and managed or unverified policy ownership block Classic changes and manual restoration. No SMB connections are closed.

`classic` sets `LimitBlankPasswordUse=1` before `ForceGuest=0`. Shared devices may need local credentials. The trial needs an idle interactive Host, no existing child and a nonblank credential. On first use, the viewer asks for a password before changing policy. Cancel to leave policy untouched. If selected, saving happens after verification. The noninteractive CLI and standalone tool require a saved credential. Missing RSoP snapshots on standalone PCs are allowed when no policy lock exists. It starts one connection and verifies the same Host, WTS child, ready status, desktop dimensions and Explorer. `temporary` rolls back afterwards. `permanent` is retained only after successful verification. Inspect `connected`, `permanent` and `restored` in the result. Restoration can reinstate a previous value of 0 for the blank-password restriction.

The Host and standalone tool share a machine mutex and the `HKLM\SOFTWARE\AlongDesk\ConnectionRecovery` journal. Blank-password logins also use a temporary lease. A separate watcher handles owner failure or expiry. Recovery checks for conflicting changes and preserves the journal on conflict. The Host recognizes legacy backups. Use `diagnostic.restore` or the elevated standalone script with `-Restore` for a saved Classic backup. The CMD prefers 64-bit PowerShell 7 and falls back to Windows PowerShell 5.1. Keep local backups private.
