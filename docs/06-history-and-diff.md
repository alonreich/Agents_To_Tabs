# 06 · File history, diff and restore

Source: `src/AgentsToTabs.Core/History/`, `src/AgentsToTabs.Core/Diff/`, attribution in `Coordinator.Runs.cs` · UI: `web/src/diffpage.ts`, Changes panel in `main.ts` · Tests: `InfraTests.DiffTests`

## Capture (`ChangeCapture.cs`)

One capture per owned project while any session runs in it.
- `Reconcile(reason)`: compares the folder against the last manifest (baseline hashes) and records net changes as "found by scan".
- `FileSystemWatcher` events are debounced; `StableRead(path, maxBytes)` waits for writes to settle and refuses files above `maxBytes` (capture uses `MaxCaptureFileBytes`); `StableHash` hashes a settled file in 80 KB chunks (PostToolUse after-hash, restore hash checks); a checkpoint refuses a file above `MaxCaptureFileBytes` and saves nothing; `Observe` records create/modify/delete/rename.
- Watcher overflow → `gap` record + reconcile.
- Storage limit (`Reserve`): observed saves, renames and rescans check it before storing content; when refused they store nothing and record a `gap` for the file (baseline scans just skip it).
- `IsExcluded`: `AppSettings.ExcludePatterns` (folder names anywhere, such as node_modules, bin, obj, .git, or project-relative path prefixes such as `src/generated`), binary extensions/content, secret files, files above `MaxCaptureFileBytes`, and `.agentstotabs-restore` temp files.

## Attribution

