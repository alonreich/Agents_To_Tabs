# Changelog

What is new in Agents To Tabs, in plain words. Technical detail goes to [changes.md](changes.md).
Versions follow the build time: `vYY.M.DDHH.0` (UTC).

## [Unreleased]
- Your earlier Codex chats now show in Sessions. Opening one continues a copy in your Codex account, and deleting a chat removes it from Codex too (you can undo for a minute).
- Codex accounts now show their 5-hour and weekly usage, and the usage limits pause and resume Codex sessions like Claude ones. Revise with AI uses Codex in Codex sessions; Settings › General lets you pick which AI revises.
- Codex sessions now run in tabs. The app checks every command and file change Codex wants to make, asks you when needed, and blocks writes outside the project (except in Turbo).
- You can add Codex accounts: sign in with ChatGPT or paste an OpenAI API key. Each Codex account has its own private sign-in, and a small badge shows which agent an account uses. Codex sessions come next.
- Settings › Updates and tools now finds OpenAI Codex on this PC and shows whether it is ready. Codex sessions come in a later version.
- Groundwork for running OpenAI Codex next to Claude Code: the plan and the first internal step. Nothing changes in the app yet.
- Safer and calmer: deleting a session or stopping a working Claude asks first and undo now lasts a minute; images you attached survive an account switch; adding an account keeps you where you are (with a *Switch to…* button); switching shows a progress screen; tabs no longer jump on their own by default and the selected tab always scrolls into view; Tab no longer changes words; real words like "wont" are left alone; pick American, British, Australian, Canadian or Indian spelling; Revise with AI asks before a billed run on API-key accounts; important "not done" messages stay longer.
- Settings clean-up: the spelling switch now sits on the Spelling page and grays out its options when off; resets keep your dictionary (use the new *Clear dictionary…* to empty it); grammar rules load right away with common ones first; clearer save errors; usage limits are simple dropdowns; plainer labels for new-session permissions and the note button.
- New *Revise with AI* (✨ button, right-click, or Ctrl+Shift+A): fixes your message's wording, asks a few quick questions with ready answers, and gives you a clearer prompt to use or copy. It runs separately and never touches your session.
- Spelling and grammar got much better: right-click an underline to fix it, *Add to dictionary*, *Ignore everywhere*, Ctrl+. for fixes, F8 to jump between issues, *Fix all spelling*, common typos fixed as you type (Ctrl+Z undoes), and no more underlines on code, paths or project file names. A new Settings › Spelling page manages your words, ignored items and grammar rules.
- Smoother with big projects: viewing history, searching Sessions, diffs, restores and checkpoints no longer freeze the window or slow down other sessions, very large files no longer use lots of memory, and a stuck custom status line no longer hangs.
- Usage meters work like a traffic light: yellow from 70%, red above 85%.
- Simpler start: *New session* starts one, *Resume session* picks up an earlier one; the long tips are gone.
- The bell shows one list for all your accounts, each entry labeled with its account, and *Clear all* empties it in one click (decisions still waiting stay).
- Fixed: installing a test build over a released version could leave the app without its program file, so shortcuts showed "Missing Shortcut".
- Settings: *Reset section* on Updates and tools no longer forgets the Claude Code and Notepad++ you chose, and its question says what stays; dropdowns have one width; *When the app opens* reads *Reopen tabs and continue*; more buttons explain themselves when you point at them.
- Fixed: sessions started outside the app could not be resumed ("Owner unknown"). They now open in a tab and continue; if Claude Code is running in another window, the tab asks you to confirm with *I closed it* first.
- Fixed: Overview asks before throwing away a typed reply and keeps replies when you open a tab; Turbo sessions show a red *Turbo* label; messages no longer cover the More and Stop buttons and stay while you point at them; after opening a pull request you get an *Open pull request* button; dragging a tab one place to the right works; deleted recipes can be undone; *Changes (200+)* when there are more; delivering a message from another session no longer replaces your clipboard; Overview shows the same Working spinner as tabs.

