# Capability report

Historical v0.1.0 baseline (individual checks below can use later versions): Windows 11 Pro 10.0.26300 x64 · .NET SDK 11.0.101 · WebView2 158 · Node 26.14 · Claude Code 2.1.346 (npm) · build date 2026-12-14.

## Verification scope

- **V / Verified** applies only to the named test, simulation or direct observation. A mixed V / I or partly verified row leaves the other checks pending.
- **I / Implemented** awaits end-to-end verification. **P / Partial** has missing behavior or coverage. **N** means unimplemented. **Blocked** identifies an unmet prerequisite.
- For R2, verification requires the stated end-to-end pass condition. [Test environments](12-build-test-install.md#tests) distinguish mocked host, installed CLI and desktop results.

## Validation gates

| Gate | Status | Evidence / remaining |
|---|---|---|
| G1 Conversation fidelity (headless) | **Partly verified** | Owner decision: no terminal; Claude Code runs in stream-json mode and the app renders everything. Verified with the real `claude` 2.1.347 in an isolated profile: kill-on-close job, `initialize` answered (commands, models), SessionStart hook reaches the app, run becomes Ready, clean shutdown, no prompt sent. Permission questions, partial text, tool results, `result` turn end and rate-limit readings verified against recorded protocol lines (`HeadlessTests`, renderer checks). Permission round trip verified live with the real CLI against a local fake Anthropic API: Restricted Mode `mkdir` → `can_use_tool` → app Allow → command ran in the project → final reply → turn finished. Also verified live the same way: a pasted image reaches the API as an image block and the reply comes back; a rename reaches Claude Code's transcript as its session name. Not yet verified live: `--resume` history against a signed-in profile, a completed browser sign-in (needs a real account). |
| G2 Windows boundaries | **Partly verified** | Pipes are `CurrentUserOnly`; data folders ACL-hardened to user + SYSTEM; DPAPI/AES-GCM per account verified; fail-closed hook verified (exit 2 when unreachable). Not tested with a second Windows user. Project Mode is policy enforcement via hooks, **not** an OS sandbox (owner decision). |
| G3 Accounts and usage | **Partly verified** | Isolated `CLAUDE_CONFIG_DIR` verified (live test). Usage decision logic verified by tests (95 %/2 h, 98 % weekly, exhaustion, stale readings, one Continue per window). Signed-in usage telemetry remains unverified. |
| G4 Capture and recovery | **Partly verified** | Diff, 3-way merge, revert-against-newer-file, handover publish with expected-hash check, fresh DB creation and reopen, crash-restart recovery verified. Retention has automated coverage. Full watcher overflow and eight-day workload checks remain separate. |
| G5 Lifecycle and UX | **Partly verified** | MSI builds and administratively extracts (507 files, both shortcuts with icon, per-user). UI renders (headless Edge with mocked host). App process starts with its window. Tray, close-to-tray and restart flows not yet exercised interactively (workstation was locked during the smoke run). |

## Claude Code capability matrix (2.1.346)

| Capability | Used for | Status |
|---|---|---|
| `--session-id`, `--resume`, `--settings`, `--permission-mode`, `--add-dir`, `--name` | Launch / resume | Confirmed in `--help` |
| PreToolUse exec-form hook with `onFailure: block` (≥ 2.1.295) | Project Mode gate | Implemented; fail-closed path verified |
| UserPromptSubmit `additionalContext` | Peer updates | Implemented |
| Notification (`permission_prompt`, `idle_prompt`, …), Stop, StopFailure, Interrupt, SessionStart | Readiness / queue evidence | Implemented |
| InstructionsLoaded (AGENTS.md ≥ 2.1.346) | Instruction evidence | Implemented |
| Stream `rate_limit_event`, `result.total_cost_usd` and `get_context_usage` | [Usage strip](07-usage-scheduling.md) | Recorded protocol checks. Print mode skips the configured status line (`refreshInterval: 30`). |
| `get_usage` control request | [Five-hour and weekly windows](07-usage-scheduling.md#usage-source), including prompt-free refresh | Offline coverage in [Usage 19–20](TRACEABILITY.md#decisions). Signed-in telemetry remains unverified. |

## Known limitations

- Folder / website / MCP **grants** are managed per project (tab › More › *Project access*). Folder grants reach a running Claude process only after it restarts (`--add-dir`).
- Undo sets cover one prompt or the whole session; renamed files must be restored one by one. Prompt grouping needs Claude Code's `prompt_id` (falls back to the queue item).
- App data removal: selected categories immediately (Settings › Storage (Danger zone)); *everything* is deleted after Exit (native confirmation shows the exact folder). Uninstall alone preserves data.
- Component installation: Claude Code (visible npm install) and Node.js LTS (visible `winget install OpenJS.NodeJS.LTS`, may ask for elevation).
- Auto-navigation switches to a resumed tab only when nothing else holds it, after the quiet time in Settings (0 = suggest only), and never while you type, select text, resize, have a dialog open, the app is minimized or another window is in front; **Go now** and **Dismiss** stay until used.
- Turbo is temporary per process: it ends when the start fails, the process exits or is stopped. Picking a mode changes one session only; the default for new sessions (Turbo included) is set in Settings › General or with *Make … the default* in the mode menu. Turbo needs a one-time risk waiver (`TurboRiskAccepted`); without it a Turbo default starts new sessions in Project.
- Project instructions: Session details shows CLAUDE.md, AGENTS.md and `.claude/rules` as detected, pending, confirmed loaded, excluded, not loaded or unknown. Confirmation needs Claude Code's `InstructionsLoaded` event (AGENTS.md: 2.1.346+). The app never adds or edits instructions.
- [Storage](05-storage-and-security.md) inventories protected and removable data. Only removable data counts toward the adaptive 2 GB budget. Cleanup targets 85%. Failed reservations cause history gaps while protected data stays intact.
- Performance: only a 20k-line diff budget (< 2 s) is measured automatically; UI frame times are not measured.
- [Official releases](RELEASE.md) require signing and verification. A self-signed certificate lacks public trust. Development builds can be unsigned.

## Outstanding verification

See [evidence and pending checks](TRACEABILITY.md). Transfer tests cover staged, crash-reconciled, single-use plans. Two real sign-ins remain unverified. Unattended operation is unproven pending the R2-50 journeys.
