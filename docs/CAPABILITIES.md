# Capability report (v0.1.0)

Environment observed: Windows 11 Pro 10.0.26300 x64 · .NET SDK 11.0.101 · WebView2 158 · Node 26.14 · Claude Code 2.1.346 (npm) · build date 2026-12-14.

Legend: **Verified** = automated test or direct observation in this environment · **Implemented** = code complete, not yet exercised end-to-end · **Partial** · **Not implemented**.

## Validation gates

| Gate | Status | Evidence / remaining |
|---|---|---|
| G1 Conversation fidelity (headless) | **Partly verified** | Owner decision: no terminal; Claude Code runs in stream-json mode and the app renders everything. Verified with the real `claude` 2.1.347 in an isolated profile: kill-on-close job, `initialize` answered (commands, models), SessionStart hook reaches the app, run becomes Ready, clean shutdown, no prompt sent. Permission questions, partial text, tool results, `result` turn end and rate-limit readings verified against recorded protocol lines (`HeadlessTests`, renderer checks). Permission round trip verified live with the real CLI against a local fake Anthropic API: Restricted Mode `mkdir` → `can_use_tool` → app Allow → command ran in the project → final reply → turn finished. Also verified live the same way: a pasted image reaches the API as an image block and the reply comes back; a rename reaches Claude Code's transcript as its session name. Not yet verified live: `--resume` history against a signed-in profile, a completed browser sign-in (needs a real account). |
| G2 Windows boundaries | **Partly verified** | Pipes are `CurrentUserOnly`; data folders ACL-hardened to user + SYSTEM; DPAPI/AES-GCM per account verified; fail-closed hook verified (exit 2 when unreachable). Not tested with a second Windows user. Project Mode is policy enforcement via hooks, **not** an OS sandbox (owner decision). |
| G3 Accounts and usage | **Partly verified** | Isolated `CLAUDE_CONFIG_DIR` verified (live test). Usage decision logic verified by tests (95 %/2 h, 98 % weekly, exhaustion, stale readings, one Continue per window). Live status-line readings require a signed-in profile and were not exercised (no prompts were sent by design). |
| G4 Capture and recovery | **Partly verified** | Diff, 3-way merge, revert-against-newer-file, handover publish with expected-hash check, DB migration, crash-restart recovery verified. FileSystemWatcher capture, overflow reconcile and retention eviction implemented but not covered by automated tests. |
| G5 Lifecycle and UX | **Partly verified** | MSI builds and administratively extracts (507 files, both shortcuts with icon, per-user). UI renders (headless Edge with mocked host). App process starts with its window. Tray, close-to-tray and restart flows not yet exercised interactively (workstation was locked during the smoke run). |

## Claude Code capability matrix (2.1.346)

| Capability | Used for | Status |
|---|---|---|
| `--session-id`, `--resume`, `--settings`, `--permission-mode`, `--add-dir`, `--name` | Launch / resume | Confirmed in `--help` |
| PreToolUse exec-form hook with `onFailure: block` (≥ 2.1.295) | Project Mode gate | Implemented; fail-closed path verified |
| UserPromptSubmit `additionalContext` | Peer updates | Implemented |
| Notification (`permission_prompt`, `idle_prompt`, …), Stop, StopFailure, Interrupt, SessionStart | Readiness / queue evidence | Implemented |
| InstructionsLoaded (AGENTS.md ≥ 2.1.346) | Instruction evidence | Implemented |
| Status line JSON `rate_limits`, `context_window`, `cost`; `refreshInterval: 30` | Usage strip | Implemented; requires subscriber login |

## Known limitations

- Folder / website / MCP **grants** are managed per project (tab › More › *Folder & website access*). Folder grants reach a running Claude process only after it restarts (`--add-dir`).
- Undo sets cover one prompt or the whole session; renamed files must be restored one by one. Prompt grouping needs Claude Code's `prompt_id` (falls back to the queue item).
- App data removal: selected categories immediately (Settings › Storage (Danger zone)); *everything* is deleted after Exit (native confirmation shows the exact folder). Uninstall alone preserves data.
- Component installation: Claude Code (visible npm install) and Node.js LTS (visible `winget install OpenJS.NodeJS.LTS`, may ask for elevation).
- Auto-navigation switches to a resumed tab only when nothing else holds it, after the quiet time in Settings (0 = suggest only), and never while you type, select text, resize, have a dialog open, the app is minimized or another window is in front; **Go now** and **Dismiss** stay until used.
- Turbo is temporary per process: it ends when the start fails, the process exits or is stopped. A Turbo default applies only to sessions created after it was set.
- Project instructions: Session details shows CLAUDE.md, AGENTS.md and `.claude/rules` as detected, pending, confirmed loaded, excluded, not loaded or unknown. Confirmation needs Claude Code's `InstructionsLoaded` event (AGENTS.md: 2.1.346+). The app never adds or edits instructions.
- Storage: the budget counts history, database, exchange files, session runtime files, sign-in profiles, handover backups, diagnostics and staging. When it is full, new file versions are not saved and appear as gaps.
- Performance: only a 20k-line diff budget (< 2 s) is measured automatically; UI frame times are not measured.
- The MSI is unsigned; SmartScreen may warn.

## Implementation audit status (14 Dec 2026)

Fixed and covered by tests: 01, 02, 12, 13, 14, 16, 17, 18, 21, 24, 26, 31, 32, 33, 39, 41, 42, 43, 45, 48, 55. Fixed in code, end-to-end check pending: 04 (restart in the middle of a multi-file undo), 05 and 06 (bridge filtering and guard), 07, 08 (wording only), 15, 22, 27, 29, 35, 36, 44, 50, 52. Second batch, fixed with regression tests: 03, 09, 10, 11, 19, 20, 23, 28, 30, 34, 38, 40, 46, 47, 54, 56. Fixed with tests, one part only checkable outside CI: 25 (transfer receive with a real Claude Code), 37 (live Notepad++), 49 (clean Windows profile), 51 (a second Windows user needs a VM), 53 (idle switch and live editor settings). None open. Details: `TRACEABILITY.md`.

## R2 audit status (14 Dec 2026)

50 items, tracked in `TRACEABILITY.md`. None is marked Verified: each needs a desktop, fake-CLI or VM run that does not exist yet (R2-50).

- Implemented, awaiting verification: 04, 05, 10–34, 36–41, 43, 45, 48.
- Partially implemented: 02, 03, 06, 07, 09, 35, 42, 44, 46, 47, 49, 50.
- Blocked: 01 (needs an OS containment prototype), 08 (needs a second Windows user on a VM).

What this means today: real-project use is supported with the limits above (Project Mode is a policy, not a sandbox). Unattended operation is not claimed: it waits for the fake-CLI and desktop layers of R2-50. Account transfer works in tests (staged, crash-reconciled, single-use plans), but has not been run against two real sign-ins.

