# 03 · Claude process hosting and launch

Source: `src/AgentsToTabs.Core/Terminal/`, `src/AgentsToTabs.Core/Claude/` · Tests: `HeadlessTests`, `InfraTests.TerminalTests`, `LiveTests`

Sessions run **headless**: Claude Code speaks JSON lines on stdin/stdout (`StreamWorker` over `PipeProcess`) and the app renders the whole conversation itself (`web/src/chat.ts`). No terminal is shown. `ConPtyProcess`/`TerminalWorker` remain for tests and are no longer used to launch Claude.

## Provider layer (`Core/Providers`)

`IAgentProvider` is the seam between the Coordinator and an agent CLI: `BuildLaunch(LaunchRequest)`, `Start(runId, spec)`, `Normalize(message)` and `NormalizeRequest(id, request)` turn provider lines into `AgentEvent` records (`SessionInitialized`, `AssistantText`, `ToolStarted`, `ToolFinished`, `ApprovalRequested`, `ApprovalCancelled`, `TurnEnded`, `UsageObserved`, `PromptSuggested`, `UnsupportedRequest`, `OtherEvent`), plus `Capabilities` flags. `ClaudeCodeProvider` is the only provider: it calls `LaunchBuilder` and `StreamWorker` unchanged. `Run.Provider` comes from `Coordinator.ProviderFor(account)`; `OnStreamMessage` and `OnControlRequest` act on normalized events. The replay buffer and the renderer still carry raw Claude lines. `ProviderGoldenTests` pin the Claude command line, environment keys, settings file and process arguments. See [providers](PROVIDERS.md).

`Account.Provider` and `Mission.Provider` (`ProviderId`, stored as `claudeCode`/`codex`; records without it load as Claude Code) decide the provider. A session takes its account's provider when it is created and keeps it. `StartRun` refuses when the session's provider differs from its account's or has no implementation (`ProviderProblem`). `ProviderCatalog` holds each provider's display name, agent name and `ProviderCapabilities`; `CapabilityProblem` makes the host refuse Allow for this session, model choice, images, Revise with AI and Turbo where the provider lacks them. `ResumeExternal` accepts only Claude Code accounts. The snapshot adds `accounts[].provider`/`providerName` and `tabs[].provider`/`agent`/`caps`.

## Headless process (`PipeProcess.cs`, `StreamWorker.cs`)

- `PipeProcess.Start`: three anonymous pipes; only the child ends are inheritable and `PROC_THREAD_ATTRIBUTE_HANDLE_LIST` limits inheritance to exactly those three handles. Created **suspended** with `CREATE_NO_WINDOW`, assigned to a kill-on-close Job Object, membership verified, then resumed.
- `StreamWorker.Start` adds `--print --input-format stream-json --output-format stream-json --verbose --include-partial-messages --replay-user-messages --permission-prompt-tool stdio`, sets `CLAUDE_CODE_ENTRYPOINT=sdk-ts`, removes `NODE_OPTIONS` (`ProcessArguments`, `ProcessEnvironment`), and sends an `initialize` control request with `promptSuggestions: true` (`StreamWorker.InitializeFields`; its answer is kept as an `app_init` line: slash commands, models, account).
- Output: every stdout line is kept in an 8 MB sequence-numbered buffer (`Snapshot`, `Since`) and sent to the UI through the same `out` channel the terminal used. `stream_event` lines (partial text) are dropped from the buffer once the full `assistant` or `result` line arrives. `control_response` lines answer the app's own requests and are not kept. stderr and non-JSON lines become `app_note` lines.
- Input: `SubmitPrompt` writes one SDK user message (`{"type":"user","message":{...}}`); `WriteUserInput` is refused (no terminal). `Interrupt` sends the `interrupt` control request. `ShutdownAsync`: interrupt → close stdin → wait → terminate job.
- Claude's own requests (`control_request`) raise `ControlRequest`; `can_use_tool` becomes an app question (doc 04), everything else is refused with an error response. Answers are logged into the buffer as `app_answer` lines so every view shows the outcome.