## [v26.12.1820.0] - 2026-12-18
- Node.js updates now download the official installer from nodejs.org, check it, and run it for you.
- Settings: fixed *Start with Windows*, *Start minimized* and *Reopen after Windows restarts* not saving. Simpler choices: *When the app opens* replaces three look-alike startup switches, *Session start speed* replaces two numbers, and *Skip if reset is within* is a short list. Sections renamed *Look and typing* and *Updates and tools*; *Reset all settings…* moved to the Danger zone; plainer names; Amber workspace grays out in High contrast; the folder list explains itself; Reset section confirms; search finds update and tool settings directly.
- Calmer by default: fewer buttons, numbers and details on screen; turn on Settings › General › *Show full details* to see everything. Claude's replies are always shown in full. Tabs never show numbers and now look like separate folder tabs, easy to tell apart in dark mode. Code from Claude shows in a clipboard box with a *Copy* button that turns into a green ✓ when copied. Fixed: safety and usage alerts stay on screen; pressing Esc twice to close a dialog no longer stops Claude; a note typed on a permission card now goes with Deny instead of being lost; a failed Changes list says so and offers Retry; double clicks no longer send twice; Settings errors stay visible; clearer *Working* label in light mode; clearer button names (*Open Sessions…*, *Restart Claude Code*, *Hand over…*, *Message a session…*); permission modes listed in one order.
- Fixed: *Commit and share* commits only the files you reviewed and waits while another session in the folder is working; a copy of a subfolder session opens in that subfolder; *Remove this copy* closes its tab; the usage forecast ignores an earlier sign-in; very large tool calls are held in Project Mode; forgetting sentences covers removed accounts; sentence suggestions keep learning and skip image-only messages.
- Privacy check: no personal data or keys are stored in the project; nothing changes in the app.
- New: a second session in the same Git folder can work in its own copy on a new branch, and *Commit and share…* commits, pushes and opens a pull request. Each Git step asks you first.
- New: spelling and grammar check in the message box, gray suggestions for sentences you repeat (Tab to accept), saved Recipes, an Overview of all sessions, Ctrl+Space and Win+Alt+A to jump to the session that needs you, Windows notifications with Allow/Deny, a taskbar badge and jump list, a "limit in ~40 min" usage forecast and a short "Done" glow on finished tabs.
- Settings: folders to skip show once as chips (Edit as text for pasting), Storage shows one size line, closing a file picker shows no message, Reset section keeps your Windows startup choices, clearer usage labels and larger Reset links.
- Esc now saves a voice memo recording instead of throwing it away. Ctrl+Z undoes a session delete from inside Sessions. Cancel in a confirm box no longer shows an error. Settings show Reset only on changed options, and the wait reason shows once.

## [v26.12.1720.0] - 2026-12-17
- Settings: changing one session's mode no longer changes your default; use Make … the default in the mode menu. Removing an account can also delete its saved sign-in. Never record these folders accepts paths like src/generated.
- Updating Claude Code no longer leaves it broken under npm 12. If an earlier update did, choose Repair Claude Code. Updates run one at a time and tell you when they finish or fail.
- Review the changes from a notification now opens the Changes panel, and the panel reopens after a restart. Esc closes the drawer or panel before it throws away a memo recording. Review & Resume shows the recovery choices again.
- Ctrl+Z undoes every removal. Menu buttons close on a second click. Memo, note and Transfer labels are shorter and plainer.
- Removed unused interface code and styles. Session controls and attachment cleanup work as before.

## [v26.12.1717.0] - 2026-12-17
- Clarified which Claude Code versions work, when sessions open as copies and how to stop automatic tab switching.

- Clarified how to restore settings, retry update checks and review what happens before releasing a project.

- Drag Settings by its title bar. It remembers where you left it when you reopen the app.

- Settings now explains startup and usage choices, previews imports and shows when changes fail to save.

- Start another session in one click, find settings by group, and review the newest changes first.

## [v26.12.1620.0] - 2026-12-16
- See saved five-hour and weekly usage after reopening the app and refresh both limits without sending a message. Sign-in warnings now include a way to reconnect.

## [v26.12.1617.0] - 2026-12-16
- See five-hour and weekly usage for each account, choose temporary tool access, and keep edits safe while comparing drafts or restoring files.

