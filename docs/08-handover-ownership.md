# 08 · Accounts, ownership, handover and transfer

Source: `src/AgentsToTabs.Core/Handover/HandoverDocument.cs`, `Coordinator.Ownership.cs`, accounts in `Coordinator.Workspace.cs` · UI: `openHandover`, `openTransfer`, `openAddAccount` in `web/src/dialogs.ts` · Tests: `HandoverTests`, `CoordinatorTests`

## Accounts

`AccountKind`: `ExistingLogin` (the user's regular `~/.claude` login, used read-only; at most one), `Subscription` (isolated `CLAUDE_CONFIG_DIR` profile, user signs in inside its first tab), `ApiKey` (DPAPI-protected key, billed per use). Aliases are unique. Verification compares the resolved identity; two profiles resolving to the same principal, or an identity change, raise a `billing` hold until confirmed. `Account.Email` is read from the profile's `.claude.json` (`oauthAccount.emailAddress`) on verification and re-read every 20 s in `Tick` (`RefreshEmailsLocked`), so a sign-in done inside a tab shows up without restarting; it is shown in full (local only, never sent anywhere). New accounts get the first unused palette color. Each account has its own workspace (tabs, closed stack, tab numbers) and its own WebView2 profile; `Snapshot` shows other accounts only as counts.

## Ownership

Each project has one `OwnerAccountId` and an `OwnerGeneration`. `ClaimProject` refuses folders owned by another account (and overlapping parent/child folders). Every runtime check (PreToolUse, change recording, restore) compares the generation.

## TASK-IN-PROGRESS.md

Exactly one file in the project root. Each mission section is wrapped in `<!-- agentstotabs:mission M03 begin/end -->` markers (`StableId` = `M` + tab number). Content outside markers is user content and is preserved. Built deterministically from local state (queue items, changes, Git branch/commit); no AI call.
- **Checkpoint** (`PrepareHandover` → `PublishHandover`): owner keeps ownership; replaces only the selected sections.
- Section content (`BuildHandoverMission`): full first prompt (4000 chars) and later prompts, queued text (1500 each), finished/uncertain/remaining steps, files changed by the session, files changed outside it to preserve, verification commands seen in `posttool` events, and the owner's notes (`Mission.Notes`: expected outcome, completion criteria, decisions, next steps; `SetHandoverNotes`, dialog *Fill in what's missing…*). Missing facts are written as unknown. `ContinuationPrompt(missionIds)` names exactly the selected missions.
- **Transfer edition** (`BuildTransferEdition`): contains only the selected missions; blocked until user-authored content is marked reviewed; secrets flagged.
- `HandoverPublisher.Publish(root, text, expectedHash, backupDir)`: refuses if the file changed since preview, writes a staging sibling, `File.Replace`, verifies, backs up privately.
- Approval is bound to the preview hash (`plan.Hash`).

## Transfer (`PrepareTransfer` → `CommitTransfer`)

1. Prepare: holds every source mission in the project (`transfer`), builds the preview, reports left-behind missions and cross-selection dependencies. Blocked with no selection, exhausted source, same identity or unknown destination.
2. Commit: rechecks preview hash, owner generation, file hash, exhaustion and quiet runs; journals; stops source processes (all must stop or nothing changes); publishes; increments `OwnerGeneration` exactly once; selected missions become `Transferred` (or `HandedOver` for an outside AI) and receive a successor mission on the destination with an approved continuation prompt queued; unselected missions get an `ownership` hold. Each received mission gets a tab (not activated) so the auto-start path in `Tick` can launch it when nothing holds it. After all successors exist, `Dependencies.Remap` rebuilds their waits: a blocker that was also selected maps to its successor; any other blocker becomes an anonymous `left-behind` wait (no title or id of the private mission) that keeps a `dependency` hold until the owner removes it. `Reclaim` checks `TransferRecord.CommittedGeneration`, lets only the source account return a still-current transfer, and always clears grants.
3. Checkboxes: *resume selected* (default on, otherwise `manual-pause`) and *resume remaining on return* (default off).
4. `CancelTransfer` releases the `transfer` holds.
5. `Reclaim(projectId, toAccount)`: stops other writers, restores ownership, keeps old transferred copies held (never runs two copies), and applies the return checkbox.
6. `ReconcileTransfers` (startup): a transfer published but not committed holds both sides for review.
