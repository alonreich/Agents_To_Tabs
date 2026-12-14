# Capability report (v0.1.0)

Environment observed: Windows 11 Pro 10.0.26300 x64 · .NET SDK 11.0.101 · WebView2 158 · Node 26.14 · Claude Code 2.1.346 (npm) · build date 2026-12-14.

Legend: **Verified** = automated test or direct observation in this environment · **Implemented** = code complete, not yet exercised end-to-end · **Partial** · **Not implemented**.

## Validation gates

| Gate | Status | Evidence / remaining |
|---|---|---|
| G1 Terminal fidelity | **Partly verified** | ConPTY + kill-on-close job verified with `cmd.exe` (output, input, job membership, shutdown) and with the real `claude` 2.1.346 (welcome screen rendered in an isolated profile, clean shutdown, no leftover run). Not yet verified: menus/permission dialogs, Unicode/IME, resize under load, `--resume` recovery against a logged-in profile. |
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
- App data removal: selected categories immediately (Settings › Data); *everything* is deleted after Exit (native confirmation shows the exact folder). Uninstall alone preserves data.
- Component installation: Claude Code (visible npm install) and Node.js LTS (visible `winget install OpenJS.NodeJS.LTS`, may ask for elevation).
- Auto-navigation (Q52) switches to a resumed tab only after the quiet time in Settings (0 = suggest only), never while you type, select text or have a dialog open; **Go now** and **Stay here** are offered.
- Project instructions: Session details shows CLAUDE.md, AGENTS.md and `.claude/rules` as detected, pending, confirmed loaded, excluded, not loaded or unknown. Confirmation needs Claude Code's `InstructionsLoaded` event (AGENTS.md: 2.1.346+). The app never adds or edits instructions.
- Storage: the budget counts history, database, exchange files, session runtime files, sign-in profiles, handover backups, diagnostics and staging. When it is full, new file versions are not saved and appear as gaps.
- Performance: only a 20k-line diff budget (< 2 s) is measured automatically; UI frame times are not measured.
- The MSI is unsigned; SmartScreen may warn.

## Implementation audit status (14 Dec 2026)

Fixed and covered by tests: 01, 02, 12, 13, 14, 16, 17, 18, 21, 24, 26, 31, 32, 33, 39, 41, 42, 43, 45, 48, 55. Fixed in code, end-to-end check pending: 04 (restart in the middle of a multi-file undo), 05 and 06 (bridge filtering and guard), 07, 08 (wording only), 15, 22, 27, 29, 35, 36, 44, 50, 52. Second batch, fixed with regression tests: 03, 09, 10, 11, 19, 20, 23, 28, 30, 34, 38, 40, 46, 47, 54, 56. Fixed with tests, one part only checkable outside CI: 25 (transfer receive with a real Claude Code), 37 (live Notepad++), 49 (clean Windows profile), 51 (a second Windows user needs a VM), 53 (idle switch and live editor settings). None open. Details: `TRACEABILITY.md`.

