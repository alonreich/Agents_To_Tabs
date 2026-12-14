# 06 · File history, diff and restore

Source: `src/AgentsToTabs.Core/History/`, `src/AgentsToTabs.Core/Diff/`, attribution in `Coordinator.Runs.cs` · UI: `web/src/diffpage.ts`, Changes panel in `main.ts` · Tests: `InfraTests.DiffTests`

## Capture (`ChangeCapture.cs`)

One capture per owned project while any session runs in it.
- `Reconcile(reason)`: compares the folder against the last manifest (baseline hashes) and records net changes as "found by scan".
- `FileSystemWatcher` events are debounced; `StableRead` waits for writes to settle; `Observe` records create/modify/delete/rename.
- Watcher overflow → `gap` record + reconcile.
- `IsExcluded`: `AppSettings.ExcludePatterns` (node_modules, bin, obj, .git, …), binary extensions/content, secret files, files above `MaxCaptureFileBytes`, and `.agentstotabs-restore` temp files.

## Attribution

`Coordinator.Attribute` matches an observed change with recent `WriteEvidence` from PreToolUse/PostToolUse of the same project: `confirmed` (the session's tool wrote this path), `possible` (changed while a session was active, no matching evidence), `unknown` (scan). Changes with a stale owner generation are rejected (`OnChangeRecorded`).

## HistoryStore

`Insert`, `Get`, `ForMission`, `ForProject`, `FileVersions` (Earlier/Later navigation), `DiffFor` (before/after text from blobs + `LineDiff`), `MarkReviewed`.
- `PreviewRestore(change, root, hunk?)`: computes the proposed file via `Merge3.Revert(before, after, current)`, so later unrelated edits are kept; conflicts block apply. Undoing a create means deletion.
- `ApplyRestore`: re-checks the current hash from the preview, stores a recovery blob, writes temp + `File.Replace`, records the restore itself as a change (so it can be undone). The UI also blocks restore if ownership changed.

## Diff (`LineDiff.cs`, `Merge3.cs`)

Myers O(ND) with compact per-d snapshots; `MaxEditDistance` 4000 and `MaxLines` 200k, beyond which a whole-block diff with a `Reason` is returned. Intraline emphasis for replaced lines. `ToHunks(context)` groups changes (context 0 = one hunk per changed run, used for "Revert this block"). `Merge3.Merge` is diff3 with explicit conflicts; `Revert` is the inverse patch.

## Retention (`Retention.cs`)

Per-change expiry (`RetentionHours`, default 168 = 7 days), storage budget (`StorageBudgetBytes`, default 2 GB) with adaptive shrinking under low disk space (`LowSpaceReserveBytes`), eviction of oldest disposable data to 85 % of the limit, blob GC that keeps manifest-referenced and protected blobs. Runs every 15 minutes and from Settings › History › Clean up now; returns a `CleanupReport`.

## Restore sets (undo a prompt)

`HistoryStore.ForSet(missionId, promptId?)` returns confirmed, non-gap changes of one prompt (or the whole session). `PreviewRestoreSet` reduces them to one net change per file (first *before* → last *after*) and previews each with the same three-way revert; files created and deleted inside the set are skipped, renames are refused. Bridge `restoreSets` / `restoreSet.preview` / `restoreSet.apply`: apply refuses unless every file can be applied and still has the previewed hash, then restores file by file (each one recorded and undoable). Changes are grouped by `ChangeRecord.PromptId` = Claude's `prompt_id`, or the queue item id when the CLI gives none; `QueueItem.HookPromptId` links back to the prompt text. UI: Changes panel › *Undo prompt…* (`openRestoreSet`).

Retention has no automated tests yet.