## ConPTY + Job Object (`ConPtyProcess.cs`, `Native.cs`, tests only)

- `Start`: pipes → `CreatePseudoConsole` → process created **suspended** with `PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE` → assigned to a fresh Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) → membership verified (`IsProcessInJob`) → resumed.
- **`STARTF_USESTDHANDLES` with null handles is required.** Without it the child inherits the host's redirected stdio (e.g. under `dotnet test`), reads EOF and exits immediately.
- `ActiveProcessCount` queries `JOBOBJECT_BASIC_ACCOUNTING_INFORMATION`; the buffer length must be exactly 48 bytes (else `ERROR_BAD_LENGTH`).
- `TerminateTree` terminates the job (never matches processes by name). `BuildCommandLine` implements Windows argument quoting; `BuildEnvironmentBlock` sorts and double-null-terminates.

## TerminalWorker (tests only)

Read thread → 4 MB ring buffer with sequence numbers (`Snapshot`, `Since`) → `Output` event. Input:
- `WriteUserInput` (keystrokes from the controller view; tracks `TerminalLineDirty`),
- `SubmitPrompt` (strips control chars, bracketed paste, 120 ms, `\r`),
- `Interrupt` (ESC), `Resize` (clamped),
- `ShutdownAsync(grace)`: ESC → Ctrl+C ×2 → close pseudoconsole → terminate job.

## Claude discovery (`ClaudeLocator.cs`)

`ClaudeLocator.FindAll` keeps existing executables and deduplicates full paths case-insensitively. `Probe` reads `--version` (15 seconds for the process, then up to one second to drain output). `Best` takes the first successful probe in this order.

1. The saved `AppSettings.ClaudePath`.
2. npm installations under `NPM_CONFIG_PREFIX`, `%APPDATA%\npm`, then PATH directories containing `claude.cmd`. Each prefix checks the package executable before the resolved shim target.
3. The native installer at `%USERPROFILE%\.local\bin\claude.exe`. This works without Node.js or npm.

Discovery skips missing or failed candidates without clearing the saved path. If none passes, detection reports missing. Selection uses discovery order, so an older executable that reports a version can still win and then fail readiness. Choose another installation in Settings › Updates and tools and recheck. `components.chooseClaude` requires a host-offered path, verifies that the chosen executable wins and restores the previous choice if redetection selects another copy.

Codex accounts (`Account.Provider = Codex`) keep their own `CODEX_HOME` at `profiles/<account>/codex` (`AppPaths.ProfileCodexDir`). Each sign-in and status check starts `codex app-server --strict-config -c cli_auth_credentials_store=…` (`Providers/Codex/CodexAppServer`, `CodexConnection`, `JsonRpcPeer`) with an environment that drops every `ANTHROPIC_*`, `CLAUDE_*`, `OPENAI_*`, `CODEX_*` and `AGENTSTOTABS_*` variable and sets only `CODEX_HOME`; Claude launches drop `OPENAI_*` and `CODEX_*` (`LaunchBuilder.OtherProviderPrefixes`). ChatGPT sign-in uses `account/login/start` (`chatgpt`, or `chatgptDeviceCode` for method `device`) in `CodexSignInSession`; the host opens the returned page through `ExternalLinks` (now also `openai.com`, `chatgpt.com`) and waits for `account/login/completed`. Status reads `account/read` (email, plan, user id; the principal is `codex:` plus a hash of the user id). API-key accounts keep the key DPAPI-protected and pass it with `account/login/start` `apiKey` to a server started with `cli_auth_credentials_store="ephemeral"`, so no key file is written. `CodexConnection.Start` refuses the bypass flags in `CodexAppServer.ForbiddenArguments`. Codex stderr lines are redacted (`CodexAppServer.Redact`). The Claude usage poller skips Codex accounts. Codex usage comes from `account/rateLimits/updated` during a session (`codex_rate_limits` line, `CodexProvider.Normalize` → `UsageObserved`) and from `account/rateLimits/read` on *Refresh usage* (`RefreshCodexUsageAsync`); `Coordinator.CodexUsage` maps a window of up to 6 hours to the five-hour limit and one of 6 days or more to the weekly limit (`usedPercent`, `resetsAt`), so the usage scheduler works the same for Codex accounts.

