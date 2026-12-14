# Threat model (summary)

**Assets:** prompts and drafts, API keys and app-owned sign-in references, project files and their history, usage/billing state, control of live sessions.

| Threat | Mitigation | Residual risk |
|---|---|---|
| Another Windows user reads state or drives a session | Data under `%LOCALAPPDATA%\AgentsToTabs` ACL-hardened to the owner + SYSTEM; named pipes `PipeOptions.CurrentUserOnly`; single-instance mutex per user SID; WebView2 data folder private. | Administrators and SYSTEM can still read everything. |
| Local process impersonates the hook bridge | Per-run random nonce in the hook environment, compared with `FixedTimeEquals`; pipe name includes SID, PID and a GUID. | A process running as the same user can read the environment of the worker. |
| Agent writes/reads outside the project in Project Mode | Blocking PreToolUse hook: canonical final-path resolution (junctions/symlinks), device/ADS/UNC denial, redirect and `cd` checks, elevation/system-mutator denylist, network destination + direction heuristics. Fails closed. | Policy, not a sandbox: a tool can still perform effects the hook cannot see (e.g. a script that writes elsewhere when run). Documented in the UI. |
| Renderer compromise (malicious terminal output, file names) | Strict CSP, `textContent` only, no host objects, origin check on every bridge message, navigation/new-window/download/permission requests denied, coordinator rechecks every request. File links resolve only to recorded changes and open read-only review windows. | WebView2 vulnerabilities. |
| Stale or replayed input | Control lease with generation + operation-ID replay protection; owner generation checked on every mutation. Requests missing required ids are refused (`RequestSchema`); replies that finish after an account switch are dropped. Transfer plans are fingerprinted, bound and single-use. | A window that is not the main window is bound to one account, not yet to one request identity. |
| Privilege drift (Turbo) | Turbo is approved per process and ends on exit, failed start or stop; resumed, transferred and external sessions never inherit it; a Turbo default only affects new sessions. | Turbo itself has no workspace protection by design. |
| Lost or overwritten text (drafts, notes, restores) | Exact merge bases, last-moment hash checks, conflict markers blocked from send, journaled multi-file restore, staged handover publish with startup reconcile. | Notepad++ exchange files are plain text in the private data folder. |
| Secrets in history/handover | Secret file patterns never captured; title derivation and handover scan for tokens; handover requires review of user-authored content. | Secrets inside ordinary source files are captured (encrypted at rest). |
| Data at rest | Per-account AES-GCM keys wrapped with DPAPI (CurrentUser); blobs and queued text encrypted. | DPAPI protects against other users, not against malware running as the owner. |
| Unexpected spend | Usage holds before 95 %/98 %; exhaustion blocks Continue; API accounts labeled as billed; no automatic paid fallback. | Readings depend on Claude Code's status line. |
| Installer | Per-user MSI, no elevation, no services, no machine-wide changes. | Unsigned binaries. |
