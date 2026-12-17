# Capability report

Historical v0.1.0 baseline (individual checks below can use later versions): Windows 11 Pro 10.0.26300 x64 · .NET SDK 11.0.101 · WebView2 158 · Node 26.14 · Claude Code 2.1.346 (npm) · build date 2026-12-14.

## Verification scope

- **V / Verified** applies only to the named test, simulation or direct observation. A mixed V / I or partly verified row leaves the other checks pending.
- **I / Implemented** awaits end-to-end verification. **P / Partial** has missing behavior or coverage. **N** means unimplemented. **Blocked** identifies an unmet prerequisite.
- For R2, verification requires the stated end-to-end pass condition. [Test environments](12-build-test-install.md#tests) distinguish mocked host, installed CLI and desktop results.

## Validation gates

See [gate evidence and remaining checks](VERIFICATION.md#gate-evidence) for the exact environment and observations.

| Gate | Status | Evidence / remaining |
|---|---|---|
| G1 Conversation fidelity (headless) | **Partly verified** | Headless startup and controlled protocol checks passed. Signed-in resume and browser sign-in remain open. |
| G2 Windows boundaries | **Partly verified** | Local protections were checked. Second-user isolation still needs a separate run. |
| G3 Accounts and usage | **Partly verified** | Profile isolation and usage decisions have coverage. Signed-in telemetry remains open. |
| G4 Capture and recovery | **Partly verified** | Capture and recovery have automated coverage. Watcher overflow and the eight-day workload need separate checks. |
| G5 Lifecycle and UX | **Partly verified** | MSI extraction and the initial window were checked. Interactive lifecycle checks remain open. |

## Claude Code capability matrix (2.1.346)

| Capability | Used for | Status |
|---|---|---|
| `--session-id`, `--resume`, `--settings`, `--permission-mode`, `--add-dir`, `--name` | Launch / resume | Confirmed in `--help` |
| PreToolUse exec-form hook with `onFailure: block` (≥ 2.1.295) | Project Mode gate | Implemented; fail-closed path verified |
| UserPromptSubmit `additionalContext` | Peer updates | Implemented |
| Notification (`permission_prompt`, `idle_prompt`, …), Stop, StopFailure, Interrupt, SessionStart | Readiness / queue evidence | Implemented |
| InstructionsLoaded for AGENTS.md (event ≥ 2.1.346, direct loading ≥ 2.1.277) | Instruction evidence | Implemented |
| Stream `rate_limit_event`, `result.total_cost_usd` and `get_context_usage` | [Usage strip](07-usage-scheduling.md) | Recorded protocol checks. Print mode skips the configured status line (`refreshInterval: 30`). |
| `get_usage` control request | [Five-hour and weekly windows](07-usage-scheduling.md#usage-source), including prompt-free refresh | Offline coverage in [Usage 19–20](TRACEABILITY.md#decisions). Signed-in telemetry remains unverified. |

## Known limitations

- Folder / website / MCP **grants** are managed per project (tab › More › *Project access*). Folder grants reach a running Claude process only after it restarts (`--add-dir`).
- Undo sets cover one prompt or the whole session; renamed files must be restored one by one. Prompt grouping needs Claude Code's `prompt_id` (falls back to the queue item).
- App data removal: selected categories immediately (Settings › Storage (Danger zone)); *everything* is deleted after Exit (native confirmation shows the exact folder). Uninstall alone preserves data.
- Component installation: Claude Code (visible npm install) and Node.js LTS (visible `winget install OpenJS.NodeJS.LTS`, may ask for elevation).
- [Dependency navigation](07-usage-scheduling.md#navigation-after-completion) can switch tabs after quiet time. Set the delay to zero for suggestions only.
- Turbo is temporary per process: it ends when the start fails, the process exits or is stopped. Picking a mode changes one session only; the default for new sessions (Turbo included) is set in Settings › General or with *Make … the default* in the mode menu. Turbo needs a one-time risk waiver (`TurboRiskAccepted`); without it a Turbo default starts new sessions in Project.
- Project instructions: Session details shows CLAUDE.md, AGENTS.md and `.claude/rules` as detected, pending, confirmed loaded, excluded, not loaded or unknown. Confirmation needs Claude Code's `InstructionsLoaded` event (AGENTS.md: 2.1.346+). The app never adds or edits instructions.
- [Storage](05-storage-and-security.md) inventories protected and removable data. Only removable data counts toward the adaptive 2 GB budget. Cleanup targets 85%. Failed reservations cause history gaps while protected data stays intact.
- Performance: only a 20k-line diff budget (< 2 s) is measured automatically; UI frame times are not measured.
- [Official releases](RELEASE.md) require signing and verification. A self-signed certificate lacks public trust. Development builds can be unsigned.

## Outstanding verification

See [remaining checks by requirement](VERIFICATION.md#r2-verification-plan). Unattended operation is unproven pending the R2-50 journeys.
