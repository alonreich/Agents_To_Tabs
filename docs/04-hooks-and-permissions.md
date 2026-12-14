# 04 · Hooks, pipe protocol and permission modes

Source: `src/AgentsToTabs.Hook/Program.cs`, `src/AgentsToTabs.Core/Ipc/HookServer.cs`, `src/AgentsToTabs.Core/Domain/HookPolicy.cs`, `PathPolicy.cs`, handlers in `Coordinator.Runs.cs` · Tests: `DomainTests.HookPolicyTests`, `PathPolicyTests`

## Hook executable (`agentstotabs-hook.exe`)

Invoked by Claude Code as `agentstotabs-hook.exe hook` (all events) or `statusline`. Reads stdin JSON, connects to `AGENTSTOTABS_PIPE` (5 s for PreToolUse, 2 s otherwise), sends one line, relays the response's stdout/stderr/exit code.
- No pipe env (launched outside the app) → exit 0, no output.
- PreToolUse unreachable + `AGENTSTOTABS_FAILCLOSED=1` → **exit 2** with a short message (denies the tool).
- `statusline`: runs a chained user status line if configured, else prints the workspace's line.

## Pipe protocol (`HookServer`)

Pipe name `agentstotabs-<SID>-<PID>-<guid>` (≤ 90 chars), `PipeOptions.CurrentUserOnly`, 4 listeners, 1 MB request cap, newline-delimited JSON.
- Request: `{"run": "<runId>", "nonce": "<hex>", "kind": "hook|statusline", "payload": {…Claude hook JSON…}}`
- Response: `{"stdout": "…", "stderr": "…", "exit": 0}`
- `HandleHookAsync` rejects unknown runs and nonce mismatches (`CryptographicOperations.FixedTimeEquals`).

## Events handled (Coordinator.Runs.cs)

| Event | Use |
|---|---|
| SessionStart / Stop / Notification(`idle_prompt`) | Readiness and turn end → run state, queue completion |
| Notification(`permission_prompt`, `elicitation_dialog`, …) | `AwaitingInput` + pending question; queue holds |
| UserPromptSubmit | Confirms delivery of the outstanding queue item; records terminal-typed prompts; derives title; returns peer `additionalContext` |
| PreToolUse | Ownership/stop deny → policy → first-writer file reservations |
| PostToolUse(Failure) | Write evidence for attribution, known files, Turbo activity notices (Git excluded) |
| InstructionsLoaded | Instruction evidence (CLAUDE.md / AGENTS.md) |
| StopFailure / Interrupt / CwdChanged / ConfigChange / PermissionDenied | State and safety notices |

PreToolUse answer format: `hookSpecificOutput { hookEventName: "PreToolUse", permissionDecision: allow|deny, permissionDecisionReason }`. No decision = native prompt.

## Permission modes

| Mode | CLI flag | Hook behavior |
|---|---|---|
| Restricted | `manual` | Allows verified in-project reads; everything else → no decision (Claude asks natively). |
| Project (default) | `manual` | Allows in-scope work; **denies** what cannot be verified, with `PolicyResult.AgentMessage` telling Claude to report in ≤ 2 lines and continue. |
| Turbo | `bypassPermissions` | No decision; evidence only. Session-only (reset when the process ends). |

**Project Mode is policy-enforced, not an OS sandbox** (owner decision replacing the plan's AppContainer gate).

## HookPolicy rules (summary)

- Read tools: path must be inside project, read grants or runtime roots. Write tools: inside project or write grants.
- Shell (Bash/PowerShell): deny elevation markers and system mutators (reg, setx, netsh, schtasks, icacls, …); absolute/`..` paths must be inside readable roots; redirection targets inside writable roots; `cd` outside denied; Git-only compound commands allowed with `IsGit`; URLs must be trusted download hosts and no upload flags; network commands without a verifiable URL denied.
- WebFetch: trusted hosts only. MCP tools: require a `command` grant `mcp:<server>`. Unknown tools: denied in Project.
- `PathPolicy.Check`: normalizes, resolves the final path through junctions/symlinks (`GetFinalPathNameByHandle`), denies device paths, alternate data streams and UNC, and prevents prefix-sibling escapes.

## Grants UI

Per project: tab › More › *Folder & website access…* (`openGrants` in `dialogs.ts`) → bridge `grants.add` / `grants.revoke` → `Coordinator.AddGrant` / `RevokeGrant`. Kinds: `folder` (read or read/write), `network` (host incl. subdomains, `download` or `send`), `command` `mcp:<server>`. Scopes, all resolved by `Domain/GrantLifetime.cs` for launch, hooks, display and pruning: `once` (network or command only; consumed by the first tool use it authorizes, bound to that `tool_use_id`; a retry of the same id is allowed, any other action is not), `session` (bound to the Claude Code processes running when granted, or the next one started; ends when they exit; never added to another process's `--add-dir`), `tomorrow` (ends at the next local midnight, stored as a UTC instant, DST-safe), `persistent`. Old timed grants become `timed` and keep their stored expiry. Expired grants are removed on every tick, run exit and launch. Restores (single change, prompt set, checkpoint) go through `Coordinator.Restore.cs`: they refuse while a live session holds a write reservation on a target file and lock the files (`RestoreLocks`) so agent writes to them are denied until the restore ends. A denied action's notice links to the dialog (`grants:<projectId>`).

## Changing policy

Edit `HookPolicy.cs`, add a test in `HookPolicyTests` for both allow and deny cases, and update [THREAT-MODEL](THREAT-MODEL.md) if the boundary changes.
