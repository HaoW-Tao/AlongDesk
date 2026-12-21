# Security

**English** · [简体中文](SECURITY.zh-CN.md) · [README](README.md)

AlongDesk is a local Windows session and automation runtime, **not a security sandbox**.

## Optional session features

- The default RDP viewer leaves the system frame interval untouched. A nonzero `rdpFrameIntervalMs` temporarily changes machine settings on connection and reconnection. See [recovery](docs/rdp-child-session.md).
- [Full](HeadlessSession/docs/design.md) uses a separate experimental manager, a temporary LocalSystem service, temporary display defaults and startup suppression enabled by default. Use a trusted local installation directory. Keep `HeadlessSession/Private` and `HeadlessSession/Runs` private. Signing in may disrupt main desktop audio even after sign-out.

## Trust Boundary

- The Host runs with administrator privileges. Named pipes (`AlongDesk-<SID>-<SessionId>` and `AlongDesk-Worker-<SID>-<WorkerId>`) grant access strictly to the current Windows user SID (`CurrentUserOnly` / matching SID DACL) and accept connections only from the Host's main session and active child session. This isolates other Windows accounts on the machine, not other processes already running under the same user account.
- Child Sessions share the same Windows user account, filesystem, registry, installed applications, and hardware resources. An executable allowed in the Worker can still perform its own filesystem and network operations; `--allow-exe` is an automation targeting filter, not an OS sandbox.
- The Worker verifies session identity, window/process identity, observed geometry, and input ownership before injecting actions. Timeouts or manual pause do not roll back changes already accepted by an application—inspect current state before retrying.
- Optional startup suppression (`startupPolicy: "suppress"`, off by default) writes a local recovery journal before creating a new child session, temporarily disables regular `Run` and Startup folder entries via Explorer `StartupApproved` markers, and restores unchanged entries automatically about 90 seconds after the session is ready (or on disconnect, sign-out, Host exit, or the next Host startup).
- Clipboard redirection is off by default and takes effect on reconnect. Screenshots, UIA trees, and raw RPC responses may contain sensitive screen content depending on what is open in the child desktop.
- AlongDesk exposes no network listener, telemetry, or automatic upload. Do not bridge its local named pipes over a network without implementing an independent authentication and authorization layer.

## Reporting Vulnerabilities

Do not post credentials, startup recovery journals, screenshots containing personal data, or unreviewed logs in public issues.

- For security vulnerabilities, use GitHub's **Report a vulnerability** entry under the repository's **Security** tab with a minimal reproduction, affected version, and error code.
- Regular bug reports without sensitive information may be submitted via GitHub Issues.
- `alongdeskctl diagnostic.export` generates a local metadata-only diagnostic ZIP (see [Diagnostics](docs/diagnostics.md)), excluding request/response payloads, typed text, clipboard contents, file paths, and screenshots. Review the archive locally before sharing.