Codex sessions (`CodexProvider`, `Providers/Codex/CodexWorker`) run one `codex app-server` per run in the project folder, inside the same kill-on-close Job Object. `CodexProvider.BuildLaunch` returns a `LaunchSpec` with no Claude settings file and a `CodexSessionPlan` (mode, thread to resume or fork, model, in-memory key, title). After `AttachStructured` the Coordinator calls `IHookedSession.Begin`, which gives the worker a hook callback that goes through `HandleHookAsync` with the run nonce, so Codex sessions use the same `SessionStart`, `PreToolUse`, `PostToolUse`, `UserPromptSubmit` and turn-end handlers as Claude. The worker sends `initialize`, then `thread/start` (`thread/resume` with the saved thread id, `thread/fork` for a copy) with `approvalPolicy: untrusted` and `sandbox: read-only`; only Turbo, after the waiver, sends `never` and `danger-full-access`. It turns Codex events into the same chat lines Claude produces (`system/init` with `agent: codex`, `stream_event` text deltas, `assistant` text, thinking and `tool_use`, `user` `tool_result`, `result`), held by a process-less `StreamWorker.Virtual` replay buffer. Command and file-change approvals call the `PreToolUse` hook first: deny declines, allow accepts, anything else becomes a normal ask card (`control_request can_use_tool`) and the answer goes back as `accept` or `decline`; a hook failure declines. Shell wrappers (`powershell -Command`, `pwsh -c`, `cmd /c`, `bash -lc`) are unwrapped first so the PowerShell and shell rules see the real command. `item/tool/requestUserInput` becomes an `AskUserQuestion` card; elicitations are declined and other server requests get a JSON-RPC error. `turn/interrupt` stops a turn. Codex never offers *Allow for this session*.

Codex discovery (`Providers/CodexLocator`, detect only) checks the saved `AppSettings.CodexPath`, `%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe`, the npm package binary under `NPM_CONFIG_PREFIX` and `%APPDATA%\npm`, then `codex.exe` on PATH; it skips the desktop app's `WindowsApps` runtime. `Probe` runs `codex --version` (15 s timeout) and reads the first `x.y.z`. Supported versions are `TestedFrom` (0.174.0) up to, not including, `TestedBefore` (0.175.0); `Coordinator.CodexReadiness` reports `checking`, `missing`, `unverified`, `incompatible` (too old), `unsupported` (newer than tested) or `ready`. Detection never reads Codex sign-in files. Tests set `CodexExeOverride`; with only `ClaudeExeOverride` set, detection finds nothing. `components.chooseCodex` follows the Claude rules (offered path, file name `codex.exe`, version must be read, previous choice restored).

