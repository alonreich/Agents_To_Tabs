# 03 · Terminal hosting and Claude launch

Source: `src/AgentsToTabs.Core/Terminal/`, `src/AgentsToTabs.Core/Claude/` · Tests: `InfraTests.TerminalTests`, `LiveTests`

## ConPTY + Job Object (`ConPtyProcess.cs`, `Native.cs`)

- `Start`: pipes → `CreatePseudoConsole` → process created **suspended** with `PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE` → assigned to a fresh Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) → membership verified (`IsProcessInJob`) → resumed.
- **`STARTF_USESTDHANDLES` with null handles is required.** Without it the child inherits the host's redirected stdio (e.g. under `dotnet test`), reads EOF and exits immediately.
- `ActiveProcessCount` queries `JOBOBJECT_BASIC_ACCOUNTING_INFORMATION`; the buffer length must be exactly 48 bytes (else `ERROR_BAD_LENGTH`).
- `TerminateTree` terminates the job (never matches processes by name). `BuildCommandLine` implements Windows argument quoting; `BuildEnvironmentBlock` sorts and double-null-terminates.

## TerminalWorker

Read thread → 4 MB ring buffer with sequence numbers (`Snapshot`, `Since`) → `Output` event. Input:
- `WriteUserInput` (keystrokes from the controller view; tracks `TerminalLineDirty`),
- `SubmitPrompt` (strips control chars, bracketed paste, 120 ms, `\r`),
- `Interrupt` (ESC), `Resize` (clamped),
- `ShutdownAsync(grace)`: ESC → Ctrl+C ×2 → close pseudoconsole → terminate job.

## Claude discovery (`ClaudeLocator.cs`)

`FindAll` checks npm global prefixes and parses the `claude.cmd` shim to the real `claude.exe`; native installs are labeled non-npm. `Probe` runs `--version`; `Best` picks the newest npm install or the user's explicit choice (`AppSettings.ClaudePath`). `Capabilities(version)` builds the capability matrix shown in Settings › Components.

## Launch (`LaunchBuilder.cs`)

- Args: `--session-id <id>` (new) or `--resume <id>`, `--settings <private file>`, `--permission-mode manual|bypassPermissions`, `--add-dir` for folder grants.
- Env: inherited environment minus `SanitizedVariables` (auth/endpoint/provider overrides). Non-existing-login accounts get `CLAUDE_CONFIG_DIR = %LOCALAPPDATA%\AgentsToTabs\profiles\<account>\claude`; API accounts get `ANTHROPIC_API_KEY` (decrypted only at launch). Plus `AGENTSTOTABS_PIPE/RUN/NONCE/FAILCLOSED/CHAIN_STATUSLINE`.
- Settings file (in `profiles\<account>\runtime\settings-<run>.json`): every event in `HookEvents` → exec-form handler `agentstotabs-hook.exe hook`; PreToolUse has `onFailure: block` outside Turbo; `statusLine` runs `agentstotabs-hook.exe statusline` with `refreshInterval: 30`. An existing user status line is chained, read-only.

## External sessions (`ExternalSessions.cs`)

Read-only scan of `projects/*/*.jsonl` transcripts in the relevant config dir (shared file access). A session is shown only if its `session-owner` accountUuid matches the profile's `oauthAccount.accountUuid`; others are counted as unverified. Resuming one creates a managed mission and launches `--resume`.

## Gotchas

- Never type into login/trust/onboarding screens; readiness comes from hooks only.
- On Windows the status line runs through Git Bash: paths use forward slashes.
