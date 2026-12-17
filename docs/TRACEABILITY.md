# Traceability checklist

Find [test files](VERIFICATION.md#test-files), [regressions](VERIFICATION.md#regression-coverage-and-pending-checks) and the [R2 plan](VERIFICATION.md#r2-verification-plan). Use the [verification legend](CAPABILITIES.md#verification-scope). The [offline suite](../tests/README.md) runs tests from `test/AgentsToTabs.Tests`, `test/ui` and `tests`. The four live CLI tests require separate approval.

## Decisions

| ID | Status | Where / note |
|---|---|---|
| Q01 / Q03 | I | ACL-hardened data, `CurrentUserOnly` pipes, per-SID mutex. Second-user test pending. |
| Q02 | V / I | `ControlLease` (tests: mirror, take control, replay, expiry). UI *Take control* implemented; the host refuses mutations from mirrors and stale views (`Coordinator.Access.cs`). |
| Q04 | V | `ClaudeLocator` + live test against npm Claude Code 2.1.346. |
| Q05 | V | Tabs with left-truncated folder suffix (`TabLabels` tests), 16 px italic title; UI render checked. |
| Q06 | V | `TitleDeriver` tests; inline rename (Enter/Escape). |
| Q07 | V / I | Same-folder missions (coordinator tests); peer panel implemented. |
| Q08 | I | Digest-based peer updates via UserPromptSubmit `additionalContext`; cards. |
| Q09 | V / I | “Put in my message box” or “Send to tab N” prepares a review draft. `DeliverCard` focuses or reopens the controller without sending to Claude. See R2-32. |
| Q10 | V / I | Queue while busy (tests); dispatch on hook-evidenced readiness implemented. |
| Q11 / Q12 | I | First-writer file reservations in PreToolUse; conflict hold. |
| Q13 | V / I | Diff/merge tests; capture via watcher + manifest reconcile implemented. |
| Q14 | V / I | Evaluator and recorded stream tests. Signed-in [usage](07-usage-scheduling.md) pending. |
| Q15, Q17, Q18 | V | Usage tests (95 %/2 h, stale holds, reset clears own hold, one Continue per window, auto-resume flag). |
| Q15A, Q16 | V | One `TASK-IN-PROGRESS.md` with per-mission markers; checkpoint preserves other sections and user text. |
| Q15B | V | Transfer test: received missions paused unless chosen; old copy never restarted. |
| Q19 | V | Scheduler tests: priority, FIFO, anti-starvation, one start per project, stagger. |
| Q20, Q22 | V / I | 3-way merge tests; Notepad++ exchange file with echo suppression and late-save recovery implemented. |
| Q21, Q23, Q51 | I | [Composer](09-drafts-editor.md) grows upward. Enter sends by default (`CtrlEnterToSend=false`). Settings › Appearance can require Ctrl+Enter. Shift+Enter adds a line, Ctrl+S saves, F6 moves focus. Keep the view open and retry an unsaved draft. |
| Q24 | I | Stop & Edit: interrupt, correction draft, backlog held. |
| Q25 | V / I | File, block and multi-file (per prompt / whole session) restore with preview, hash recheck and all-or-nothing preflight (`RestoreSetTests`). |
| Q26, Q27 | V / I | Exclusions, sensitive paths, seven-day expiry and adaptive 2 GB budget. `RetentionTests` and `R2_39_*` cover storage rules. Eight-day workload pending. |
| Q28, Q29 | I | Changes panel, separate diff windows, Earlier/Later, session file list. |
| Q30 | I | Smart close (background / stop), finder (Ctrl+T, middle-click), Ctrl+Shift+T. |
| Q31 | I | [External discovery](03-terminal-and-launch.md#external-sessions-externalsessionscs) with account-UUID and activity checks for direct resume; MSI; API accounts. |
| Q32 | V / I | Snapshot privacy test; per-account renderer profiles. |
| Q33, Q34 | V | `SessionGalleryTests.TwoAccountsWorkInTheSameFolderWithSeparateProjects` and `SharedFolderHandoverSectionsDoNotCollideAndTransferIntoAnOwnCopyIsRefused` cover [record isolation](08-handover-ownership.md). Selective transfer has separate coordinator tests. |
| Q35 | V / I | Both checkboxes honored in code; return path tested for the default combination. |
| Q36 | V | Cycle refusal and release on completion tests; suggestions shown. |
| Q37 | P | Permanent Mark Complete; automatic completion verification not implemented. |
| Q38 | V / I | Folder/network/MCP grants enforced by policy (tests); per-project access dialog (More › Project access). |
| UI review | V / I | Offline Edge checks cover access, manual merges, restore, settings, focus, shortcuts, themes and account usage. HeadlessTests covers account windows. R2Tests checks duplicate grants. |
| Usage 19–20 | V / I | HeadlessTests covers cached windows, identity changes, refresh without a user message and precise percentages. Edge checks cover refresh, errors and sign-in recovery for both account types. |
| Q39, Q42, Q43 | V | Policy tests: quiet deny with short agent message, direction heuristics, Turbo bell notices. |
| Q40, Q41 | I | Turbo = `bypassPermissions`, session-only (reset on process exit); default setting. |
| Q44, Q45 | V | Git compound commands allowed without extra notifications. |
| Q46 | I | Native CLAUDE.md/AGENTS.md loading; InstructionsLoaded evidence shown in mission details. |
| Q47, Q48 | I | Close-to-tray, Exit, HKCU Run startup with Never veto. Pick-up after a Windows restart, update or power loss: Run entry kept while running, removed to the Start-with-Windows choice on a user exit; `SessionEnding` → `PrepareForSystemShutdown` (tests: `ResumeTests`). |
| Q49 | P | Detection of Windows/WebView2/Node/npm/Git/Notepad++/Claude. With consent, visible winget installation of Node.js LTS and npm installation of Claude Code. Clean VM check pending. |
| Q50 | V / I | Settings › Storage (Danger zone): selective removal (`DataRemovalTests`); full removal after Exit (native confirmation names the folder), only for a recognized app folder. |
| Q52 | I | [Navigation](07-usage-scheduling.md#navigation-after-completion) waits for release and quiet time. Zero suggests only. Focus and busy guards defer switching. See R2-45. |
| Q53 | V | This document, capability report and threat model. |

## Acceptance scenarios

| IDs | Status |
|---|---|
| A02, A31 | Lease logic V; multi-view UI I |
| A03, A32 | I (labels/titles V) |
| A05, A33 | Queue states V; crash-around-delivery recovery V (restart test); UI I |
| A08, A39 | Merge V; Notepad++ round-trip I |
| A11, A46 | V (dependency tests) |
| A12, A36, A37, A13 | Policy V; live tool runs I |
| A15, A16, A40 | Diff/revert V; watcher/restore I |
| A17, A41 | I |
| A18, A19, A20, A42 | V (evaluator and coordinator usage tests) |
| A21 | Scheduler V |
| A22, A44, A45 | Transfer/cancel/reclaim V; crash between publish and commit I (`ReconcileTransfers`) |
| A23, A43 | Handover publish/hash V; exhaustion block V |
| A26 | MSI build + administrative extract V; install/upgrade/uninstall on a clean machine pending |
| A28, A48 | Locator + capability matrix V (live) |
| A01, A04, A06, A07, A09, A10, A14, A24, A25, A27, A29, A30, A34, A35, A38, A47 | I — require interactive or multi-user runs |