## [v26.12.1615.0] - 2026-12-16
- Deleting a session (right-click in Sessions, or More › Advanced › Delete session) now really deletes it, including Claude Code's own files for it. Press Ctrl+Z within 10 seconds to undo. Sessions no longer has a Removed sessions list.
- Session cards show the account nickname instead of the email, so it is never cut off. The start screen button is now *Resume session*.
- New sessions use the mode you picked last, with no Turbo popup. The first time you switch a session to Turbo, a one-time risk waiver asks you to accept the risks.
- The app checks for new versions of Claude Code, Node.js and npm at startup and offers Update or Skip this version. You can turn the check off in Settings › Components after accepting a short risk notice.
- Fixes: Esc no longer throws away a voice memo while you close a list; deleting a memo asks first; screen readers hear each reply once; *Show* jumps straight to Allow; the shortcut list is complete; clearer help and tips; the theme button can return to Match Windows; empty Add buttons explain what is missing.

- Press Up in an empty message box to bring back a message you already sent in this session, and Down to go forward again.

- The message box suggests your likely next message in grey; press Tab or Right arrow to use it. The 5-hour usage now updates after every reply. Commands are shown open as they run with a Collapse all button, screenshots appear as a gallery you can enlarge, and arrows take you back to the latest output after you scroll up. The conversation and message box use amber text on dark grey, a working session shows a green spinning wheel, tabs no longer show numbers or the permission mode, and the window title bar stands apart from the app.

- The conversation now uses the whole window until you open a side panel. The session name sits in the middle of its title row and the memo sits next to Changes. Esc closes the Changes panel instead of stopping Claude. Windows spelling corrections work in the message box, and you can allow a request for the whole session.

- Updated help for recovering interrupted work, retrying unsaved messages and switching accounts.

- See the caret and selected text in every theme, expand the message box, preview images and choose Ctrl+Enter to send.

- Review every undo line, keep selections when switching views, zoom the window and start sessions faster with + or Ctrl+N.

- Every account can now open sessions in any folder, even one another account already uses. Each account keeps its own sessions and history.

## [v26.12.1519.0] - 2026-12-15
- Sessions (Ctrl+T) is now a gallery of your 10 newest sessions from all accounts, with the last lines of each one. *+ New session* starts right after you pick a folder.
- A folder that belongs to another account now offers to start the session with that account instead of stopping you.
- New sessions use the permission mode you picked last (Project by default; Turbo is never remembered).
- The usage warning has *Wait for reset* and *Details*, and Settings is easier to read.
- Installer publishing now waits for GitHub to confirm each update when release information is delayed.

## [v26.12.1518.0] - 2026-12-15
- Release checks can now sign in to GitHub when the build computer and GitHub disagree by an hour, without changing Windows time.
- Each new installer is checked against its signed private build before it appears on the downloads page.

## [v26.12.1517.0] - 2026-12-15
- The installer is signed with a self-signed certificate. Windows may show an unknown publisher warning.
- The app now waits for the Live changes window to close before confirming the request.
- Failed queue changes leave your messages intact. Retrying a message checks that its images match too.
- Transfers stop if the receiving account signs out after preview.
- Drafts stay open if saving fails or you keep typing, and the app warns before exit if saving times out.

### New
- Voice memos: click 🎙 Memo on a session and just talk (up to 2 minutes). Play it back with ▶ when you return. Prefer typing? Choose Text note in Settings › General.
- Coming back to a session after a while shows "Where you were": your note, your memo and Claude's last words. Idle tabs show your note under their name.
- Simple view (on by default) and a calmer screen: a green "Usage OK" dot instead of bars until 70%, a one-line usage warning, notes from other tabs folded to one line, the changes list opens only when you ask, and only problems pop up (the rest waits in the 🔔 list).
- Calmer, clearer screen: the changes list shows each file once (click ▸ to see every edit), one Stop button with a menu, the permission button says "Project mode", tabs and the session header show the same status, no repeated "paused" messages, and usage times only show when they are old. Backup and Notepad++ settings moved to Storage and Components.
- Leave yourself a short note on each session (type it, or click 🎤 and speak it). You see it at the top of the session, on the tab and in the Sessions list, so you always know where you were.
- Easier to follow: tabs say when they need you, are working or are paused; the taskbar flashes when a session needs you; fewer, clearer buttons; the changes panel folds away in small windows.

