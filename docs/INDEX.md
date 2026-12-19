# Agents To Tabs

Windows 11 desktop app for multiple Claude Code sessions. Start with the row for your task. Read [architecture](01-architecture.md) for cross-process flows.

## Shared constraints

- The in-process Coordinator owns state under `_gate`. The host validates renderer requests, account, ownership generation and controlling lease as applicable.
- Require hook readiness before dispatch. Never retry unknown delivery automatically.
- The host leaves `~/.claude` and `~/.codex` untouched, except that deleting a session removes that session's own Claude Code files (`ClaudeSessionFiles`) or that chat's own Codex rollout files (`CodexSessionFiles`) after the undo window. Codex chats in `~/.codex` are only read; continuing one copies its rollout into the account's own `CODEX_HOME`. Project writes require preview and approval for `TASK-IN-PROGRESS.md` or an approved restore, or a native confirmation for each Git action (`git worktree add`/`remove` for a session's separate copy; `git add -A`, `commit`, `push`, `gh pr create` from *Commit and share*). Agent actions follow the permission policy. Project Mode uses blocking PreToolUse hooks and provides no OS sandbox.
- Edit `web/src`. `web/build.mjs` generates `src/AgentsToTabs.App/wwwroot`. Keep compiled, artifacts, bin, obj and node_modules outputs untracked.
- Run `.\test\run-tests.cmd` from the root after each change. Check `logs/<file-stem>/result.log`. Live CLI tests and official releases require separate approval.
- Update the relevant module and [traceability](TRACEABILITY.md) for behavior changes. Add one line under `## [Unreleased]` in both [user changes](CHANGELOG.md) and [developer changes](changes.md).

## Task index

Source roots used below — **Core** `src/AgentsToTabs.Core`, **Coordinator** `src/AgentsToTabs.Core/Coordinator`, **App** `src/AgentsToTabs.App`, **Web** `web/src`, **Hook** `src/AgentsToTabs.Hook`. Other paths start at the repository root.

| Task | Read | Start in |
|---|---|---|
| State, queue, Stop & Edit, retries, priorities, dependencies | [Coordinator](02-coordinator.md), [scheduling](07-usage-scheduling.md) | Coordinator, Domain |
| Launch, discovery, profiles, chat replay, questions, process stop | [Launch](03-terminal-and-launch.md), [hooks](04-hooks-and-permissions.md), [UI](10-web-ui.md) | Claude, Terminal, chat.ts |
| Readiness, paths, grants, permission modes, security review | [Policy](04-hooks-and-permissions.md), [threat model](THREAT-MODEL.md), [storage](05-storage-and-security.md) | Ipc/HookServer.cs, Domain |
| Usage, billing, thresholds and resets | [Usage](07-usage-scheduling.md), [queue](02-coordinator.md) | Domain, Coordinator.Queue.cs |
| Data location, encryption, schema, settings export and removal | [Storage](05-storage-and-security.md), [settings](UI-SETTINGS.md) | Storage, Coordinator.Data.cs |
| File history, diffs, restore, retention | [History](06-history-and-diff.md), [diff controls](06-history-and-diff.md#diff-windows), [storage](05-storage-and-security.md) | History, Diff |
| Handover, transfer, reclaim | [Ownership](08-handover-ownership.md), [holds](02-coordinator.md) | Handover, Coordinator.Ownership.cs |
| Accounts, login, keys, switching | [Account dialogs](UI-SETTINGS.md), [ownership](08-handover-ownership.md), [launch](03-terminal-and-launch.md), [bridge](BRIDGE.md) | Coordinator.Workspace.cs, dialogs.ts |
| Drafts, send keys, images, Notepad++ | [Editor](09-drafts-editor.md), [UI](10-web-ui.md) | editor.ts, Coordinator.Drafts.cs, Coordinator.Attachments.cs |
| Layout, shortcuts, gallery, notifications | [UI](10-web-ui.md), [host](11-desktop-host.md) | web/src, Attention.cs |
| New actions and window access | [UI](10-web-ui.md), [contract](BRIDGE.md), [coordinator](02-coordinator.md) | bridge.ts, Bridge.cs, Domain/RequestSchema.cs |
| Voice, tray, startup, windows, exit | [Desktop host](11-desktop-host.md), [restart](02-coordinator.md#restart-recovery) | App.xaml.cs, MainWindow.xaml.cs, Tray.cs, MemoRecorder.cs |
| Failed sign-in, interrupted sends, restores, transfers, DB or uninstall | [Recovery](RECOVERY.md) | Match the symptom first |
| Build, tests and per-user MSI | [Build](12-build-test-install.md), [runner](../tests/README.md) | build, installer, test, tests |
| CI, official signing and publication | [Release](RELEASE.md) | build/official.mjs |
| Second provider (OpenAI Codex): Claude coupling inventory, blockers | [Providers](PROVIDERS.md), [launch](03-terminal-and-launch.md), [threat model](THREAT-MODEL.md) | Providers, Claude, Terminal, Coordinator.Stream.cs, chat.ts |
| Coverage, pending checks and original requirements | [Capabilities](CAPABILITIES.md), [Q/A IDs](TRACEABILITY.md), [evidence](VERIFICATION.md), [design](../01-Design-Plan.md) | Search by decision or acceptance ID |
