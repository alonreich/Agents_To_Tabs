# 09 · Drafts, editor and Notepad++

Source: `src/AgentsToTabs.Core/Coordinator/Coordinator.Drafts.cs`, `web/src/editor.ts` · Tests: `DiffTests` (merge), `CoordinatorTests`

## Model

`Draft` per mission: `Kind` = `main` | `correction` (Stop & Edit; becomes `recovered` on Cancel correction) | `incoming-card` | `recovered` (late external save to an already-sent draft). Text is encrypted; every revision is stored in `draft_revs` with `deliberate` (Ctrl+S) or checkpoint flag and an expiry.

## Saving

- The editor checkpoints ~0.9 s after typing (`saveDraft`, `deliberate=false`) and on Ctrl+S (`deliberate=true`). Saving never sends.
- The editor queues saves through `saveChain`, snapshots the draft ID and text, refreshes the chip list after saving and offers **Retry** on failure. Text typed during a send moves to the new draft. Switching drafts or closing a tab waits for the current text to be stored. New edits during a save keep the editor open. The host waits up to three seconds for explicit confirmation before switching accounts or exiting (see 11).
- `SaveDraftText(draftId, text, baseRevision, …)`: if the base revision is stale (an external merge landed), it 3-way merges (`Merge3`) instead of overwriting; overlaps set `ExternalState = conflict`. Returns the updated `DraftView` as `OpResult.Data`.
- Mirrors cannot save (lease check).
- On send, `FreezeDraftAfterSend` freezes the submitted revision and allocates a fresh main draft.

## Notepad++ (optional)

`OpenInNotepadPlusPlus` writes the draft to `exchange\<account>\<draft>.md` and opens it in Notepad++ (`FindNotepadPlusPlus` or `AppSettings.NotepadPlusPlusPath`). A watcher (`ExternalWatch`) handles saves: echoes of our own writes are ignored, independent edits merge, overlaps become a conflict resolved in the UI dialog, and a save to an already-sent draft becomes one *recovered* draft per distinct content (repeated notifications of the same save are ignored via `LastWrittenHash`; never mutates the queued message). Sent drafts are not listed by `GetDrafts` and refuse `SaveDraftText`; `Submit` with a sent draft id returns the original receipt only for the same text and ordered attachment IDs, otherwise it refuses. Ctrl+S in the app writes back to the exchange file only if it is unchanged on disk.
- The exact shared base text is stored encrypted per draft (`Draft.ProtectedExternalBase`, with `ExternalBaseHash`) and advances only after a verified write or an accepted external save; merges use it as the base (the old revision search is only a fallback for drafts from before this change).
- `WriteExchange(watch, text, expectedDiskHash)` stages an exclusive temp file, refuses links, compares the disk hash at the last moment and throws if Notepad++ saved in between (the draft becomes `pending` and the external text is merged first). Startup (`ReattachExchanges`) merges edits made while the app was closed.
- Conflicts: `DraftConflictParts` (bridge `draftConflict`) returns both versions, whether a base exists, the merged text with markers and one part per conflict. The dialog shows Workspace and Notepad++ side by side, one choice per part (Workspace / Notepad++ / Both) with a live, editable result, and Keep workspace / Keep Notepad++ / Keep result. A later Notepad++ save during review shows "Compare again" without dropping typed text. `ResolveDraftConflict` stores both originals in the draft history and refuses text with conflict markers; `Submit` and `EditQueued` refuse them too (and blank edits). If Notepad++ saved again after the conflict was shown (disk hash ≠ `ExternalBaseHash`), it writes nothing, merges the newer save into a new conflict and answers `reviewAgain`.

## Editor UI (`editor.ts`)

The CodeMirror 6 composer grows with the message. Ctrl+Shift+E expands or collapses it. Each draft has a separate editing history and image list for the current view; finished images survive an account switch (`keptImages`). The attachment button accepts up to eight images of 5 MB each. Open a thumbnail to inspect it. Sending waits for pending images and stops if one fails. Ctrl+S saves with feedback. Draft history shows complete revisions before restoring them. F6 switches to the conversation. Enter sends or queues by default, Shift+Enter inserts a line and Ctrl+Enter always sends. Settings › Look and typing › Message box › Send message with › Ctrl+Enter makes Enter insert a line. The focused composer shows the current shortcuts and the queue reason when available. Its accessible name is *Message Claude*. Spellcheck, autocorrect and sentence capitals are on, and `replaceText` (editor.ts) applies Windows spelling corrections and text suggestions that arrive as `beforeinput` with a target range (`insertReplacementText`, or `insertText` over existing text) as one editor change.

Claude Code's predicted next prompt (`prompt_suggestion`, enabled by `promptSuggestions` in `initialize`) appears as dimmed ghost text with a *Tab* key hint while the message box is empty (`setSuggestion`, a CodeMirror `StateField` with a widget decoration; the placeholder is hidden meanwhile and the content gets an `aria-description`). Tab or Right arrow inserts it (`acceptGhost`) so Enter sends it; typing, a new reply or a sent message clears it. Mirrors never show it.

Up arrow in an empty message box recalls the prompts already sent in this session, newest first (`recallStep`; the list is the conversation's user messages from `ChatView.userPrompts()` plus texts sent from this view, with repeats kept only at their latest position). Up/Down keep stepping while the recalled text is unchanged, Down past the newest empties the box again. Text you typed is never replaced, an edited recalled prompt stays put, and an open completion list keeps the arrow keys. Images are not recalled.