### Fixed
- Safer work: restores, handovers and transfers stop if the project folder was replaced; typed text is no longer lost when you switch drafts, close a tab or exit while saving fails; failed transfers and messages leave nothing half-done; stopped, transferred or interrupted work no longer starts on its own or stays stuck; images stay attached when you resend; usage limits, history storage limits and file undo behave correctly; /permissions works in Simple view.
- If Windows restarts, installs updates or loses power while the app is open, the app now opens by itself when you sign in and continues the sessions that were working. If you exit the app yourself, it stays closed. After the PC sleeps, sessions carry on by themselves.
- Signing in to an account works and is clear: three plain choices, numbered steps, a status line that updates by itself, and nothing cut off. Account cards say who is signed in and what each account pays with.
- Opening a session that belongs to another account now asks first and explains what happens.
- Closing the window no longer logs an error.
- Settings are simpler and safer: Turbo as the default now asks first, settings can be searched, exported, imported and restored, an API key can be replaced, History and Data are one Storage tab with a Danger zone, labels and explanations are plain, and folder exclusions apply at once even to running sessions.
- Esc no longer stops Claude when you only meant to cancel a rename or close the command list; settings refuse impossible numbers; the Sessions menu works from the keyboard and offers Undo; copy buttons are readable in the light theme; shorter tab menu, complete shortcut list and clearer wording.

### Changed
- Simpler screens: the session name shows once (on the tab), the More menu is shorter with three small groups, Sessions puts search first, the start screen lists your recent sessions, edit steps show how many lines changed, notes from other tabs have clear buttons, the Changes header fits one row, a starting session just says "Starting…", and settings show their explanation behind an ⓘ button. Counts read naturally ("1 session", "2 sessions").
- Claude now talks to you inside the app instead of a terminal: clear formatted replies, each step it takes with its result, and its questions and permission requests answered with buttons right in the conversation. Earlier messages show when you reopen a session.
- Copy and paste anywhere with a right-click, select text to copy or quote it, and paste or drop images into the message box.
- Press F12 for a separate Live changes window that follows each file change as it happens. The Changes panel now starts hidden.
- Rename a session by double-clicking its tab (or F2); Claude Code and search use the same name. Rename an account by clicking its name.
- Adding an account is now a short guided wizard that checks an API key and leads straight to sign-in.
- Sign in to an account from Settings › Accounts, choose the model from a tab's More menu or with /model, see Claude's commands as you type /, and press Esc to stop Claude.
- New message box: it starts as one line, grows upward as you type, and sits as part of the window. Enter sends, Shift+Enter adds a line. Draft tools are in its ⋯ menu.

