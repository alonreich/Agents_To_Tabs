# 09 · Drafts, editor and Notepad++

Source: `src/AgentsToTabs.Core/Coordinator/Coordinator.Drafts.cs`, `web/src/editor.ts` · Tests: `DiffTests` (merge), `CoordinatorTests`

## Model

`Draft` per mission: `Kind` = `main` | `correction` (Stop & Edit; becomes `recovered` on Cancel correction) | `incoming-card` | `recovered` (late external save to an already-sent draft). Text is encrypted; every revision is stored in `draft_revs` with `deliberate` (Ctrl+S) or checkpoint flag and an expiry.

## Saving

- The editor checkpoints ~0.9 s after typing (`saveDraft`, `deliberate=false`) and on Ctrl+S (`deliberate=true`). Saving never sends.
- The editor queues saves per draft (`saveChain`), ignores responses older than the last applied one, shows "Not saved" with **Retry** on failure, and moves text typed during a send into the new draft. Each save captures the draft id and text when it is requested, so switching draft chips saves the outgoing draft (and the chip list is refreshed with the saved revision). Closing a tab saves its draft first and stays open if that fails. On exit the host sends `flushDrafts` and waits up to 3 s for `drafts.flushed`; `ok: false` (a save failed) keeps the text for retry (see 11).
- `SaveDraftText(draftId, text, baseRevision, …)`: if the base revision is stale (an external merge landed), it 3-way merges (`Merge3`) instead of overwriting; overlaps set `ExternalState = conflict`. Returns the updated `DraftView` as `OpResult.Data`.
- Mirrors cannot save (lease check).
- On send, `FreezeDraftAfterSend` freezes the submitted revision and allocates a fresh main draft.

## Notepad++ (optional)

`OpenInNotepadPlusPlus` writes the draft to `exchange\<account>\<draft>.md` and opens it in Notepad++ (`FindNotepadPlusPlus` or `AppSettings.NotepadPlusPlusPath`). A watcher (`ExternalWatch`) handles saves: echoes of our own writes are ignored, independent edits merge, overlaps become a conflict resolved in the UI dialog, and a save to an already-sent draft becomes one *recovered* draft per distinct content (repeated notifications of the same save are ignored via `LastWrittenHash`; never mutates the queued message). Sent drafts are not listed by `GetDrafts` and refuse `SaveDraftText`; `Submit` with a sent draft id returns the original receipt only for the same text, otherwise it refuses. Ctrl+S in the app writes back to the exchange file only if it is unchanged on disk.
- The exact shared base text is stored encrypted per draft (`Draft.ProtectedExternalBase`, with `ExternalBaseHash`) and advances only after a verified write or an accepted external save; merges use it as the base (the old revision search is only a fallback for drafts from before this change).
- `WriteExchange(watch, text, expectedDiskHash)` stages an exclusive temp file, refuses links, compares the disk hash at the last moment and throws if Notepad++ saved in between (the draft becomes `pending` and the external text is merged first). Startup (`ReattachExchanges`) merges edits made while the app was closed.
- Conflicts: `DraftConflictParts` (bridge `draftConflict`) returns both versions, whether a base exists, the merged text with markers and one part per conflict. The dialog shows Workspace and Notepad++ side by side, one choice per part (Workspace / Notepad++ / Both) with a live, editable result, and Keep workspace / Keep Notepad++ / Keep result. A later Notepad++ save during review shows "Compare again" without dropping typed text. `ResolveDraftConflict` stores both originals in the draft history and refuses text with conflict markers; `Submit` and `EditQueued` refuse them too (and blank edits). If Notepad++ saved again after the conflict was shown (disk hash ≠ `ExternalBaseHash`), it writes nothing, merges the newer save into a new conflict and answers `reviewAgain`.

## Editor UI (`editor.ts`)

CodeMirror 6 composer (markdown, history, search; no line numbers, no Tab trap) in one rounded box below the terminal. It starts at one line and grows upward as the text wraps or gets new lines, up to min(40vh, 360 px), then scrolls; there is no editor splitter. Keys: **Enter** send/queue (also Ctrl+Enter; key repeat ignored, IME composition never sends), **Shift+Enter** new line, **Ctrl+S** save, **F6** to terminal. Inside the box: a status that appears only for problems (not saved, Notepad++ conflict, recovered), the **⋯** menu (Save draft, Open in Notepad++, Draft history, Discard draft) and the Send/Queue button (disabled while empty), whose label and enabled state come from `canSend()` in `main.ts`. Draft chips (main/correction/recovered) show above the box only when there are several drafts.
