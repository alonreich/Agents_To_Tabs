# Providers: Claude Code today, OpenAI Codex planned

Status: **Phase 7 done** (Codex chats from `~/.codex` in Sessions, continued as a copy in the app account, deleted everywhere with undo; Codex usage windows, Revise with Codex and the *Revise with AI uses* setting; Codex sessions through `codex app-server` with every approval checked by the app; provider layer; provider recorded on accounts and sessions; cross-provider refusals; capability flags in host and UI; Codex detection and readiness; Codex accounts with their own `CODEX_HOME`, ChatGPT or device-code sign-in, in-memory API keys and identity checks; see [launch](03-terminal-and-launch.md#provider-layer-coreproviders)). This page lists every place that assumes Claude, what a second provider (OpenAI Codex through `codex app-server`) offers instead, and the user's decisions (below). Nothing here changes behavior yet.

## Facts checked locally (2026-12-19)

- `codex-cli 0.174.0`, installed per user under `%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe`; `codex login status` reports a ChatGPT sign-in. No `OPENAI_API_KEY` is set.
- `codex app-server generate-json-schema --out <dir>` writes 332 files (v1 + v2). `app-server` is marked **experimental**. It accepts `-c key=value`, `--enable/--disable <feature>`, `--strict-config`, `--listen stdio://` (default). It has **no** `--ignore-user-config` (that flag exists only on `codex exec`); isolation must come from a per-account `CODEX_HOME`.
- Server requests (the only things Codex asks the client): `item/commandExecution/requestApproval`, `item/fileChange/requestApproval`, `item/permissions/requestApproval`, `item/tool/requestUserInput`, `mcpServer/elicitation/request`, `item/tool/call`, `account/chatgptAuthTokens/refresh`, `attestation/generate`, and the legacy v1 `execCommandApproval`, `applyPatchApproval`.
- `CommandExecutionRequestApprovalParams`: `threadId`, `turnId`, `itemId`, `startedAtMs` (required); `command` (one **string**, not argv), `cwd`, `commandActions`, `reason`, `approvalId`, `networkApprovalContext`, `proposedExecpolicyAmendment`, `proposedNetworkPolicyAmendments`. Decisions: `accept`, `acceptForSession`, `acceptWithExecpolicyAmendment`, `applyNetworkPolicyAmendment`, `decline`, `cancel`.
- `FileChangeRequestApprovalParams`: `threadId`, `turnId`, `itemId`, `startedAtMs`, `reason`, `grantRoot`. **It carries no paths or content.** Paths and diffs live on the `fileChange` thread item (`changes[]: {path, kind: add|delete|update(move_path), diff}`) from `item/started`. The adapter must correlate by `itemId` and deny when the item is unknown. Decisions: `accept`, `acceptForSession`, `decline`, `cancel`.
- Legacy `ExecCommandApprovalParams` carries `command` as argv plus `cwd`; legacy `ApplyPatchApprovalParams` carries `fileChanges` keyed by path.
- `thread/start` takes `approvalPolicy` (`untrusted` | `on-request` | `never` | `{granular: {rules, sandbox_approval, mcp_elicitations, request_permissions, skill_approval}}`), `approvalsReviewer` (`user` | `auto_review` | `guardian_subagent`), `sandbox` (`read-only` | `workspace-write` | `danger-full-access`), `cwd`, `model`, `config`, `baseInstructions`, `developerInstructions`, `ephemeral`. `turn/start` takes `input[]` (`text`, `image` by url or fileId, `localImage` by path), and can override `approvalPolicy`, `sandboxPolicy`, `model`, `cwd`, `effort`. `turn/interrupt` needs `threadId` + `turnId`. `turn/steer` exists.
- Rate limits: `account/rateLimits/read` and the `account/rateLimits/updated` notification. `RateLimitSnapshot` has `primary` and `secondary` windows of `{usedPercent (int), windowDurationMins?, resetsAt? (unix)}`, plus `limitId`, `planType`, `credits`, `rateLimitsByLimitId`. Window length is data, not a fixed "five-hour/weekly".
- Identity: `account/read` returns `{type: apiKey}` or `{type: chatgpt, email, planType, workspaceName?}` and `userId`.
- Models: `model/list`. Sessions: `thread/list`, `thread/read`, `thread/resume`, `thread/fork`, `thread/archive`, `thread/delete`. No slash-command list and no prompt-suggestion equivalent were found.
- `~/.codex` holds sessions, sqlite, worktrees, plugins, skills, `.sandbox`, `.sandbox-secrets`. The app treats it as read-only user data and never opens the secrets.

## Coupling inventory

Decision column: **G** generic already · **A** abstract behind the provider interface · **C** Claude-only feature (capability flag) · **B** blocker (needs the user).

### Discovery, install, updates

| # | Where | Assumes | Codex equivalent | Gap / risk | Plan |
|---|---|---|---|---|---|
| 1 | `Core/Claude/ClaudeLocator.cs` (whole file; capability table at 117-130) | Finds `claude.exe` or the npm shim, `--version`, minimum version, capability rows named after Claude hooks | `codex --version`; schema fixture of the pinned version | Codex app-server is experimental: method/field drift between versions | A: `IProviderLocator`; Codex gated on a tested version range |
| 2 | `Core/Claude/ClaudeRepair.cs`, `NodeInstaller.cs`, `UpdateCheck.cs`, `App/UpdateProbe.cs` | Installs Node, updates Claude Code from npm | None (detect only) | Must never auto-install or update Codex | C: stay Claude-only; Codex row is detect/choose/recheck |
| 3 | `Coordinator.cs` (`Claude`, `ClaudeExeOverride`, `ClaudeBroken`, `ClaudeDetection`, `ClaudeInstall`, `ClaudeMissingMessage`, `ClaudeProcesses`), `Coordinator.Snapshot.cs:131-200` (`ClaudeReadiness`, `capabilities`) | One agent CLI; onboarding blocked until Claude is ready | Per-provider readiness | Codex-only user cannot finish setup | A: readiness per provider; "Start working" needs any ready provider with an account |
| 4 | `Model/Models.cs` `AppSettings.ClaudePath`; Settings › Updates and tools | One path setting | `CodexPath` | Reset must keep both | A |
| 5 | `Terminal/ProcessTable.cs:47-58` | Counts foreign `claude.exe` | `codex.exe` | Codex desktop (MSIX) also runs `codex` processes | A, per provider |
| 6 | `installer/Package.wxs:4,15,35,43` | Description, help link name Claude Code | — | Wording only | Keep until Codex ships; then neutral wording |

### Launch and environment

| # | Where | Assumes | Codex equivalent | Gap / risk | Plan |
|---|---|---|---|---|---|
| 7 | `Core/Claude/LaunchBuilder.cs:27-61` | `--session-id`/`--resume`/`--fork-session`, `--settings`, `--permission-mode manual|bypassPermissions`, `--name`, `--model`, `--add-dir` | `thread/start` / `thread/resume` / `thread/fork` over JSON-RPC; `cwd`, `model`, `approvalPolicy`, `sandbox`, `config` in params; `-c` at process start | Writable roots for grants need `sandbox_workspace_write.writable_roots` or per-turn `sandboxPolicy` | A: Claude path stays byte-identical (golden tests) |
| 8 | `LaunchBuilder.cs:19-25` `SanitizedVariables` | Removes ANTHROPIC_*/CLAUDE_* | Add `OPENAI_API_KEY`, `OPENAI_BASE_URL`, `OPENAI_ORG_ID`, `OPENAI_PROJECT`, `CODEX_HOME`, `CODEX_*`; Claude launch also drops OPENAI_*/CODEX_* only if the user agrees (it changes today's env) | Cross-leak of keys between providers | A: per-provider lists; Claude list unchanged (see blocker B7) |
| 9 | `LaunchBuilder.cs:47-52`, `Storage/AppPaths.cs:26` `ProfileConfigDir → Profiles\<acc>\claude` | `CLAUDE_CONFIG_DIR` per account, `ANTHROPIC_API_KEY` for API accounts | `CODEX_HOME = Profiles\<acc>\codex`; `OPENAI_API_KEY` or `account/login/start` with an API key | Isolated `CODEX_HOME` may need its own Windows sandbox setup (`windowsSandbox/setupStart`, possibly elevated) | A; B6 |
| 10 | `LaunchBuilder.cs:76-104` hooks + `statusLine` settings file | Claude hooks call `agentstotabs-hook.exe` | Codex has `hooks/list` and its own hooks, but the approval path is JSON-RPC server requests | Different enforcement point | A: Codex enforces through server requests, not the hook helper |
| 11 | `LaunchBuilder.cs:106-145` `ExistingStatusLine`, `InheritedCustomizations` read `~/.claude/settings.json` | Claude config shape | Codex `config.toml`, profiles, MCP, plugins, skills, rules | User config can widen Codex behavior | A: Codex uses isolated `CODEX_HOME`, `--strict-config`, explicit `-c` overrides |
| 12 | `Terminal/StreamWorker.cs:44-48,58-60` `StreamArgs`, `CLAUDE_CODE_ENTRYPOINT=sdk-ts`, removes `NODE_OPTIONS` | Claude stream-json flags | `codex app-server --listen stdio://` | — | A |
| 13 | `Terminal/PipeProcess.cs` | Suspended start in kill-on-close job, three inherited handles | Same | Codex sandbox helpers may create processes under another token or via an elevated service, possibly outside the job | G for the launcher; B6 for the sandbox helper |

### Protocol and replay

| # | Where | Assumes | Codex equivalent | Gap / risk | Plan |
|---|---|---|---|---|---|
| 14 | `StreamWorker.cs:69-71,113-150` | `initialize` control request, `control_response`/`control_request`/`stream_event`/`assistant`/`result`/`keep_alive` lines, `request_id` correlation | JSON-RPC `initialize` + `initialized`, numeric/string ids, notifications | Ids are per connection; never reuse across runs | A: one adapter per provider; Codex keeps a per-run id map |
| 15 | `StreamWorker.cs:150-215` replay buffer of **raw Claude lines**, transient `stream_event` dropped on `assistant`/`result`, `SlimImages` on Claude image blocks | The renderer parses Claude lines | Codex deltas: `item/agentMessage/delta`, `item/completed` | Normalized lines must replay the same after reload and in mirrors | A: host emits normalized lines; Phase 1 produces them from Claude events with no visible change |
| 16 | `web/src/chat.ts:455-720` | Renders `app_init`, `control_request(can_use_tool)`, `stream_event(content_block_delta)`, `assistant` content blocks (`text`, `tool_use`), `user` `tool_result`, `result` subtypes, `prompt_suggestion`, `uuid` de-dup, `parent_tool_use_id` | `item/*` notifications, `turn/*` | Rendering code must not branch on provider | A: render normalized events only |
| 17 | `Coordinator.Stream.cs:110-160` message switch (`system/init`, `rate_limit_event`, `result`, `control_cancel_request`) | Claude message types | `thread/started`, `turn/started`, `turn/completed`, `account/rateLimits/updated`, `serverRequest/resolved`, `error` | — | A |
| 18 | `Coordinator.Stream.cs:330-360` reads Claude transcript lines (`isSidechain`, `isMeta`) | Transcript JSONL format | `thread/read`, `thread/items/list` | — | A |

### Safety

| # | Where | Assumes | Codex equivalent | Gap / risk | Plan |
|---|---|---|---|---|---|
| 19 | `Hook/Program.cs`, `Core/Ipc/HookServer.cs`, `Coordinator.Runs.cs:340-385` `HandleHookAsync` | Every Claude tool call reaches PreToolUse over a nonce-checked pipe, fail-closed (`onFailure: block`) | Command and file-change approval requests on stdio | Codex auto-runs commands it classes as "known safe" under `untrusted`, and anything inside the sandbox under `on-request`; those never reach the app | **B1** |
| 20 | `Domain/HookPolicy.cs:51-120` `Decide` by Claude tool names (`Read`, `Write`, `Edit`, `Bash`, `PowerShell`, `WebFetch`, `mcp__*`, inert list incl. `AskUserQuestion`) | Tool names and input fields (`file_path`, `command`, `url`) | `commandExecution` (one command string + cwd), `fileChange` (paths + kind + diff), `mcpToolCall`, `webSearch` | Codex reads files through shell commands, so reads are only visible if every command asks | A: map to `DecideShell` / write check; reuse `PathPolicy` for every `changes[].path` and `move_path` |
| 21 | `Domain/PathPolicy.cs` | Canonicalization of Windows paths | Same input after mapping | Must cover patch paths, `move_path`, `grantRoot` | G (reuse), add Codex-path tests |
| 22 | `Coordinator.Runs.cs:318-330` `ProtectionProblem` | Capabilities `Hooks: PreToolUse`, `Hooks: fail-closed` | "Approvals for every command and file change" | — | A: per-provider protection check |
| 23 | `LaunchBuilder.cs:41`, `Coordinator.Runs.cs:300-305` Turbo → `bypassPermissions` | Claude's native bypass | Only `approvalPolicy: never` + `danger-full-access` or the forbidden bypass flags | Forbidden flags must never be used | C: Turbo **unavailable** for Codex unless the user decides otherwise (B3) |
| 24 | first-writer reservations, ownership, stop denies in `OnPreToolUse` | Decided before the tool runs | Decided in the approval answer | Any write that does not ask bypasses reservations | Depends on B1 |
| 25 | Ask cards: `Coordinator.Stream.cs:20-110` (`can_use_tool`, `permission_suggestions`, `AskUserQuestion`), `App/Notifier.cs:44` | Claude control requests | `item/tool/requestUserInput` (questions), `acceptForSession` decisions, `proposedExecpolicyAmendment` | Codex `acceptForSession` is Codex's own cache: later matching actions stop asking the app | C: no "Allow for this session" on Codex in Phase 5 (B4) |
| 26 | `mcpServer/elicitation/request`, `item/tool/call`, `item/permissions/requestApproval`, `attestation/generate` | — | New request types | Unknown or unhandled requests | Deny + note (fail closed) |

### Lifecycle, queue, accounts, usage

| # | Where | Assumes | Codex equivalent | Gap / risk | Plan |
|---|---|---|---|---|---|
| 27 | `Coordinator.Runs.cs:367-372` `UserPromptSubmit` = delivery receipt; `Stop`/`StopFailure`/`Interrupt` = turn end; `Notification` = waiting | Claude hooks | `turn/started` (echoes `userMessage` item, `clientUserMessageId`), `turn/completed` status, pending server requests | Exactly-once delivery after reconnect | A: receipt keyed on `clientUserMessageId` |
| 28 | `Coordinator.Runs.cs:390-420` `OnSessionStart` identity check by `session_id` | App-chosen UUID | `thread/start` returns a Codex-chosen thread id | `Mission.ConversationId` defaults to a new GUID | A: Codex missions record the thread id once known; no format assumptions found (`Guid.Parse` is not used on session ids) |
| 29 | `Coordinator.Queue.cs:88-90,268,275` wording "Claude needs your answer", "Claude is working" | — | — | Wording | A: provider display name |
| 30 | `Model/Models.cs:5,57-75` `AccountKind {Subscription, ApiKey, ExistingLogin}`, `ConfigDir`, `ProtectedApiKey`, `VerifiedPrincipal`, `BillingKind` | One provider | `Provider` field; Codex kinds ChatGPT / API key / existing login | Old JSON without `Provider` must load as Claude (System.Text.Json default 0 does this) | A + migration test |
| 31 | `Coordinator.Workspace.cs:20-45` `sk-ant-` key check and "Anthropic Console" wording | Anthropic key format | Own OpenAI validator and wording | — | A |
| 32 | `Coordinator.Workspace.cs:60-110`, `Coordinator.Usage.cs:48,108`, `Claude/ExternalSessions.cs:21` principal from `ProfileAccountUuid(ConfigDir)` | Claude profile file | `account/read` (`userId`, `type`, `planType`) | Never compare principals across providers | A: principal prefixed by provider |
| 33 | `Coordinator.SignIn.cs:110-220` `claude auth status --json`, `claude auth login --claudeai|--console|--sso` | Claude CLI login | `codex login` / `account/login/start` inside isolated `CODEX_HOME`; `codex login status` | ChatGPT sign-in in a private profile | A |
| 34 | `Coordinator.Stream.cs:135,170-210`, `Coordinator.Runs.cs:820-830`, `Model/Models.cs:268-275` (`FiveHourPct`, `WeeklyPct`), `HoldKinds.UsageFiveHour/UsageWeekly` | Two named windows from status line / rate-limit info | `primary`/`secondary` with duration in minutes | A "weekly" label on a non-weekly window would mislead | A: `UsageWindow {id, label, percentUsed?, resetsAt?, observedAt, source}`; holds per window id |
| 35 | `Domain/CostLedger.cs` | Cumulative cost reported by Claude (`total_cost_usd`); no price table | `thread/tokenUsage/updated` (tokens, no money) | Showing Anthropic money for OpenAI | A: Codex cost "unknown" unless a price table is added later |
| 36 | `Domain/UsageDecisions.cs`, `UsageForecast.cs`, `Scheduler.cs` | Thresholds for 5 h / weekly | Per window id | Forecast mixing providers | A: per account (account already implies provider) |
| 37 | `Domain/Refusals.cs:30,52` | Anthropic refusal texts, 429/529 | OpenAI errors in `error` notification | — | A: provider-specific classifier |

### Sessions on disk, instructions, composer, revise

| # | Where | Assumes | Codex equivalent | Gap / risk | Plan |
|---|---|---|---|---|---|
| 38 | `Claude/ExternalSessions.cs:60-158` scans `<config>/projects/*/*.jsonl`, `session-owner` lines | Claude transcript layout | `thread/list` against the user's `~/.codex` would start a Codex process on user data | Reading `~/.codex` sqlite is a user decision | B5 |
| 39 | `Claude/ClaudeSessionFiles.cs`, `Coordinator.Finder.cs:150-250` | Deletes the session's Claude files under its config dir | Rollout files of that chat id (`CodexSessionFiles.Delete`) in the account's `CODEX_HOME`, and in `~/.codex` for chats found or continued from there (user decision) | Only that chat's files, after the undo window | Done (Phase 7) |
| 40 | `Coordinator.Coordination.cs:225-275` external resume, "Claude Code is running in another window" | Claude | Codex | — | A |
| 41 | `Coordinator.Instructions.cs:30-60` CLAUDE.md, `.claude/rules`, `InstructionsLoaded` evidence | Claude instruction files and hook evidence | Codex reads AGENTS.md natively; no evidence event found | Must not claim evidence Codex did not give | C: indicator says "not reported" on Codex |
| 42 | peer `additionalContext` via `UserPromptSubmit` (`Coordinator.Runs.cs` `OnUserPromptSubmit`) | Hook-injected context | `developerInstructions` on thread start, or text in the turn input | — | A |
| 43 | `web/src/editor.ts`, `chat.ts:467` slash commands and models from `app_init`, `prompt_suggestion` ghost text | Claude init payload | `model/list`; no command list; no suggestions | — | C: `slashCommandsList`, `promptSuggestions` false on Codex; local ghost stays |
| 44 | image attachments as Claude base64 content blocks; `SlimImages` | Claude block shape | `localImage` path or `image` url/fileId | Images must be written somewhere Codex can read | A: temp files in the app's runtime dir, deleted after the turn |
| 45 | `Coordinator.Revise.cs:14,26`, `Domain/RevisePrompt.cs:63` `claude -p --output-format json --no-session-persistence ...` | Claude CLI | `codex exec --ephemeral --output-schema` | Billing wording for ChatGPT/OpenAI | B2 |

### History, handover, UI text, docs, tests

| # | Where | Assumes | Codex equivalent | Gap / risk | Plan |
|---|---|---|---|---|---|
| 46 | `Coordinator.Runs.cs:358` PostToolUse write evidence → "confirmed" attribution | Claude tool events | `fileChange` item `completed` | Shell-command writes are only inferred | A: "confirmed" only from completed file-change items |
| 47 | Checkpoints, restore, diff | File-system based | Same | — | G (verified: no transcript reads) |
| 48 | `Handover/*`, `Coordinator.Ownership.cs` (`VerifiedPrincipal` at 68) | Same CLI on both sides | — | Live transfer across providers impossible | A: refuse across providers; text handover allowed |
| 49 | `Handover/HandoverDocument.cs:406` reads CLAUDE.md, AGENTS.md | — | — | — | G |
| 50 | `Domain/TitleDeriver.cs:18` strips "hey claude" | — | Add "codex" | Minor | A |
| 51 | `Domain/GrantLifetime.cs:53`, `History/Retention.cs:52,64` (`Profiles\<acc>\claude`), `Coordinator.Git.cs:56,152`, `App/Notifier.cs:38,44,102`, `App/Bridge.cs` (38 mentions) | "Claude" in user text | Provider name | Wording | A: provider display name; Claude text byte-identical |
| 52 | `web/src/dialogs.ts` (66), `main.ts` (32), `chat.ts` (11), `editor.ts`, `diffpage.ts`, `copy.ts`, `revise.ts` | "Claude", "Claude Code" | Provider name | Renderer checks pin Claude wording | A |
| 53 | docs 01-12, `THREAT-MODEL.md`, `CAPABILITIES.md`, `RECOVERY.md`, `TRACEABILITY.md`, `VERIFICATION.md`, `README.md` | Claude only | — | — | Update per phase |
| 54 | `test/AgentsToTabs.Tests/*` (HeadlessTests 65, R2Tests 40, AuditRemainingTests 49, CoordinatorTests 17, LiveTests 23), `tests/*.cs`, `test/ui/renderer_checks.py` (55) | Fixtures speak Claude stream-json | Fake Codex from recorded JSON-RPC fixtures + schema fixture | — | Keep all; add Codex suites |

## Draft threat-model delta (Codex column)

| Guarantee (Claude today) | Codex with `approvalPolicy: untrusted`, `sandbox: read-only`, isolated `CODEX_HOME` | Status |
|---|---|---|
| Every tool call checked before it runs, fail-closed | Only commands Codex does not class as safe, and every file change, reach the app; safe read commands (`ls`, `cat`, `rg`, …) run without asking | **weaker** unless B1 is solved |
| Reads outside the project denied (Project) | Read-only sandbox does not restrict reads; safe read commands are not seen | **weaker** |
| Writes outside project/grants denied | Every patch asks; sandbox blocks direct writes by commands; whether an approved command runs inside or outside the sandbox must be verified | same, if verified |
| First-writer reservations | Decided in the file-change approval answer | same for patches; commands that write are only checked by `DecideShell` heuristics, as today |
| Questions answered only in the app | `item/tool/requestUserInput`, approvals over stdio, checked against the open request id and lease | same |
| User config cannot widen behavior | Isolated `CODEX_HOME`, `--strict-config`, `-c` overrides; machine-wide managed config may still apply | same, minus managed config |
| Child processes die with the session | Job object; Windows sandbox helper behavior unverified | B6 |
| Sandbox actually enforced on Windows | Codex 0.174.0 reports `windowsSandbox/readiness` `notConfigured` on a fresh `CODEX_HOME`, so `read-only` may not be enforced by the OS; the app's approval checks are the gate | **weaker**, documented (Phase 5) |
| Turbo explicit and consented | Offered for Codex (`approvalPolicy: never`, `danger-full-access` in `thread/start`; never the CLI bypass flags) after the same one-time waiver and red label | same |

## Decisions (user, 2026-12-19)

### New permission modes, for every provider

The three modes become four, named for people, each with an (i) that explains it in one or two plain lines:

| Mode | Behavior | Replaces |
|---|---|---|
| **Restrictive** | Asks for almost everything. | Restricted Mode |
| **Moderate** (default for new sessions) | Safe actions run; risky or dangerous ones ask you. | New middle ground |
| **Turbo (this folder only)** | Everything inside the session's folders runs without asking; anything outside is blocked and asks you. | Project Mode: existing Project sessions and defaults migrate here |
| **Turbo** | No checks. One-time waiver and red label, as today. | Turbo |

This changes Claude behavior too (names, the new Moderate mode, and outside-folder actions asking instead of only being denied). Each change gets its own tests and changelog lines. Codex maps: Restrictive and Moderate → `untrusted` approvals, read-only sandbox, app policy answers each request (safe reads run, as the Moderate wording says); Turbo (this folder only) → approvals answered by the folder policy, writes only inside the session's folders; Turbo → `never` + `danger-full-access` after the waiver.

### Other answers

| # | Question | Decision |
|---|---|---|
| B1 | Unchecked reads on Codex | Resolved by the mode redesign: Moderate allows safe reads by definition; Restrictive and Turbo (this folder only) still check every request Codex sends. Verify with a short live run. |
| B2 | Revise with AI | Uses the session account's provider by default (Codex on Codex, Claude on Claude); a setting lets the user change it. |
| B3 | Turbo on Codex | Allowed after the one-time warning, like Claude. |
| B4 | "Allow for this session" | Hidden on Codex. |
| B5 | Old Codex chats in `~/.codex` | Listed in Sessions. Continuing one makes a copy in the app account; the original stays. Deleting a session deletes it everywhere, from the app and from Codex's own store (same undo window as Claude). This is a user-approved exception to "never write into `~/.codex`", limited to that one session's files. |
| B6 | Windows sandbox / helper processes | Verify with short live runs. |
| B7 | Environment | Hide both ways: Claude launches drop OPENAI_*/CODEX_*, Codex launches drop ANTHROPIC_*/CLAUDE_*. |
| B8 | Existing Codex login | Not offered; each app account signs in fresh in its own profile. |
| B9 | Protocol | `codex app-server`, pinned to a tested version range. |
| — | Live tests | Small, short real Codex runs are allowed without asking each time (they use the ChatGPT allowance). Large or paid API runs still need a yes. |
