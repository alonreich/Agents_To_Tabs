# 10 · Web UI

Source: `web/src/` → bundled by `web/build.mjs` (esbuild, IIFE) into `src/AgentsToTabs.App/wwwroot/` (generated; don't edit). Served from virtual host `https://agentstotabs.app`. No framework; DOM via `h()` helpers.

## Modules

| File | Role |
|---|---|
| `bridge.ts` | [Requests, events, permissions and draft flush](BRIDGE.md) |
| `dom.ts` | `h()`, `put()` (append skipping falsy), `clear`, time/byte formatting, `debounce`. All text via `textContent`. |
| `main.ts` | [Shell](#shell) |
| `chat.ts` | [Conversation](#conversation) |
| `editor.ts` | `PromptEditor` (see [09](09-drafts-editor.md)) and the shared `modal()` helper. Images: paste (Ctrl+V), drop or 📎 → `attach.add` → thumbnails above the box; `submit` carries their ids (`attachments`); an image-only message is sent as "Here is an image.". `insert`/`quote`/`selectAll` serve the copy menu. |
| `copy.ts` | [Clipboard](#clipboard) |
| `dialogs.ts` | [Dialogs and setup](#dialogs-and-setup) |
| `diffpage.ts` | [Diff windows](06-history-and-diff.md#diff-windows) |
| `styles.css` | Theme variables (dark slate, light "regular", high contrast), reduced motion, all components. |

## Shell

- App shell: header (account select, usage bars, other accounts, bell, settings), tabs, banners, per-tab panes (title row, holds, conversation, queue, cards, editor, changes side panel), notices drawer, keyboard shortcuts, heartbeat.

## Conversation

- `ChatView`: the app-rendered conversation (no terminal).
- Loads the transcript (`history`), replays the run's JSON lines (`snapshot`, then `out` by sequence, `since` on gaps; UTF-8 split safe), and renders user bubbles, assistant Markdown (built from DOM nodes, never `innerHTML`), thinking, tool cards with their results and edit diffs, todo lists, dividers (restart, summarized, not kept) and a working indicator.
- Tool cards (`details.tool`) open by default and show the command, files and result as they arrive; the small *▾ Collapse all* / *▸ Expand all* button at the top right of the conversation (`.chat-tools-toggle`, hidden without tool cards) closes or opens all of them and is remembered in `localStorage` (`att.toolsOpen`).
- Images inside a tool result (base64 png/jpeg/gif/webp) become thumbnails in a gallery (`.shots`) in the order they arrived; consecutive image tools share one gallery. Each has a one-line caption from `shotCaption` (*Read · file*, *Snapshot · name* for screenshot/capture tools). A click opens the image in a `modal` (`.shot-view`) while the conversation keeps updating; a tool card whose result is only images is hidden.
- The view follows new output while the reader is at the bottom. Scrolling up stops following and adds `.chat.away`, which shows one centered ↓ button with keyboard focus. The button or Ctrl+End in the conversation jumps to the end and resumes following.
- A `prompt_suggestion` line (Claude Code's predicted next prompt) is passed to the composer as ghost text; see [the editor](09-drafts-editor.md).
- With Amber workspace enabled, text areas use amber text `rgb(255,190,27)` on `rgb(35,35,35)` in dark and light themes: the conversation column (`.pane-body > .left`, including the composer) and the diff view (`.diff`) redefine the theme variables locally. High contrast keeps its own colors.
- Permission and question cards are enabled only when the host's `askId` matches and the view controls the session; answers go to `answer`. The hold's *Show* calls `ChatView.focusAsk()`, which focuses the open card's Allow/Answer button.
- The conversation list is `role=log` with `aria-live=off`; when a turn ends `onReply` announces "Claude replied: <first sentence>" once through the lasting status region. Messages use `content-visibility: auto`.
- File paths in code become links → `resolveFileLink`.
- Fenced code blocks render as clipboard cards (`.code.clip`: accent left border, tinted monospace block, optional language label, focusable `pre`). The overlay *Copy* button (`codeCopyButton` in `copy.ts`) copies the plain text and turns into a green *✓ Copied* for 2 s (`COPIED_MS`, `flashCopied`); message copy buttons show the same check.
- The [terminal fixture](03-terminal-and-launch.md) is separate from production chat.
- Tabs in a Git folder offer *Commit and share…* (`openShip` in `dialogs.ts`): changed files, a commit message (the session title), *Push* (on by default unless on main/master) and *Open a pull request* (needs a remote and `gh`); after a pull request the toast offers *Open pull request* for 30 s (`ship.openPullRequest`). A session in its own copy shows a `copy` badge and *Remove this copy…*, which closes and archives its tab after Git removes the folder. Commit refuses when the changed files differ from the reviewed list or another session in the folder is working. General › *Offer a separate copy for a second session* (`offerOwnCopy`).
- Message box assists (`assist.ts`): *Recipes ▾* (Ctrl+Shift+R) inserts saved messages without sending; the menu also saves the current message and opens *Manage recipes…* (`recipes`, `recipes.save`, `recipes.delete`; a deleted recipe shows *Undo · Ctrl+Z*, which saves it again). Learned sentences from `phrases` show as an inline gray ghost (`.cm-phrase-ghost`, `--muted` at full opacity like `.cm-ghost`, announced via the content's `aria-description`) after two typed words at the end of a line; Tab or → accepts, Esc hides it (`escOwnedByControl` lets Esc reach the editor while a ghost shows). The spelling and grammar check runs Harper (`harper.js`, `harper.wasm`, CPU only, offline) 450 ms after typing; marks are `.cm-issue-spell` (red wavy) / `.cm-issue-grammar` (blue dotted). A word still being typed (cursor at its end within 1.5 s of typing) is not marked. `organizedLints` gives each issue its rule; `codeLikeRanges` drops issues on backticks, paths, file names, URLs, flags, camelCase, snake_case, ALLCAPS and words with digits. Right-click on a mark (`issueMenuEntries` via `Composer.contextEntries` in `copy.ts`) or Ctrl+. shows the fixes, *Add to dictionary* (spelling), *Ignore here* (this message), *Ignore everywhere* and *Turn off this rule* (grammar); a plain click only moves the cursor. Tab never edits words: it accepts an open slash-command list (`acceptCompletion`), then a ghost or learned sentence, otherwise it moves focus. F8 / Shift+F8 jump between issues (`jumpIssue`), and the `.issue-badge` (*N issues*) menu offers next/previous and *Fix all spelling* (spelling issues with one suggestion, one undo step). Auto-correct (`autoCorrectInput`, `TYPOS`, which holds only non-words, so *wont*, *cant*, *whit*, *im* and *ive* are left alone) replaces a known typo when a space or punctuation follows, as its own history step (Ctrl+Z restores it) and announces it through the composer's polite `role=status` region, never inside backticks, code-like text or dictionary words. Dictionary, ignored signatures (`rule\u0001text`) and turned-off rules come from settings (`setSpelling` in `syncAssist`); file and folder names of the active session's project are added from `grammar.projectWords`. *Revise with AI* (`revise.ts`; sparkle button, right-click item, Ctrl+Shift+A, the issue menu) opens a dialog: *Corrected* block, up to 5 questions with 4 answers each, *Improved prompt*; each block has Copy and *Use this* (replaces the message as one undo step, never sends). Closing the dialog cancels a running revision. On an API-key account it first asks *Revise (billed)* / Cancel with *Don't ask again* (`REVISE_BILLED_OK` in `localStorage`). Harper messages show backticks as curly quotes (`plainMessage`); Settings › Spelling › *English variant* (`spellingDialect`) sets Harper's dialect in `syncLinter`. With the check on, the native `spellcheck` attribute is `false`; turning it off restores Windows spelling.

### Commands and questions

- The composer suggests Claude's slash commands (from `app_init`) when a line starts with `/`; `/model [name]` and `/login` are handled by the app (model picker, sign-in dialog) and never sent.
- Esc first closes an open Changes panel (when focus is in it or nowhere) and returns focus to *Changes*. Otherwise Esc stops a working Claude only when focus is in the message box, in the conversation or nowhere, no dialog, menu, drawer, suggestion list or Copy bar is open, and no dialog, menu, drawer or panel was closed in the last 800 ms (`ESC_STOP_GUARD_MS`, `overlayClosedAt`), so a double Esc that closes a dialog never stops Claude.
- Permission cards say Allowed/Denied; question cards say Answered/Skipped. The text box on a permission card is the reason sent with Deny (the CLI protocol carries a message only with deny): while it has text, Allow is disabled with a hint, Deny becomes the primary button and Enter denies.
- Tab More › Model… opens the model picker.
- App commands also offered: `/rename <name>`, `/resume`, `/config`, `/permissions`, `/accounts`, `/diff`.

### Tab attention and notes

- Tabs are separate folder-style tabs (own fill `--tab`, 1 px `--tab-edge` border, rounded top; the active tab is taller, merges with the pane and has a 4 px project-color top bar). Tabs show the session name over the folder, or over a state word (*Needs you*, *Working*, *Paused*, *Done*, `TAB_WORD`) when not idle; a tab that needs you is tinted, the header shows *N need(s) you* (`need-chip`, cycles through those tabs) and the UI sends `attention` (`needs` when the count grows, `clear` at zero) so the host flashes the taskbar.
- Each session can have a voice memo (`Mission.NoteMemoSeconds`, snapshot `memo {seconds, at}`): Settings › General › *Note button records* (`noteKind`, default `audio`; `text` brings back *+ Note*).
- In audio mode the title row shows *🎙 Memo* (records at once, `startMemo`; a red *● 0:05 · Save* chip with ✕ to throw it away, auto-save at 2 min, Esc saves it only when no field, list, menu or Copy bar owns Esc (`escOwnedByControl`), and never stops Claude), then *▶ Memo 0:24* (`playMemo`; *■ Stop* while playing) with a ▾ menu (play, record again, delete after a *Delete this memo?* confirm, write a text note); Ctrl+Shift+N starts/saves (`noteShortcut`); More shows *Record a memo* / *My memo ›* and *Write a text note…*.
- An idle tab's second line shows the text note, else *🎙 memo 0:24*, else the folder.
- Returning to a tab after 30 min (`trackReturn`, per-run `lastSeen`) shows a *Where you were* strip for 12 s (note, *Play my memo*, Claude's last line).
- *Show full details* (off by default, inverse of `simpleMode`). Off is the calm view: no account email in the header, no ☀/☾ button (Theme is in Settings › Look and typing), *Overview* only with two or more tabs, no *New session here* button (Ctrl+N and the tab menu stay), idle titled tabs show one line, the title row shows the folder name (full path in the tooltip) without the model, activity text, centered title or the *Changes* count, and a hold already shown above the conversation is not repeated under the message box. On adds all of these plus Live changes and the context %. Claude's replies are always shown in full. Tabs never show a number in either view; the waiting-message count stays in the tab's `aria-label`, tooltip and the queue. The title row has no mode button in either view: *Permission mode ›* is in More, and `/permissions` clicks an invisible `mode-cmd` target that opens the same choices at the More button.
- Restoring a removed session of another account switches accounts (`accounts.switch`) before `reopenMission`.
- Each session also has a one-line text note for the user (`Mission.UserNote`, ≤280 chars, newlines folded; request `note`): a dashed chip at the right of the title row, left of *Changes* (*+ Note* when empty), in text mode Ctrl+Shift+N or More › Add a note opens an inline editor (`openNoteEditor`; Enter saves, Esc cancels, blur saves; `renderTitle` skips the title row while it is open so state pushes do not wipe it); 🎤 calls `dictate` (Windows voice typing) and keeps the editor open on blur for 2 minutes; the note is in the tab tooltip, Sessions rows (`userNote`, also searchable) and the start screen.

### Panels and queues

- The changes panel (`.side.peek`) is opened by the *Changes (n)* title-row button. From 1000 px it is docked beside the conversation and resizable by its left edge (`splitter-v`), so it never covers the message box; below 1000 px (`body.narrow`) it is an overlay with a fixed width. Resizing the window keeps it open; Live changes becomes *◧ Live* (`.btn-word` / `.btn-short`).
- Queue rows show a state chip only when not plainly waiting; the head says *N messages waiting · sends when Claude finishes*. While messages wait, the wait reason shows only in the queue head: the title row hides it and `canSend().quiet` hides it under the message box (the Queue button name keeps it).
- The composer menu button reads *Draft ▾*.

### Header and usage

- The header has a *Sessions* text button instead of ⌕ and usage bars say *resets …*.
- Meters are a traffic light (`usageLight` in `dialogs.ts`, header and account meters): green below 70%, amber (`light-amber`, `--warn`) from 70%, red (`light-red`, `--bad`) above 85%; the percentage is always shown as text.
- Below 70% on both (`usageCalm`, fresh reading, no decision) the bars are replaced by a green *Usage OK* dot with both percentages.
- The reading time (`u-updated`) shows only when there is no reading or it is old (*⚠ usage from …*); the meters' tooltips always have it.
- See [account usage, refresh and sign-in warnings](UI-SETTINGS.md#accounts).
- While the usage banner is shown, the per-tab `usage*` hold chips are hidden (the banner explains them).
- Double-click a tab, F2 or More › Rename… renames the session (`rename`).
- The Changes panel starts hidden for new tabs (`View.ChangesOpen` default false).
- Edit/Write/MultiEdit cards show `+added −removed` (`lineDelta`, common prefix/suffix trimmed).
- *Overview* (Ctrl+Shift+O, `openOverview` in `main.ts`) is a modal grid with one card per tab: state, path, the last reply (`ChatView.latestReply`) or the open question, and a reply box that sends `submit` with the tab's `leaseGen`. Typed replies survive state refreshes and reopening (`overviewDrafts`); Esc, × or an outside click with typed replies asks *Discard your text?* (`modal` `dirty` + `onDiscard`); *Open* closes the grid without asking, keeps the replies and activates the tab. Busy cards use the same green spinner as tabs.
- The *N need you* chip, Ctrl+Space (only when a session needs you, so the editor keeps it otherwise) and the host command `nextNeeds` (Win+Alt+A, jump list) all call `nextNeeding()`.
- `paceText` turns `usage.fiveHourRunsOut` / `weeklyRunsOut` into a `⏱ 5h limit in ~40 min` chip (`data-fk=pace`); while it shows, the calm *Usage OK* label is replaced by the bars.
- A tab that was busy for at least 3 s and becomes idle gets `.just-done` (green glow, `✓ Done in N min`) for 6 s (`trackFinish`); Reduce motion turns off the glow animation.

## Clipboard

- App-wide copy and paste (WebView2 default menus are off): right-click menu (Cut/Copy/Paste/Select all in fields and the message box; Copy, Quote in message, Paste into message box, Copy this message, Copy code, Copy path, Copy whole conversation elsewhere), a Copy / Quote bar over selected text, Ctrl+Shift+C, per-message copy buttons.
- Clipboard goes through the host (`clipboard.write`, `clipboard.read`, `clipboard.readImage`).

## Dialogs and setup

`dialogs.ts` handles handover and transfer. Onboarding, risk waivers and account dialogs: [settings and accounts](UI-SETTINGS.md). In Sessions, **New session** opens the folder picker with the remembered mode and Normal priority and never shows a Turbo popup. Up and Down visit every filtered result. Opening a session blocks duplicate requests until the host replies. The tab strip also offers New session here beside the folder picker. Opening another account’s session asks before switching and keeps its allowance. Codex chats found in `~/.codex` (`provider: "Codex"`) show *In Codex*, have no *Open as a separate copy* (opening always continues a copy), and the delete dialog adds that the chat is also deleted from Codex (`data-fk=delete-codex`). Transfer moves work.

### Settings navigation

Sections, search, resets, folder exclusions and validation: [settings navigation](UI-SETTINGS.md#settings-navigation).

## Themes and accounts header

- Palette: slate surfaces from Free Video Studio, but flat: solid buttons (`--btn`, `--primary`, `--danger`, `--okbtn`), no gradients or glow, softened text (`--fg` dark `#d5dde7`, light `#1e293b`). Compact header (~38 px) and a Chrome-style tab strip (`--tabbar`; active tab = `--tab-active`, merges with the title row; separators between inactive tabs; a per-project color bar from `projColor()`).
- The conversation uses the app's own theme tokens, so it follows dark, light and high contrast with the rest of the app; the composer and the conversation use the full width while no side panel is open; when the Changes panel or the notifications drawer is open they narrow to one 880 px reading column. The UI sends `theme` to the host, which colors the native title bar (`WindowTheme.cs`) in a shade that differs from the app header (darker in dark, grey-blue in light, yellow border in high contrast); the header has a top border so the two stay apart.

### Sessions

- Sessions dialog (`openFinder`, Ctrl+T, Ctrl+K, header *Sessions*): a card gallery of the 10 newest sessions of every account on this PC, newest first; *Show more* (or scrolling down) adds 10 more. In Sessions, **+ New session** opens the folder picker with the remembered mode and Normal priority without a Turbo popup. Search follows.
- Each card: title, the account nickname (alias, email in the tooltip) with its color at the top right, the user's note or the last lines of the session in muted text (`finder.summary` → `Coordinator.SessionSummary`: last three lines of Claude's last reply, else the last prompt, read from the newest 256 KB of the transcript, cached per session and last activity), then folder, *Open in a tab* / *Outside the app* and time.
- No filter chips, account selector or removed-sessions list.
- Arrow keys move through the cards from the search box (Up/Down by row); right-click, the ContextMenu key or Shift+F10 opens the shared `openMenu`. Choose *Resume session* (*Go to tab* when open) or *Delete session* (`finder.remove`, also under More › Advanced); both ask first in `confirmSessionDelete` (Cancel is the default button). The toast offers *Undo · Ctrl+Z* for one minute (Ctrl+Z also works in the empty search box; with text there it undoes the typing first) (`SESSION_UNDO_MS`, `session.undoDelete`). See [deletion and recovery](02-coordinator.md#session-deletion).
- `openMenu` leaves `aria-expanded` alone on a `role=combobox` anchor.
- Opening another account’s session asks before switching (`finder.open`) and keeps its allowance. [Transfer](08-handover-ownership.md) moves work.

See [appearance](UI-SETTINGS.md#settings-navigation) and [account switching](UI-SETTINGS.md#accounts).

- Theme = Settings › Look and typing › Theme (`system` / `dark` / `light` / `contrast`) or the ☀/☾ header button (always shown; it switches to light when dark or high contrast is showing, else to dark, and saves an explicit theme. Select Match Windows in Look and typing to follow the system). Add new colors as CSS variables in all three theme blocks.

Project access offers temporary tool access and keeps unfinished entries during grant updates. Settings keeps removal controls together in search, with one host confirmation for selected categories. Failed storage, component and undo requests offer Retry. Manual merge edits pause automatic choices and require confirmation before replacement. Diff windows follow theme changes and block repeat restore submissions.

## Rendering model

Per-provider features follow `tabs[].caps` (`capsOf` in main.ts): without `sessionScopedAllow` the ask card has no *Allow for this session*, without `promptSuggestions` no suggested-message ghost, without `revise`/`images` the composer hides ✨ and 📎 (`PromptEditor.applyCaps`) and refuses them, without `turbo` the mode menu omits Turbo. Claude Code tabs have every capability, so they look as before.


The host pushes `{t:"state", data: Snapshot}`. `renderAll()` re-renders header, tabs, banners and the active pane's dynamic parts; conversations and editors are created once per view (`panes` map) and kept alive while hidden. Switching account disposes all panes; finished image attachments are kept per draft id in `keptImages` (editor.ts) and come back when that draft loads again (cleared on send and discard). Every account switch goes through `switchAccount` (main.ts, also `switchHook.run` for dialogs), which shows a *Switching to …* `role=status` veil and sets `aria-busy` on `#app` until the host answers. Adding an account while one is active never switches; the toast offers *Switch to …* (`switchHook.offer`).

See [BRIDGE](BRIDGE.md) for host messages, account scope and window permissions.

## Shortcuts

- Up/Down in an empty message box recall prompts sent in this session; Tab or → uses the suggestion; Ctrl+Z outside editable fields (or Alt+Z anywhere) undoes the last removal while its toast is shown: a session delete, a removed queued message or a discarded draft. Every undo toast reads *Undo · Ctrl+Z*.
- Enter sends or queues by default (`CtrlEnterToSend=false`). Settings › Look and typing › Message box › Send with Ctrl+Enter makes Enter insert a line. Ctrl+Enter always sends and Shift+Enter inserts a line. Ctrl+Shift+E expands or collapses the composer, Ctrl+S saves with feedback and F6 switches between composer and conversation.
- Ctrl+T/Ctrl+K Sessions, + opens the folder picker, Ctrl+N starts here or opens the folder picker without a tab, Ctrl+Plus/Minus/0 zooms or resets
- Ctrl+W smart close, Ctrl+Shift+T reopen, Ctrl+Tab / Ctrl+Shift+Tab / Ctrl+1…9 tabs, Enter/Space on a focused tab opens it, Ctrl+Shift+←/→ on a focused tab moves it
- Ctrl+Space next session that needs you (Win+Alt+A from any app), Ctrl+Shift+O Overview, Ctrl+Shift+R Recipes, Ctrl+. fixes for the marked word at the cursor, Tab/→ accept a learned sentence, Esc hides it.
- Esc closes the topmost dialog or menu (dialogs with typed text ask first; a field being typed in is saved first)
- Ctrl+Shift+S save a checkpoint, Ctrl+Shift+N start/save a memo or edit the text note according to the note setting
- The tab strip is one `role=tablist` (the + button sits outside it): only the active tab is in the Tab order, Left/Right/Home/End move between tabs, each tab's `aria-label` is its name and state (tabs show no number; Ctrl+1…9 still use the order), and its × is mouse-only (Ctrl+W closes). The active tab scrolls into view when it changes (`shownTab`), and `.tabs` hides vertical overflow. Tab and finder states use one vocabulary (Working, Needs you, Paused, Done, Ready, Stopped; `StateLabel`). Ctrl+Space lands on the waiting session's Allow button (`focusAsk`). More › Advanced › *Stop Claude process* asks first while the session is working or waiting (`stopProcessAsk`). Toasts for actions that did not happen use kind `warn` (in `LOUD_TOASTS`: role alert, 9 s).
- Menu shortcuts are a `key` on the menu entry: shown right-aligned and exposed as `aria-keyshortcuts`, never part of the label.
- right-click / ContextMenu / Shift+F10 on a tab opens the tab menu, middle-click closes a tab.
- The changes-panel splitter is `role=separator` and resize with the arrow keys (Shift = bigger steps). Menus return focus to their opener by `data-fk` even after a re-render.

## Working on the UI

Use the [UI build commands](12-build-test-install.md#commands). Visual check without the host: a harness HTML that defines a mock `window.chrome.webview` and loads `wwwroot/app.js` can be rendered with headless Edge (`msedge --headless=new --screenshot=…`).

## Dialogs, menus and wording rules

- `modal()` (`editor.ts`): `role=dialog`, `aria-modal`, Tab focus trap, focus returns to the opener on close (also via `dlg.remove()`); when a state push re-rendered the opener, focus goes to the new element with the same `data-fk`.
- Pass `dirty: () => boolean` when the dialog holds typed text: an outside click is then ignored and Esc/× asks "Discard your text?".
- Esc calls the dialog's `requestClose`.
- Action menus use `openMenu(anchor, entries)` from `dom.ts`, never a `<select>` (arrow keys on a closed select fire `change`).
- The title row's **More ▾** and a tab's right-click menu (`tabMenuItems`) hold New session here, Rename, Add/Edit my note, Model, Permission mode ›, Project access, Save checkpoint, Mark complete (or Reopen), three short second menus (*Order and waiting ›*: priority, wait for another session by name, auto-resume; *Hand over and share ›*: handover, transfer, reclaim; *Advanced ›*: session details, live changes window, rescan, pin, folder, process start/stop, Delete session) and Close tab.
- Complete is no longer a title-row button; the changes panel head has *Undo changes…* and × only.
- Title row: state label (plain text with a colored dot; while busy the dot of the label and of the tab is a larger green `#6CC28F` wheel that spins and slowly fades, still under reduced motion; `tabStatus()` gives the tab and the title row the same word, "Starting…" with the readiness sentence as its tooltip until Claude Code confirms the conversation), one split *Stop ▾* button while busy (`stopButton`: Stop, or *Stop and correct my message* = Stop & Edit), the project folder (opens it) and the model (opens the picker) on the left, the session name centered (`.tr-title`, grid from 1000 px), and the memo/note chip first on the right, left of *Changes*. Tabs show no number. Turbo shows as the red edge of the pane plus a red *Turbo* badge in the title row, and the tab's `aria-label` ends with ", Turbo".
- With no tabs, the start screen lists the eight newest sessions of the account with their notes (`fillRecent`, built once per account), a primary *New session* button (folder picker, also the tab strip's **+**) beside *Resume session* (Sessions); an interrupted tab offers *Restart Claude Code*, and one note tip (the note tip follows the note setting; the screen is rebuilt when it changes).
- Messages from other tabs (cards; *Message a session…* in *Also in this project*, dialog *Message another session*, *Send for review*, which sends once and refuses empty text) are never called notes; "note" means only the user's own note. They use normal text; the button says *Put in my message box* for this tab and *Send to <session name>* otherwise. The clipboard is written only when delivery fails. Everywhere in the UI and in host messages another session is named by its title (`Mission.DisplayName()`, *New session* when untitled), never by a tab number.
- Counts use `plural()` from `dom.ts`, never "(s)".
- The model picker is one radio group: one Tab stop, arrow keys, Home and End move between models.
- The permission-mode menu and Settings use one order (`PERMISSION_MODES`: Restricted, Project, Turbo). The menu shows the plain names Restricted / Project / Turbo with a one-line detail each; Settings calls the default *New sessions can* with plain choices (`MODE_CHOICES`). The first Turbo pick shows the Turbo risk waiver once (`turboWaiver` → `risk.accept`); the host refuses Turbo (`needsWaiver`) until it is accepted. Picking a mode changes only that session; *Make … the default* in the same menu (or Settings › General) sets the default for new sessions.

### Changes and notices

- A failed `changes` request shows an error line with *Retry* (`.changes-error`) instead of an empty list; loaded rows stay.
- Overview *Send* is disabled while its request runs, so a double click sends once.
- Changes panel: one row per file (`groupChanges`, case-insensitive path; gaps stay single rows) with the newest time (clock time today, else the date), *N edits* and summed `+added −removed`; clicking opens the newest edit, ▸ (`c-toggle`, per-view `expandedFiles`) lists each edit (`c-sub`).
- The narrow *Changes (n)* button counts files; *n+* when older changes are not loaded yet (`changesCountText`).
- Dropping a dragged tab on another tab puts it on the far side of that tab in the drag direction (`dropOrder`).
- Quiet by default: host notices pop up only for `failure`, `safety`, `usage`, `denied` or actionable ones (`LOUD_NOTICES`); the rest only reach the 🔔 list. The list is shared by all accounts (snapshot `notices` is not filtered by account; opening it marks every account read). With more than one account each entry shows its account (`.notice-account`: color dot and alias, email in the tooltip); an action button appears only for the active account's entries, others say *Switch to … to act on this*. *Clear all* (`notices.clear` → `Coordinator.ClearNotices`) deletes every dismissable or resolved notice for all accounts in one request; open decisions stay.
- Toasts sit at the top right of the conversation column, under the title row and holds (`placeToasts` sets `--toast-top` and `--toast-right`, left of a docked or overlay Changes panel), so they never cover title-row or panel buttons; each toast takes the mouse (hover pauses it, its text can be selected), while the container stays click-through.
- Local success/info toasts are small, replace each other and leave after 2.5 s. `failure`, `safety`, `denied` and `usage` toasts (`LOUD_TOASTS` in `dom.ts`) are `role=alert`, are never replaced by quiet ones and stay 9 s. Empty toast text is ignored. Settings actions (export, import, reset all, forget sentences, Notepad++ path) report failures as `failure`.
- Update banner (`S.updates`): one line per component (*Claude Code 2.0.5 is out · you have 2.0.1* + Update / Skip this version / ✕ later) → `updates.install`, `updates.skip`. While `S.updating` names a component, its line says *updating in a separate window…* and every Update button is disabled. When `S.claude.readiness.state` is `broken`, the error banner offers *Repair Claude Code* (`components.repairClaude`); Settings › Updates and tools and onboarding offer the same button.
- The usage-decision banner is one line (*Weekly limit 98% · 2 sessions paused · resets in …* + Details / Keep working / Wait for reset (primary) / Hand over…); *Details* (`aria-expanded`) shows the reset time and paused tabs in a line under it; *Wait for reset* answers `usage.answer` with `handover` + `autoResume: true`, so sessions stay paused and resume after the reset without writing a handover file.
- Banners and the title-row state label are not live regions (they are rebuilt on every push); `announce()` in `main.ts` writes changed text once into two lasting screen-reader regions (`role=status` for the active tab's state, `role=alert` for usage warnings).
- *Usage OK* carries its numbers in `aria-label`.
- *Resume automatically after this reset* is inside the Hand over dialog (`openHandover(..., extra)`).
- Notes from other tabs start as a one-line strip (`card-strip`: text, Open, ✕); Open shows the full card (`openCards`), Fold folds it again.
- The focused message box shows the active send and newline shortcuts.
- Its placeholder is always *Message Claude*; the send keys show once, in the hint line under the box.

### Accessibility and feedback

- User-facing wording: "session" (never "mission"), "Undo" for every rollback (prompt, change, block, whole file, interrupted restore), "checkpoint" only for undo snapshots ("Hand over…" for TASK-IN-PROGRESS.md, in the banner and in More, "Autosaved" for draft autosaves), destructive buttons name their object ("Remove account"; on account cards it is a quiet red link, the confirm dialog has the red button).
- Icon-only buttons need an `aria-label` and are at least 24×24 px.
- Every request result is checked: failures show a `failure` toast, success text only on `ok`.
- Toasts in both windows come from `showToast`/`autoDismiss` in `dom.ts` (role status/alert, pause on hover/focus).
- Form fields use `--field-line` (≥3:1) borders; inactive tabs use `--tab-fg`.
- **Settings › General › Settings backup › Back up settings** follows the [backup and reset rules](05-storage-and-security.md#settings-backup).
- Settings number boxes (`num()` in `dialogs.ts`) refuse empty input and clamp to their min/max with a toast; `Coordinator.UpdateSettings` clamps again (retention 1–168 h, 5-hour threshold 50–99, weekly 50–99.5, minimum time left 0–5 h, stagger 0–60 s, starts at once 1–10, auto-switch 0–120 s, editor font 10–28 px).
- Settings nav buttons carry `aria-current=page`.
- Settings rows: `check()`, `num()` (label `for` the input, unit and help linked by `aria-describedby`, Reset outside the label) and `select()` (optional `onPick` veto, e.g.
- Turbo as default asks `turboWaiver` unless the waiver was accepted); dependent rows are disabled (Start minimized needs either automatic launch path. Limit numbers need Pause near usage limits).
- Esc in a non-empty search box clears it before closing the dialog.
- For unexpected exceptions, `Bridge.cs` shows “Something went wrong. Details are in the diagnostic log.” Use `OpResult.Fail` for expected failures with a message the user can act on.

Settings search includes group headings. General shows the saved settings path and an Open folder button. Setup keeps focus during updates. Handover notes ask before discarding edits. Single-choice questions select Other when typing.

Settings uses one resizable dialog. Numeric fields commit on Enter or blur and revert on Escape. Search keeps the current query after dependency changes and filters real rows in every section, Storage and Updates and tools included; it asks the host for `components`, `storage` and `data.summary` at most once per search (`cached`, cleared on change or when the search is emptied). General includes external session discovery. Storage validates exact folder names and reports capture limits. Updates and tools groups technical checks under Diagnostics and can restore skipped notifications. Project release requires review of the current impact.