`FindAll` checks npm global prefixes and parses the `claude.cmd` shim to the real `claude.exe`; native installs are labeled non-npm. `Probe` first checks that `claude.exe` starts with a Windows program header (`IsRunnable`: `MZ`, at least 4 KB); a placeholder left by an unfinished npm install gets `PlaceholderProblem` and is never started (starting it shows Windows' "Unsupported 16-Bit Application" dialog). Otherwise `Probe` runs `--version`; `Best`/`Pick` picks the newest npm install or the user's explicit choice (`AppSettings.ClaudePath`). When nothing works, `Coordinator.ClaudeBroken` keeps the placeholder install, readiness becomes `broken` and `ClaudeMissingMessage` (launch, sign-in) points to *Repair Claude Code*. `Capabilities(version)` builds the capability matrix shown in Settings › Updates and tools.

### Claude readiness

Setup uses `ClaudeReadiness` in `Coordinator.Snapshot.cs`. **Start working** requires an account, a verified executable, the installed protection helper and Project Mode support. The minimum for setup is **Claude Code 2.1.295**. Wait for detection, install or update Claude Code if needed, then choose **Retry**. Reinstall Agents To Tabs if the protection helper is missing.

`ProtectionProblem` in `Coordinator.Runs.cs` also checks starts and mode changes. Restricted and Project require the helper and PreToolUse (capability threshold 1.0.0). Project additionally requires fail-closed hooks (2.1.295). Turbo skips this protection check. Its separate consent rules still apply.

The capability matrix distinguishes direct AGENTS.md loading (2.1.277) from the InstructionsLoaded event for that file (2.1.346). Neither sets the setup minimum. See [tested versions](CAPABILITIES.md#validation-gates).

## Launch (`LaunchBuilder.cs`)

- Args: `--session-id <id>` (new) or `--resume <id>`, `--settings <private file>`, `--permission-mode manual|bypassPermissions`, `--add-dir` for folder grants.
- Env: inherited environment minus `SanitizedVariables` (auth/endpoint/provider overrides). Non-existing-login accounts get `CLAUDE_CONFIG_DIR = <data-root>\profiles\<account>\claude`; API accounts get `ANTHROPIC_API_KEY` (decrypted only at launch). Plus `AGENTSTOTABS_PIPE/RUN/NONCE/FAILCLOSED/CHAIN_STATUSLINE`. See [root selection](05-storage-and-security.md).
- Settings file (in `profiles\<account>\runtime\settings-<run>.json`): every event in `HookEvents` → exec-form handler `agentstotabs-hook.exe hook`; PreToolUse has `onFailure: block` outside Turbo; `statusLine` runs `agentstotabs-hook.exe statusline` with `refreshInterval: 30`. An existing user status line is chained, read-only.

## External sessions (`ExternalSessions.cs`)

With `ExternalDiscovery` on (default), `Coordinator.Finder.cs` searches local `projects/*/*.jsonl` transcripts read-only for All, External and Recent. It caches up to 500 per config directory for 15 seconds. It skips hidden or already managed sessions and entries without a working folder.

- A different owner (`session-owner` line with another account UUID) makes the result **copy only**. Many Claude Code versions write no `session-owner` line; an unknown owner can be resumed, because the transcript was found in this account's own profile folder. A write within three minutes also makes the result copy only. **Open as a separate copy** creates a new conversation ID in Project Mode using `--resume` with `--fork-session` and `--session-id`. The original history stays unchanged.
- To continue the original, `ResumeExternal` rescans the profile and refuses a different owner UUID, a write within three minutes or a managed duplicate. When another Claude process runs on the PC (or the process check is unavailable), it opens the tab without starting Claude; the tab offers **I closed it** (see below). Both paths require a successful project claim.
- For a previously adopted session, `ExternalActivityFor` discounts the app's own final writes through two seconds after run end. A recent outside write blocks restart. With an older write and an uncertain process check, **I closed it** permits restart for up to ten minutes. A new write invalidates confirmation.

## Model

`Mission.Model` (null = Claude Code's default). `LaunchBuilder` adds `--model` when set. `Coordinator.SetModel` (bridge `setModel`, a controller-only mutation) checks the name, saves it, and sends the `set_model` control request to a running session.

## Session names

A session name set in the app (`Rename`, also `/rename`) is passed as `--name` at every start and sent live as the `rename_session` control request (`source: host`, `session_id`), so Claude Code's own list and `/resume` show the same name. After each turn `SyncTitleFromClaude` reads the newest `custom-title` line of the transcript (`ExternalSessions.CustomTitle`, last 512 KB); a name changed on Claude's side is taken over (`Mission.ClaudeTitle` remembers the last one seen, so an app rename made while stopped is not undone). The finder and "open outside session" use that name too.

## Images

`attach.add` stores a pasted image (PNG/JPEG/GIF/WebP by magic bytes, ≤ 5 MB, ≤ 8 per message) sealed under `attachments\` (`Coordinator.Attachments.cs`). `Submit(..., attachments)` checks each belongs to the session; dispatch sends one stream-json user message with `image` blocks (base64) before the text. Images over 4 KB in echoed or historical user lines are replaced by `{type:"omitted", bytes}` (`StreamWorker.SlimImages`) so the output buffer is not filled; a missing image fails the item ("Not sent") instead of sending without it.

## Revise with AI (`Coordinator.Revise.cs`, `Domain/RevisePrompt.cs`)

`ReviseAsync` starts `claude` with `ReviseArgs` (`-p --output-format json --no-session-persistence --setting-sources "" --strict-mcp-config --tools ""`) through `PipeProcess` in `Paths.Runtime`, with the account's `AuthEnvironment`. `RevisePrompt.Build` writes the instructions and the draft (in `<draft>`, a nested `</draft>` is defused) plus any answers to stdin. Output is capped at 2 MB and 3 minutes (`ReviseTimeout`); `RevisePrompt.ParseCliOutput` reads the `result` JSON (`corrected`, at most 5 questions with 2–4 options, `improved`). One revision runs per account; `CancelRevise` kills the process tree. Tests inject `CoordinatorOptions.ReviseRunner`. `AppSettings.ReviseWith` (`auto`, `claude`, `codex`; Settings › General › *Revise with AI uses*) picks the engine; `auto` follows the session's provider (`ReviseEngineFor`). When the engine differs from the session's account, the first signed-in account of that provider is used. Codex revisions (`ReviseWithCodexAsync`) start a separate app-server in the account's `CODEX_HOME`, open an `ephemeral` thread with `untrusted`/`read-only` in `Paths.Runtime`, decline every approval and refuse other server requests, and return the last agent message in the same `result` JSON.

## Sign-in (`Coordinator.SignIn.cs`)

- Only the app's own Subscription profiles are signed in by the app: `claude auth login --claudeai|--console|--sso` runs hidden (`SignInSession` over `PipeProcess`, `CLAUDE_CONFIG_DIR` = the profile) and its cleaned output lines go to the UI (`signin` messages; links clickable). A partial line with no newline (Claude Code's "Paste code here if prompted >") is sent after `PartialLineWait` (300 ms) of silence. The dialog also polls `accounts.authStatus` every 4 s while waiting, so a finished browser sign-in shows even if the process end is missed. A code pasted in the dialog is written to its stdin (`accounts.signinInput`). When it exits, `claude auth status --json` decides the result; the app reports the result through `signinEnd`.
- `accounts.authStatus` runs `auth status --json` on demand. API-key accounts need no sign-in. For ExistingLogin, Open Claude Code sign-in launches the installed CLI's own visible `auth login` after native confirmation. Check sign-in verifies the result and requests usage. Only Claude Code manages or renews this shared login.
- For both sign-in types, a successful `AuthStatusAsync` with `LoggedIn` and no problem clears the signed-out flag, re-verifies identity and releases an Authentication provider block for that account. No separate **Recheck** is needed. The diagnostic call during usage refresh (`checkOnly: true`) cannot release that block. See [other provider holds](07-usage-scheduling.md#provider-refusals-domainrefusalscs).

## Conversation history

`Coordinator.ConversationHistory` (bridge `history`) reads the mission's transcript `projects/*/<conversation>.jsonl` from the account's config dir (or the adopted external transcript), read-only and shared, last 3 MB. Only `user`, `assistant` and `compact_boundary` lines are returned; sidechain and meta lines are skipped. The chat shows them above the live run and drops duplicates by `uuid` and message id.

## Gotchas

- Readiness still comes from the SessionStart hook, which fires at startup in headless mode before any message. Folder trust is not asked in print mode; the app's project confinement applies instead.
- On Windows the status line runs through Git Bash: paths use forward slashes.
