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

PreToolUse answer format: `hookSpecificOutput { hookEventName: "PreToolUse", permissionDecision: allow|deny, permissionDecisionReason }`. No decision or `ask` = Claude asks the app (below).

## Questions answered in the app (Coordinator.Stream.cs)

Claude runs with `--permission-prompt-tool stdio`, so every question it would ask in a terminal arrives as a `can_use_tool` control request:

- `OnControlRequest` denies at once if the session was stopped, the project changed owner or the mission is gone. Otherwise it stores `Run.PendingAsk` (request id, tool, input), sets `PendingQuestion`, moves the run to `AwaitingInput` and raises a "needs your input" notice. The queue holds while a question is open.
- The chat shows a card (Allow / Deny with an optional note; *Allow for this session* when Claude Code sent a usable `permission_suggestions` entry; `AskUserQuestion` shows its options and an Other field). Bridge `answer {missionId, viewId, requestId, allow, answers?, message?, session?}` → `AnswerAsk` checks the request id is the open one and validates the control lease (mirrors and stale lease generations are refused), then writes `{behavior: allow, updatedInput}` (with `answers` merged for `AskUserQuestion`) or `{behavior: deny, message}`. With `session: true` the allow also carries `updatedPermissions`: only the suggestions stored with the ask (`PendingAsk.SessionRulesJson`, from `SessionRules`) of type `addRules` with `behavior: allow` or `addDirectories`, each forced to `destination: session`, so nothing is written to Claude Code settings files; `setMode` and deny rules are dropped. Without stored rules the request is refused and the question stays open.
- `control_cancel_request` clears the question. Other Claude requests (`hook_callback`, `mcp_message`, …) get an error response.
- `result` lines: cost (`total_cost_usd`), then a `get_context_usage` request whose `percentage` becomes the tab's context %, and turn end when no Stop/Interrupt hook ended the turn (`ResultsSeen` vs `TurnEndsSeen`); an item still in DispatchAttempted is confirmed by the result because stdin messages are processed in order. `rate_limit_event` lines become usage readings (`Source = "stream"`, utilization 0–1 → %); they only carry the window Claude Code is currently measuring (usually seven_day). After each `result` a `get_usage` control request (at most once per 45 s per account, 20 s timeout) reads both windows; `UsageFromReply` finds `five_hour` / `seven_day` at any depth, takes `used_percentage`/`percent` as %, `utilization_precise` and provider `utilization` as percentage points, legacy fractional `utilization` below 1 without resets_at as a fraction, and `resets_at` as epoch s/ms or ISO (`Source = "get_usage"`). The status line is not run in print mode.

## Permission modes

| Mode | CLI flag | Hook behavior |
|---|---|---|
| Restricted | `manual` | Allows verified in-project reads; everything else → no decision (Claude asks in the app). |
| Project (default) | `manual` | Allows in-scope work; **denies** what cannot be verified, with `PolicyResult.AgentMessage` telling Claude to report in ≤ 2 lines and continue. |
| Turbo | `bypassPermissions` | No decision; evidence only. Session-only (reset when the process ends). |

**Project Mode is policy-enforced, not an OS sandbox** (owner decision replacing the plan's AppContainer gate).

## HookPolicy rules (summary)

- Read tools: path must be inside project, read grants or runtime roots. Write tools: inside project or write grants.
- Shell (Bash/PowerShell): deny elevation markers and system mutators (reg, setx, netsh, schtasks, icacls, …); absolute/`..` paths must be inside readable roots; redirection targets inside writable roots; `cd` outside denied; check each segment of Git-only commands with `CheckGit`. See [network access](#network-access).
- WebFetch checks download access. MCP tools: require a `command` grant `mcp:<server>`. Unknown tools: denied in Project.
- `PathPolicy.Check`: normalizes, resolves the final path through junctions/symlinks (`GetFinalPathNameByHandle`), denies device paths, alternate data streams and UNC, and prevents prefix-sibling escapes.

## Network access

In Project Mode, `HookPolicy.DecideShell` checks each detected URL. A built-in trusted host or a matching network grant allows downloads. A host grant includes its subdomains. Send (`send` or legacy `upload`) also allows downloads. Download alone never grants permission to send.

- The shell check treats upload flags, form data and POST, PUT or PATCH options as sends. Each destination needs Send access. Sending with redirect-following options is denied even with a grant. Recognized network commands without a verifiable URL are denied.
- For Git-only commands, fetching from a configured named remote is allowed. Explicit URLs need download approval. A push needs Send access for the host or the exact canonical repository, even for a configured remote. Unidentified destinations and changes to Git remotes are refused.

These checks use command heuristics. Restricted Mode leaves shell decisions to Claude's permission flow. Turbo bypasses these policy decisions.

## Grants UI

Per project: tab › More › *Project access…* (`openGrants` in `dialogs.ts`) → bridge `grants.add` / `grants.revoke` → `Coordinator.AddGrant` / `RevokeGrant`. Kinds: `folder` (read or read/write), `network` (host incl. subdomains, `download` or `send`), `command` `mcp:<server>`. Scopes, all resolved by `Domain/GrantLifetime.cs` for launch, hooks, display and pruning: `once` (network or command only; consumed by the first tool use it authorizes, bound to that `tool_use_id`; a retry of the same id is allowed, any other action is not), `session` (bound to the Claude Code processes running when granted, or the next one started; ends when they exit; never added to another process's `--add-dir`), `tomorrow` (ends at the next local midnight, stored as a UTC instant, DST-safe), `persistent`. Old timed grants become `timed` and keep their stored expiry. Expired grants are removed on every tick, run exit and launch. See [restore locking](06-history-and-diff.md#restore-locking). A denied action's notice links to the dialog (`grants:<projectId>`).

## Changing policy

Edit `HookPolicy.cs`, add a test in `HookPolicyTests` for both allow and deny cases, and update [THREAT-MODEL](THREAT-MODEL.md) if the boundary changes.
