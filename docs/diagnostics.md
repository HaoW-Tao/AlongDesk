# Logs and Diagnostic Bundles

**English** · [简体中文](diagnostics.zh-CN.md) · [README](../README.md) · [Host & CLI Reference](interfaces.md)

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