### Fixed
- Easier, safer everyday use: typed handover notes and settings are no longer lost, switching accounts saves your drafts first, removing app data asks first, errors are always shown, the queue stays visible, tabs have a right-click menu, queued messages move up, down or to the top, Ctrl+Shift+S saves a checkpoint, and keyboard, contrast and screen reader support are better.
- The prompt editor always keeps room for at least three lines (two in a very small window), even when a note or usage banner is open.
- The app no longer jumps to another tab while it is minimized, in the background or while you resize, and only for tabs that can really continue.
- Restoring several files no longer fails when antivirus or Windows Search briefly holds one of them.
- A failed start ends temporary Turbo; a notification whose target is gone now says so instead of doing nothing; the "draft checkpoint" setting now sets the autosave delay.
- Notepad++ editing no longer loses text: edits made while the app was closed are merged on start, the app never overwrites a Notepad++ save it has not merged yet, and conflicts are shown part by part with a live result. Drafts are saved before the app exits, a failed save offers Retry, and words typed while a prompt is being sent are kept for the next one.
- History now says "outside" for edits made while no session was running and never calls a change "confirmed" from timing alone; every saved change can be reached with "Show older changes"; links to a renamed file open the right file; an undo across several files that was cut off by a crash can be finished or rolled back on the next start; Settings › History shows which data is kept and which can be removed, and old logs are cleaned up.
- Handover files keep your own notes exactly where you wrote them, merge lines you added inside a section, and ask you to choose when your edit and the new content clash; they also list blockers, unknowns and the starting commit, and hide anything that looks like a key. A handover or transfer approved on an old preview is refused with "Review the updated handover"; a transfer cut short by a crash is sorted out on the next start. Copy & Go reopens a closed tab and puts the note there for review without starting anything.
- When Claude's provider refuses work, the app now says why (spend limit, billing, sign-in, rate limit or network) and waits or offers Recheck instead of treating everything as "limit reached"; each usage bar shows when it was last read; the limit warning lists every affected project; a changed sign-in can be undone by signing back in; removing an account shows what is in the way and lets you release projects.
- Queued work in a stopped tab starts by itself (and retries a few times before pausing); a file another tab is still writing stays protected for as long as it takes; a conversation that may be open in another Claude Code window is not resumed until you confirm it is closed; Complete on a busy tab asks first and names the tabs it would release; waits between tabs survive a transfer.
- Queued prompts are matched only when Claude received exactly that text; a question that pops up while a prompt is being pasted stops it from being sent; Stop shows "Still stopping" with Wait and Force stop instead of guessing; Stop & Edit now has Resume remaining queue and Cancel correction.
- Folder and website access now lasts exactly as chosen: Once, This session, Until tomorrow or Always. Undo waits while Claude is writing the same file, and an old history window can no longer undo after another tab took control.
- A second tab of the same session is now truly read-only; returning a handed-over project never keeps the other account's folder access; API spend shows this tab and the last 7 days without double counting.
- History blames a session only for edits it really finished; a terminal link to a file with several versions lets you pick one.
- Website and Git access now match their labels: sending and uploading need a "send" grant, and Git push only goes to the project's own remote.
- Protection is shown as active only after Claude Code proves it; queued work starts by itself and says why when it cannot.
- A second tab can no longer overwrite a file the first tab is still editing.
- A message is marked as delivered only when Claude received exactly that text; Stop keeps the queue closed until Claude confirms.
- Reopening a tab no longer loses or repeats terminal output.
- Two profiles signed in to the same account now share one usage meter; a changed sign-in pauses work until you confirm.
- Older conversations from outside the app open as a copy unless they are clearly yours and idle.
- Notepad++ sync keeps every save, shows both versions on conflict and tells you when the file was removed.
- The storage budget now counts everything the app keeps and is never exceeded.
- The mode you pick is the mode that runs; Turbo shows each action in the bell, with secrets hidden.
- Settings take effect: reopen tabs, switch after quiet time with "Go now", live editor font and wrap, priority explanations.
- The app refuses to start if its data folder cannot be kept private, and only runs once per data folder.
- Undo of a whole prompt now keeps your own edits made between two AI edits, and refuses when an earlier version was never recorded.
- Undo stops and puts files back if one file fails; it never writes outside the project folder.
- One account no longer sees another account's session titles or terminal output.
- A view that is only a mirror cannot stop, complete or change a session; take control first.
- Handing a project to another account needs a signed-in, verified account; extra folder access is removed on transfer.
- Each usage warning is answered on its own, and a weekly warning now says "Weekly".
- Restoring after a restart no longer resumes sessions you paused yourself.
- The same draft can no longer be queued twice.
- The Send button stays visible in small windows, even with a note open.
- Your edited note and the auto-resume checkbox are kept when the screen refreshes.
- Keyboard shortcuts no longer change tabs behind an open dialog.
- Removing the last account goes back to setup instead of failing.

### Added
- Undo selected lines, restore a whole file, and save named checkpoints.
- Handover file with full goals, queued text, checks that ran, and fields to fill what is missing; continuation text for the selected sessions.
- Setup shows whether Claude Code is ready, who pays for each account, and how to sign in.
- Session details shows whether CLAUDE.md and AGENTS.md were really loaded.
- Undo for removing a queued message (button or Alt+Z), "Dismiss all" for notifications, "Select all" in transfers.
- "Copy & go" delivers a note to the other tab and puts it on the clipboard.
- Mode menu, Start with Windows checkbox, clearer tray menu (Open, Pause all, Resume all, Exit).
- First version: run several Claude Code sessions in tabs, with queues, usage limit awareness, change history and handover between accounts.
