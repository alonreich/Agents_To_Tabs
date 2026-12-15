# 10 · Web UI

Source: `web/src/` → bundled by `web/build.mjs` (esbuild, IIFE) into `src/AgentsToTabs.App/wwwroot/` (generated; don't edit). Served from virtual host `https://agentstotabs.app`. No framework; DOM via `h()` helpers.

## Modules

| File | Role |
|---|---|
| `bridge.ts` | `call(name, args)` → Promise of `{ok, error, message, data, resultId}`; `send()` fire-and-forget; `on(type, fn)` for host events. |
| `dom.ts` | `h()`, `put()` (append skipping falsy), `clear`, time/byte formatting, `debounce`. All text via `textContent`. |
| `main.ts` | App shell: header (account select, usage bars, other accounts, bell, settings), tabs, banners, per-tab panes (title row, holds, conversation, queue, cards, editor, changes side panel), notices drawer, keyboard shortcuts, heartbeat. |
| `chat.ts` | `ChatView`: the app-rendered conversation (no terminal). Loads the transcript (`history`), replays the run's JSON lines (`snapshot`, then `out` by sequence, `since` on gaps; UTF-8 split safe), and renders user bubbles, assistant Markdown (built from DOM nodes, never `innerHTML`), thinking, tool cards with their results and edit diffs, todo lists, dividers (restart, summarized, not kept) and a working indicator. Permission and question cards are enabled only when the host's `askId` matches and the view controls the session; answers go to `answer`. File paths in code become links → `resolveFileLink`. `terminal.ts` (xterm) is no longer used. The composer suggests Claude's slash commands (from `app_init`) when a line starts with `/`; `/model [name]` and `/login` are handled by the app (model picker, sign-in dialog) and never sent. Esc stops a working Claude when no dialog, menu, drawer, suggestion list or Copy bar is open and focus is not in another input, textarea or select (there Esc only closes or cancels that control). Permission cards say Allowed/Denied; question cards say Answered/Skipped. Tab More › Model… opens the model picker. App commands also offered: `/rename <name>`, `/resume`, `/config`, `/permissions`, `/accounts`, `/diff`. Tabs show the session name over the folder; double-click a tab, F2 or More › Rename… renames the session (`rename`). The Changes panel starts hidden for new tabs (`View.ChangesOpen` default false). Settings › Accounts › Sign in… opens `openSignIn` (dialogs.ts). |
| `editor.ts` | `PromptEditor` (see [09](09-drafts-editor.md)) and the shared `modal()` helper. Images: paste (Ctrl+V), drop or 📎 → `attach.add` → thumbnails above the box; `submit` carries their ids (`attachments`); an image-only message is sent as "Here is an image.". `insert`/`quote`/`selectAll` serve the copy menu. |
| `copy.ts` | App-wide copy and paste (WebView2 default menus are off): right-click menu (Cut/Copy/Paste/Select all in fields and the message box; Copy, Quote in message, Paste into message box, Copy this message, Copy code, Copy path, Copy whole conversation elsewhere), a Copy / Quote bar over selected text, Ctrl+Shift+C, per-message copy buttons. Clipboard goes through the host (`clipboard.write`, `clipboard.read`, `clipboard.readImage`). |
| `dialogs.ts` | Finder, Turbo confirmation, Add account wizard (Choose → Name and key check → Sign in; suggested names; Paste and Console link for keys; chains into `openSignIn`), account names editable in place (`aliasEditor` → `accounts.rename`), Settings (General/Usage/Appearance/History/Data/Components/Accounts/Shortcuts), Handover, Transfer, Onboarding. |
| `diffpage.ts` | Diff window page (`diff.html?change=&mission=&line=&exact=&live=`). `live=1` is the Live changes window (F12, Ctrl+Shift+I or the tab's Live changes button; F12 again closes it): a list of the session's changes that grows as `change` messages arrive and follows the newest unless the user picks one: unified/side-by-side, Earlier/Later, session file list, mark reviewed, revert block / undo change with preview. |
| `styles.css` | Theme variables (dark slate, light "regular", high contrast), reduced motion, all components. |

## Themes and accounts header

- Palette: slate surfaces from Free Video Studio, but flat: solid buttons (`--btn`, `--primary`, `--danger`, `--okbtn`), no gradients or glow, softened text (`--fg` dark `#d5dde7`, light `#1e293b`). Compact header (~38 px) and a Chrome-style tab strip (`--tabbar`; active tab = `--tab-active`, merges with the title row; separators between inactive tabs; a per-project color bar from `projColor()`).
- The conversation uses the app's own theme tokens, so it follows dark, light and high contrast with the rest of the app; the composer and the conversation share one 880 px reading column. The UI sends `theme` to the host, which colors the native title bar (`WindowTheme.cs`).
- Sessions dialog (`openFinder`): sessions of the current account by default (the account menu offers *All accounts*, which shows titles, folders and emails of every account), newest first; 10 rows visible, more on scroll; two-line rows (title + time / account, folder, state); right-click, the ContextMenu key or Shift+F10 opens the shared `openMenu` (open/resume or *Remove from list*: `finder.remove` → `Coordinator.RemoveFromList`, hides the id; Claude Code keeps its transcript; the toast offers Undo for sessions of the current account, which calls `reopenMission`). `openMenu` leaves `aria-expanded` alone on a `role=combobox` anchor. Opening another account's session switches accounts (`finder.open`).
- Theme = Settings › Appearance › Theme (`system` / `dark` / `light` / `contrast`) or the ☀/☾ header button (always shown; it switches to light when dark or high contrast is showing, else to dark). Add new colors as CSS variables in all three theme blocks.
- Account switcher (`accountSwitcher`/`openAccMenu` in `main.ts`): shows alias + full signed-in email; the menu (mounted on `<body>` so header re-renders don't close it) lists every account with a color stripe, email and weekly meter. `accountWho()` and `weeklyMeter()` in `dialogs.ts` are the shared helpers; Settings › Accounts renders one card per account with email, weekly %/reset, 5-hour % and reading age.

## Rendering model

The host pushes `{t:"state", data: Snapshot}` (throttled to 120 ms). `renderAll()` re-renders header, tabs, banners and the active pane's dynamic parts; conversations and editors are created once per view (`panes` map) and kept alive while hidden. Switching account disposes all panes.

## Host events

`state`, `out` (`runId, seq, data` base64), `exit`, `toast`, `navigate` (resumed-tab toast with Go now / Dismiss; switches after the idle time only when `busyReason()` is null), `change` (reload changes list), `draftChanged`, `flushDrafts` (save every pane, answer `drafts.flushed`), `command` (`finder`, `settings`, `activity`, `exiting` from the tray).

Replies carry `stale: true` and no data when the account changed while the request ran. Requests missing a required id are refused by the host (`RequestSchema`).

## Requests

Names handled in `src/AgentsToTabs.App/Bridge.cs` (`Handle` switch), e.g. `submit`, `input`, `resize`, `activate`, `newSession`, `queryClose`, `close`, `stop`, `mode`, `priority`, `waitFor`, `complete`, `drafts`, `saveDraft`, `changes`, `openChange`, `diff`, `restorePreview`, `restoreApply`, `usage.answer`, `handover.*`, `transfer.*`, `reclaim`, `accounts.*`, `settings.*`, `components*`, `cards.*`, `notices.*`. Diff windows may call only the read/restore subset.

## Shortcuts

Enter send/queue (composer; Shift+Enter new line), Ctrl+S save, F6 composer↔conversation, Ctrl+T/Ctrl+K finder, Ctrl+W smart close, Ctrl+Shift+T reopen, Ctrl+Tab / Ctrl+Shift+Tab / Ctrl+1…9 tabs, Enter/Space on a focused tab opens it, Ctrl+Shift+←/→ on a focused tab moves it, Esc closes the topmost dialog or menu (dialogs with typed text ask first; a field being typed in is saved first), Ctrl+Shift+S save a checkpoint, Alt+Z undo the last removal, right-click / ContextMenu / Shift+F10 on a tab opens the tab menu, middle-click closes a tab. The changes-panel splitter is `role=separator` and resize with the arrow keys (Shift = bigger steps). Menus return focus to their opener by `data-fk` even after a re-render.

## Working on the UI

`cd web; npx tsc --noEmit; node build.mjs` (add `--release` to minify). Visual check without the host: a harness HTML that defines a mock `window.chrome.webview` and loads `wwwroot/app.js` can be rendered with headless Edge (`msedge --headless=new --screenshot=…`).

## Dialogs, menus and wording rules

- `modal()` (`editor.ts`): `role=dialog`, `aria-modal`, Tab focus trap, focus returns to the opener on close (also via `dlg.remove()`). Pass `dirty: () => boolean` when the dialog holds typed text: an outside click is then ignored and Esc/× asks "Discard your text?". Esc calls the dialog's `requestClose`.
- Action menus use `openMenu(anchor, entries)` from `dom.ts`, never a `<select>` (arrow keys on a closed select fire `change`). The title row's **More ▾** and a tab's right-click menu (`tabMenuItems`) hold New session here, Show changes, Save checkpoint, Priority… and Wait for another tab… (each opens a short second menu), handover/transfer/reclaim, access, pin, auto-resume, process start/stop, folder, details, Close tab and Remove from list. The permission-mode menu shows the plain names Restricted / Project / Turbo with a one-line detail each.
- Remove from list (title-row menu or Sessions right-click) closes the tab and hides the session; the toast offers Undo, and Sessions › Removed lists them (opening one restores it via `reopenMission`).
- User-facing wording: "session" (never "mission"), "Undo" for every rollback (prompt, change, block, whole file, interrupted restore), "checkpoint" only for undo snapshots ("Handover…" for TASK-IN-PROGRESS.md, "Autosaved" for draft autosaves), destructive buttons name their object ("Remove account").
- Icon-only buttons need an `aria-label` and are at least 24×24 px. Every request result is checked: failures show a `failure` toast, success text only on `ok`. Toasts in both windows come from `showToast`/`autoDismiss` in `dom.ts` (role status/alert, pause on hover/focus). Destructive Settings › Data removal asks in a confirm dialog that names the categories. Form fields use `--field-line` (≥3:1) borders; inactive tabs use `--tab-fg`. Terminal screen reader output follows Settings › Appearance › Screen reader support (`screenReader`).
- Settings number boxes (`num()` in `dialogs.ts`) refuse empty input and clamp to their min/max with a toast; `Coordinator.UpdateSettings` clamps again (retention 1–168 h, 5-hour threshold 50–99, weekly 50–99.5, minimum time left 0–5 h, stagger 0–60 s, starts at once 1–10, auto-switch 0–120 s, editor font 10–28 px). Settings nav buttons carry `aria-current=page`.
- Unexpected host exceptions reach the UI only as "Something went wrong. Details are in the diagnostic log." (`Bridge.cs`); write user-facing `OpResult.Fail` messages for expected failures.