`Coordinator.Attribute` matches an observed change with recent `WriteEvidence` from PreToolUse/PostToolUse of the same project. Write intent (`FileReservation.Started`, set at PreToolUse) is kept apart from the outcome (`WriteEvidence` after a successful PostToolUse, with the after-hash). Kinds: `confirmed` (one session's successful tool wrote exactly this content, observed at or after its intent), `possible` (timing only, or several sessions wrote the same content), `external` (no session of the app was running in the project), `unknown` (scan, author unknown), `gap` (not recorded). `ConfirmRecent` upgrades only changes observed after the intent. Only `confirmed` changes enter prompt/session undo (`ForSet`). Changes with a stale owner generation are rejected (`OnChangeRecorded`).

## Restore locking

Restores (single change, prompt set, checkpoint) go through `Coordinator.Restore.cs`: they refuse while a live session holds a write reservation on a target file and lock the files (`RestoreLocks`) so agent writes to them are denied until the restore ends.

## HistoryStore

`Insert`, `Get`, `ForMission` (limit `-1` = all), `ForProject`, `Page(mission|project, before, after, limit)` (stable id cursor; bridge `changes` returns `{ items, more }`, the Changes panel keeps loaded pages, pulls newer entries with `after` and older ones with `before`), `FileVersions` (Earlier/Later navigation), `DiffFor` (before/after text from blobs + `LineDiff`), `MarkReviewed`.
- `ResolveFileLink` strips quotes and brackets, reads `:line`, follows recorded renames (`OldPath`) to the current name, and reports `NewestInProject` so the chooser marks "latest" only when no later change exists in the project.
- `PreviewRestore(change, root, hunk?)`: computes the proposed file via `Merge3.Revert(before, after, current)`, so later unrelated edits are kept; conflicts block apply. Undoing a create means deletion.
- `ApplyRestore`: re-checks the current hash from the preview, stores a recovery blob, writes temp + `File.Replace` (`WriteAtomic`, BOM kept via `ProposedBytes`), records the restore itself as a change (so it can be undone). The UI also blocks restore if ownership changed.
- Multi-file restores (`ApplyJournaled`, used by restore sets and checkpoints) first store protected original and proposed bytes per file and write a `restore` journal row (`RestoreJournal`, steps with hashes); each finished file is journaled. `ReconcileRestores` at startup: all files restored → `done`; none → `aborted`; mixed or changed elsewhere → `review`, a `review` hold on the project's sessions and a notice with **Finish restore** / **Undo the partial restore** (`ResolveInterruptedRestore`, bridge `restore.recover`). Files changed by someone else are never overwritten. A file that cannot be written (locked) keeps the journal in `review` and returns an error so the choice can be retried; `ClearReviewHold` refuses while a restore or transfer review is open. Checkpoint preview/apply refuse when the project folder was replaced (`VerifyProjectIdentity`). A restore that recreated a missing file is undoable like a creation (`IsCreation`). Protected copies are released when the journal ends. `FailRestoreAfter` injects crashes in tests.

## Diff (`LineDiff.cs`, `Merge3.cs`)

Myers O(ND) with compact per-d snapshots; `MaxEditDistance` 4000 and `MaxLines` 200k, beyond which a whole-block diff with a `Reason` is returned. Intraline emphasis for replaced lines. `ToHunks(context)` groups changes (context 0 = one hunk per changed run, used for "Revert this block"). `Merge3.Merge` is diff3 with explicit conflicts; `Revert` is the inverse patch.

## Diff windows

A conversation file link resolves against recorded changes. `Bridge.ResolveFileLink` reports missing or ambiguous matches, offers a version choice or opens one change with `exact=0`. That flag labels an inferred version. The same `DiffWindow` and undo controls apply as for a change opened directly.

Opening a link writes nothing. Undo requires preview and explicit approval. The [bridge](BRIDGE.md#window-scope) checks the change account and uses the bound mission and view for control checks. A mirror cannot apply changes. Without a bound view, a run with leased views requires opening the session tab. The Coordinator rechecks the reviewed hash and [restore locks](#restore-locking).

- Diff window page (`diff.html?change=&mission=&line=&exact=&live=`).
- `live=1` is the Live changes window (F12, Ctrl+Shift+I or the tab's Live changes button; F12 again closes it): a list of the session's changes that grows as `change` messages arrive and follows the newest unless the user picks one: unified/side-by-side, Earlier/Later, session file list, mark reviewed, revert block / undo change with preview.

Live changes pauses following when an undo preview is requested. The approval uses the reviewed change ID and file hash. Large previews show 400 changed lines at a time with Show more. Switching layouts keeps selected lines for the same version. Narrow windows have a collapsible file list and a More menu. Live changes opens the newest edit and offers Retry when history cannot load. Undo checkboxes name the operation and line number.

## Retention (`Retention.cs`)

Per-change expiry (`RetentionHours`, default 168 = 7 days), storage budget (`StorageBudgetBytes`, default 2 GB, counted over removable data only: `Inventory()` marks each category `Protected` or removable, `UsedBytes` / `ProtectedBytes`) with adaptive shrinking under low disk space (`LowSpaceReserveBytes`), eviction of oldest disposable data to 85 % of the limit, blob GC that keeps manifest-referenced and protected blobs. Runs every 15 minutes and from Settings › Storage › Clean up now; also removes diagnostics logs older than the retention time; returns a `CleanupReport`. Settings › Storage shows each category as kept or removable and explains when kept data alone exceeds the budget.

## Restore sets (undo a prompt)

`HistoryStore.ForSet(missionId, promptId?)` returns confirmed, non-gap changes of one prompt (or the whole session). `PreviewRestoreSet` reduces them to one net change per file (first *before* → last *after*) and previews each with the same three-way revert; files created and deleted inside the set are skipped, renames are refused. Bridge `restoreSets` / `restoreSet.preview` / `restoreSet.apply`: apply refuses unless every file can be applied and still has the previewed hash, then restores file by file (each one recorded and undoable). Changes are grouped by `ChangeRecord.PromptId` = Claude's `prompt_id`, or the queue item id when the CLI gives none; `QueueItem.HookPromptId` links back to the prompt text. UI: Changes panel › *Undo prompt…* (`openRestoreSet`).

Tests: `R2HistoryTests` (attribution, rename links, cursor paging over 2,501 rows, line selection, BOM, checkpoints, crash-safe restore, inventory) and `AuditRemainingTests.F38_*`.
