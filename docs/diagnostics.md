# Logs and Diagnostic Bundles

**English** · [简体中文](diagnostics.zh-CN.md) · [README](../README.md) · [Host & CLI Reference](interfaces.md)

## Choose the check by route

Run `alongdeskctl.exe diagnostic.check` for RDP connection evidence or `alongdeskctl.exe audioPlugin.status` for Full endpoint and routing state. The release contains `AlongDesk-环境诊断与修复.cmd` at its root. Its RDP repairs cannot supply missing Full exports. For Full, check `host.capabilities.fullSession`, the selected route and the trusted [release layout](release.md). Do not grant broad write access to `%ProgramData%\AlongDesk\FullRuns\Full-<guid>\`. SYSTEM and Administrators control the run files. The user can read and execute them and write to `logs\`. Treat any retained run directory as private.

For WinPcmFork, `legacyInstalled:true` explains `ready:false` until the next routed login, reset or uninstall. A `full.audio_rebind_required` log entry marks a changed default output. When `session.status.fullAudioRebindRequired` is true, the default output changed. Save work and sign out of Full before a new routed login. Disconnecting and reattaching keeps the old device. See [plugin status and commands](interfaces.md#local-diagnostics-and-audio-plugin).

The Host's `--watch-policy` process guards pending LSA changes. Do not edit or delete the recovery journal to force a retry. [Security boundaries](../SECURITY.md)

Applies to AlongDesk 0.9.1 (protocol `0.9`). AlongDesk writes structured local metadata logs and provides `alongdeskctl diagnostic.export` with no telemetry or automatic upload.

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

- `environment.json`: AlongDesk/protocol/Windows/.NET runtime versions, OS architecture, and boolean capability checks (interactive desktop, elevation, RDP ActiveX registration, Child Session policy). Contains no username, SID, machine name, IP address, PID, session ID, or installed app list.
- `logs/host.jsonl`, `logs/worker.jsonl`, `logs/cli.jsonl`: reserialized allowlisted metadata records in chronological order.
- `summary.json` & `README.txt`: export timestamp, record counts, and privacy notes.

Sanitization removes content and identifiers, though method names, timestamps, and durations still reflect usage timing—review the ZIP locally before sharing.

## Environment diagnostics and repair

Run scripts/package-diagnostics.ps1 to build dist/AlongDesk-环境诊断与修复.cmd and its ZIP. Distribute just the generated CMD. Double-click, approve the Windows elevation prompt and review each finding. Type Y to apply and recheck an action or N to skip. Optionally retest the connection. Review and share only the TXT containing settings, event timeline and actions.

- Repairs can set disabled RDP services to manual, start TermService, enable child sessions, restore the service DLL path, register mstscax.dll and remove incorrect localhost aliases from hosts. Starting TermService may restore previously allowed RDP listening. Keep service path and hosts backups private.
- Missing files or a failed retest offer targeted SFC checks on four files. Missing services offer a full SFC scan. The script cannot undo SFC repairs.
- The source script `scripts/AlongDesk-Diagnostics.ps1` defaults to read-only in 64-bit Windows PowerShell 5.1 or PowerShell 7. Run elevated with -Repair for guided repair or add -WhatIf for preview. -Minutes accepts 1–240 (default 30). -OutputDirectory defaults to the script directory with Desktop and TEMP fallbacks. -RestoreChildDisabled reverses a prior enable after closing child sessions. The source CMD requires its sibling PS1.

## Connection diagnosis

Open **Diagnose and repair** on the toolbar or tray, or wait for a connection failure. The viewer opens without creating the RDP control. Diagnostics run in the background and disappear when you reconnect. A timeout reminder leaves the attempt running. Choose Disconnect to cancel, or Connect desktop to start over.

If this attempt enabled child sessions, found no existing child and disconnected with 516 before connecting, AlongDesk rebuilds the control and retries once after 400 ms. Both disconnect and retry are recorded. A timeout or ordinary disconnect preserves the saved password. An explicit credential rejection or a new Windows credential prompt during login can invalidate it.

### Local CLI

Run `alongdeskctl diagnostic.check` for a read-only report, even when the Host is closed. It includes service, child-session, control, DLL and loopback checks, recent correlated events, policy values and sharing counts. Unknown results appear as `null`. Use the returned `checks[].action` for the matching repair. The commands below are examples of separate decisions. Repairs and restoration require an elevated local CLI and explicit confirmation. They are unavailable through Host RPC and reject `--host-session`.

```powershell
.\alongdeskctl.exe diagnostic.repair --params '{"action":"enableChild","confirm":true}'
.\alongdeskctl.exe diagnostic.repair --params '{"action":"classic","mode":"temporary","confirm":true}'
.\alongdeskctl.exe diagnostic.restore --params '{"confirm":true}'
```

Component actions include `TermService`, `UmRdpService`, `SessionEnv`, `serviceDll`, `activeX`, `enableChild` and `hosts`. They can run without a Host. The viewer also offers a reconnect after repair. Enabling TermService can restore an already permitted RDP listener.

### Guest mapping and recovery

A value of `ForceGuest=1` can interfere with local authentication. A 516 socket error alone does not establish this cause. Review Guest status, share and printer counts, and incoming and outgoing SMB connections. Active or unknown SMB activity and managed or unverified policy ownership block Classic changes and manual restoration. No SMB connections are closed.

`classic` sets `LimitBlankPasswordUse=1` before `ForceGuest=0`. Shared devices may need local credentials. The trial needs an idle interactive Host, no existing child and a nonblank credential. On first use, the viewer asks for a password before changing policy. Cancel to leave policy untouched. If selected, saving happens after verification. The noninteractive CLI and standalone tool require a saved credential. Missing RSoP snapshots on standalone PCs are allowed when no policy lock exists. It starts one connection and verifies the same Host, WTS child, ready status, desktop dimensions and Explorer. `temporary` rolls back afterwards. `permanent` is highlighted in the viewer and retained only after successful verification. Inspect `connected`, `permanent` and `restored` in the result. Restoration can reinstate a previous value of 0 for the blank-password restriction.

The Host and standalone tool share a machine mutex and the `HKLM\SOFTWARE\AlongDesk\ConnectionRecovery` journal. Blank-password logins also use a temporary lease. A separate watcher handles owner failure or expiry. Recovery checks for conflicting changes and preserves the journal on conflict. The Host recognizes legacy backups. Use `diagnostic.restore` or the elevated standalone script with `-Restore` for a saved Classic backup. The CMD prefers 64-bit PowerShell 7 and falls back to Windows PowerShell 5.1. Keep local backups private.
