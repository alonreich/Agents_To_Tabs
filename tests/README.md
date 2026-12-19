# Offline regression suite

Run the complete suite from the repository root after every change to a project file, including tests, configuration, instructions and documentation.

```powershell
.\test\run-tests.cmd
```

The command forwards to `tests/run.ps1`. Running the following command directly has the same effect.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\run.ps1
```

The runner waits for other agents using the runner in the same Windows session. A nonzero exit means a check failed or could not run. Read the affected logs, correct the cause and repeat the full command. If another agent edits the tested files during verification, repeat the run. Keep all regression assertions.

## What runs

| Files | Coverage |
|---|---|
| `tests/QaWorkflows.cs` | Coordinator and host regressions for the original QA investigation, including failed saves, ownership, delivery, usage, restore and history. |
| `tests/QueuePersistenceTests.cs` | Injected SQLite failures during queue edits, cancel, undo and both writes of a resend, followed by retry checks. |
| `tests/SubmissionReceiptTests.cs` | Duplicate submissions with unchanged, removed or added attachments. |
| `tests/ProviderGoldenTests.cs` | Golden Claude launch for every account kind and mode: arguments, environment keys and values, sanitized variables, settings file, stream arguments and process environment; the Claude provider builds the same launch. |
| `tests/ProviderLayerTests.cs` | Provider registry and capabilities, and normalization of Claude lines and control requests into provider-neutral events. |
| `tests/CodexAccountTests.cs` | Codex accounts: OpenAI key checks, private `CODEX_HOME`, sign-in state and identity from `account/read` through a scripted app-server (`tests/FakeCodex.cs`), in-memory API keys, ChatGPT and device-code sign-in, forbidden options, keys hidden both ways, OpenAI links. |
| `tests/CodexSessionTests.cs` | Codex sessions through a scripted app-server: thread start and resume with safe policies, thread id adoption, prompts as turns, chat lines, file and command approvals through the app's policy (allow, decline outside the project, ask card and answer), questions, refused requests, withdrawn approvals, interrupt, unexpected exit, in-memory API key, shell unwrapping |
| `tests/CodexUsageReviseTests.cs` | Codex rate-limit windows to five-hour and weekly usage, *Refresh usage* through `account/rateLimits/read`, Revise with Codex in an ephemeral read-only thread, the *Revise with AI uses* setting |
| `tests/CodexExternalTests.cs` | Codex chats read from rollout files, shown only for Codex accounts, continued as a copy (original unchanged, `thread/resume`), deleted everywhere after undo, unopened chats deleted alone, recently written chats refused, copy and delete stay inside their folders |
| `tests/CodexDiscoveryTests.cs` | Codex version parsing, tested version range, discovery and probing of a chosen file, readiness messages and snapshot, setup unlocks with any ready provider that has an account, the chosen Codex is a machine setting kept by resets. |
| `tests/ProviderBoundaryTests.cs` | Old records load as Claude Code, sessions keep their provider, Codex sessions need a ready Codex, capability refusals, transfers and external resume never cross providers, provider fields in the snapshot. |
| `tests/TransferIdentityTests.cs` | Receiver logout, malformed profiles, changed identities and fresh approval after recovery. |
| `tests/SessionDeleteAndUpdatesTests.cs` | Session delete with undo window and Claude Code file wipe, Turbo and update-check waivers, consent settings, update lookups and skipped versions. |
| `tests/ClaudeUpdateRepairTests.cs` | Placeholder `claude.exe` detection without starting it, the postinstall repair, the npm update command with allowed install scripts, broken-install readiness and update result notices. |
| `tests/editor.test.mjs` | Draft switching, closing and flushing during edits, permissions, Sessions without a removed list and session delete with Ctrl+Z undo. |
| `tests/AssistTests.cs` | Learned sentences (pairs, limits, skipped commands and secrets, encrypted storage, learning off, forget) and recipes. |
| `tests/NotifierTests.cs` | Attention transitions, toast XML escaping and arguments, jump-list pipe messages, badge image and notification answers. |
| `tests/WorktreeShipTests.cs` | Real Git in temp folders: separate copy (worktree) add/remove, commit with shell characters, push to a local bare remote, copy offer rules and refusals. |
| `tests/ForecastTests.cs` | Usage run-out forecast windows and thresholds. |
| `tests/QaChaosCoverageTests.cs` | Chaos cases for Git actions and the forecast: failed push and retry, no remote, a stale `index.lock` left by a crash, a copy branch that appeared meanwhile, missing Git, readings stamped after a clock change. |
| `tests/QaDefectRegressionTests.cs` | One regression per defect of the latest QA round (QA #1–#9): reviewed files only and busy sibling sessions in *Commit and share*, subfolder copies, copy removal, oversized hook events, forecast after a sign-in change, forgetting and learning sentences. |
| `tests/ArchitectureAuditFixTests.cs` | Pre-ship architecture audit: `openExternal` domain allowlist, size-capped reads and streaming hashes, checkpoint and PostToolUse file reads outside the coordinator lock, disk-heavy bridge requests off the UI thread, and the chained status-line timeout. |
| `tests/SpellingAndReviseTests.cs` | Spelling settings validation and specific save errors, resets that keep the dictionary, the spelling switch in its own section, project words, dictionary import/export, revise prompt building and parsing, the one-off revise process (fake runner) leaving the session untouched, one revision per account and cancel. |
| `tests/assist.test.mjs` | Phrase suggestions and the real Harper grammar engine over loopback (spelling, grammar and positions after emoji), code-like text, auto-correct, dictionary and project words, ignored issues and turned-off rules. |
| `test/AgentsToTabs.Tests/*.cs` | All offline xUnit cases including domain, lifecycle, transfer, storage, terminal, permissions, request validation, usability and previous audits. |
| `test/ui/editor_checks.mjs` | Existing Node editor regressions with CodeMirror and a simulated host. |
| `test/ui/renderer_checks.py` | The local web bundle in headless Edge with a simulated desktop host, offline browser context and local file routing. |

By default the runner excludes `LiveTests.cs`. The suite uses temporary profiles and projects, simulated workers, local subprocesses for terminal checks and a dedicated Edge test profile. It also type-checks and builds the UI. Live sign-in, physical devices, native desktop behavior and installer flows still need separate verification.

## Optional local Claude CLI tests

With explicit approval, run `.\test\run-tests.cmd -IncludeLive` for the full suite including all four CLI tests. To run just those four, use `powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\run.ps1 -IncludeLive -TestFile LiveTests -SkipUi`. Results replace `logs/LiveTests/result.log`.

The tests probe the installed Claude Code version and check startup, a permission prompt, and image delivery with session renaming. Each session uses a disposable home, profile and project, a restricted environment, a dummy key and a local HTTP server on 127.0.0.1. The server supplies model replies. The permission test allows a fixed command that creates a folder and prints text inside the disposable project. The runner enables live checks only for that test file.

## Prerequisites

Use Windows, PowerShell, the .NET 11 SDK and Desktop runtime, Node.js (tested with 26), Python with Playwright, and Microsoft Edge. The Core, App, Hook and test projects need restored assets and cached NuGet packages. The web packages under `web/node_modules` must already exist. The runner performs no installs or restores. Edge uses the dedicated test profile described in [the original test guide](../test/README.md).

## Adding checks

Place xUnit files directly under `tests/` or `test/AgentsToTabs.Tests/`. Use the namespace `AgentsToTabs.Tests`, public top-level test classes, and standard `[Fact]` or `[Theory]` methods. Keep each class in one file. `Offline.props` links the new C# files into the existing test assembly. Reuse `CoordinatorFixture`, its temporary folders and fake workers. Put Node test files directly under `tests/` or `test/ui/` with the extension `.mjs`. Use a unique file stem across all suites. Add Python checks to the existing renderer script.

## Results and focused runs

Each test file owns `logs/<file-stem>/result.log` with named results for its cases. The latest renderer JSON and screenshots share `logs/renderer_checks/`. Build logs are in `logs/DotNetBuild/`, `logs/TypeScript/` and `logs/WebBuild/`. The runner replaces each selected folder, discards temporary .NET binaries and preserves results for suites it did not run. It removes old timestamped reports from the earlier runners after a successful full run. No test history is kept. Counts refer to executions and include overlapping regressions.

For diagnosis, run a single .NET file or a VSTest filter. A filtered run replaces the result for files with matching cases. Follow it with a full run.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\run.ps1 -TestFile QueuePersistenceTests -SkipUi
.\test\run-tests.cmd -Filter "FullyQualifiedName~R2HandoverTests" -SkipUi
```

`-Configuration Release` selects Release. `-Baseline` and `-Reproduce` remain accepted for compatibility. All offline checks are enabled by default. Direct `dotnet test` runs the original project only and writes its combined report to `logs/AgentsToTabs.Tests/result.html`.
