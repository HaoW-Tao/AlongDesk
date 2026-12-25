# Security

**English** · [简体中文](SECURITY.zh-CN.md) · [README](README.md)

## Privileged operations

Use a trusted installation directory for the Host, Worker and shared `runtime/`. Each Full login stages allowlisted, SHA-256-checked native files under `%ProgramData%\AlongDesk\FullRuns\Full-<guid>\`. The Host rejects reparse points and checks ownership and access on the directory chain. SYSTEM and Administrators have full control. The account has read/execute access to the run files and can write to `logs\`. Copy hashes detect transfer changes, so verify the original distribution separately. Treat the Worker path, broker state and logs as private.

`diagnostic.check` and `audioPlugin.status` are local read-only operations. Review changes before using an elevated CLI with `confirm:true` or approving a repair in `AlongDesk-环境诊断与修复.cmd`. RDP blank-password leases and Classic trials use a machine mutex, `HKLM\SOFTWARE\AlongDesk\ConnectionRecovery` and a `--watch-policy` process. Rollback checks for external changes. A successful permanent Classic change persists until explicitly restored. Full requires a Windows password and uses no blank-password lease. Audio plugin changes may interrupt recording or playback. See [diagnostics](docs/diagnostics.md) and [release layout](docs/release.md).

Neither route silently changes `DevicePasswordLessBuildVersion`. On a Hello-only Microsoft account device, review **Accounts → Sign-in options**. An approved local `diagnostic.repair` with `action:"passwordless"` records the original DWORD 2 in `HKLM\SOFTWARE\AlongDesk\ConnectionRecovery` before writing and verifying 0. This permits Microsoft account password sign-in on this PC and keeps console PIN unlock available. Restore only this setting with `diagnostic.restore` and `{"action":"passwordless","confirm":true}`. A conflicting value stops restoration. Omitting `action` targets Classic policy instead.

Diagnostic checks never test passwords or decrypt saved secrets. Runtime evidence comes from an existing same-session Host. A retry requires an idle desktop and may create a real login. `startupRestore` leaves live or unverifiable owners and external edits alone. Never send a credential through a diagnostic command.

AlongDesk is a local Windows session and automation runtime, **not a security sandbox**.

## Optional session features

- The default RDP viewer leaves the system frame interval untouched. A nonzero `rdpFrameIntervalMs` temporarily changes machine settings on connection and reconnection. See [recovery](docs/rdp-child-session.md).
- [Full](HeadlessSession/docs/design.md) uses a temporary LocalSystem service and restricted `%ProgramData%\AlongDesk\FullRuns`. Use a trusted local installation. Login may interrupt console audio.

## Trust Boundary

- The Host runs with administrator privileges. Named pipes (`AlongDesk-<SID>-<SessionId>` and `AlongDesk-Worker-<SID>-<WorkerId>`) grant access strictly to the current Windows user SID (`CurrentUserOnly` / matching SID DACL) and accept connections only from the Host's main session and active child session. This isolates other Windows accounts on the machine, not other processes already running under the same user account.
- Child Sessions share the same Windows user account, filesystem, registry, installed applications, and hardware resources. An executable allowed in the Worker can still perform its own filesystem and network operations; `--allow-exe` is an automation targeting filter, not an OS sandbox.
- The Worker verifies session identity, window/process identity, observed geometry, and input ownership before injecting actions. Timeouts or manual pause do not roll back changes already accepted by an application—inspect current state before retrying.
- Optional startup suppression (`startupPolicy: "suppress"`, off by default) writes a local recovery journal before creating a new child session, temporarily disables regular `Run` and Startup folder entries via Explorer `StartupApproved` markers, and restores unchanged entries automatically after readiness (about 90 seconds on RDP or 45 on Full) (or on disconnect, sign-out, Host exit, or the next Host startup).
- Clipboard redirection is off by default and takes effect on reconnect. Screenshots, UIA trees, and raw RPC responses may contain sensitive screen content depending on what is open in the child desktop.
- AlongDesk exposes no network listener, telemetry, or automatic upload. Do not bridge its local named pipes over a network without implementing an independent authentication and authorization layer.

## Reporting Vulnerabilities

Do not post credentials, startup recovery journals, screenshots containing personal data, or unreviewed logs in public issues.

- For security vulnerabilities, use GitHub's **Report a vulnerability** entry under the repository's **Security** tab with a minimal reproduction, affected version, and error code.
- Regular bug reports without sensitive information may be submitted via GitHub Issues.
- `alongdeskctl diagnostic.export` generates a local metadata-only diagnostic ZIP (see [Diagnostics](docs/diagnostics.md)), excluding request/response payloads, typed text, clipboard contents, file paths, and screenshots. Review the archive locally before sharing.
