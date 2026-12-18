# Settings, onboarding and account controls

Start in `web/src/dialogs.ts`. See the [UI shell](10-web-ui.md#shell) and [bridge contract](BRIDGE.md).

## Onboarding and consent

`dialogs.ts` handles onboarding and risk waivers for Turbo and update checks (`riskWaiver`: a list of risks, an agree box that enables the red accept button).
For account setup, use [Accounts](#accounts). If setup blocks **Start working**, check [Claude Code readiness](RECOVERY.md) before retrying.

## Accounts

- Cards show the name, current selection, sign-in status and action, billing source, usage and account actions. *Use … now* switches accounts. Rename inline with `aliasEditor` → `accounts.rename`.
- Add account follows Choose → Name and key check → Sign in where applicable. It suggests names and offers Paste and a Console link for keys. See [creation and switch retries](08-handover-ownership.md).
- `openSignIn` provides numbered steps, three radio choices, status, **Open the sign-in page again**, a code box after start and a collapsed **Messages from Claude Code** log.
- Add account (`accounts.add`) and Replace key (`accounts.setKey`) start with an empty password field. **Show key** and **Hide key** toggle only the text typed or pasted into that field. Neither form retrieves the saved key. Both clear the field after a successful save or on close (`revealButton`). See [key storage](05-storage-and-security.md#secrets-rules).
- Settings › Accounts › Sign in… opens `openSignIn` (dialogs.ts).
- Settings › Accounts displays saved usage, refresh progress and failures. Refresh usage checks one subscription without submitting a message. A banner identifies signed-out accounts and rejected sign-ins, including background accounts. Sign in again opens the matching profile. Unavailable usage offers Retry.
- Account switcher (`accountSwitcher`/`openAccMenu` in `main.ts`): shows alias + full signed-in email; the menu (mounted on `<body>` so header re-renders don't close it) lists every account with a color stripe, email and both subscription meters. `accountWho()` and `accountMeters()` in `dialogs.ts` are the shared helpers; Settings › Accounts renders one card per account with email, both percentages, reset times and separate reading ages.

## Settings navigation

- General, Usage, Look and typing, Storage, Updates and tools and Accounts remember the last section, size and position within the main window across launches. Drag the title bar or focus the title and use the arrow keys (Shift moves farther). Double-click the title bar or press Home on the title to recenter. The dialog stays inside the available area when the window shrinks. The host keeps the [layout](BRIDGE.md#settings-layout) local. Open Keyboard shortcuts from the sidebar. History and Data alias Storage; Appearance and Components alias the renamed sections (`SECTION_ALIAS`, also for a saved layout). Search filters across sections. `show()` preserves scroll and focus.
- General order: Default permission mode, Show full details, Windows notifications, Default note type, *Jump to a session when it resumes*, then *Startup and restart* ([restart settings](02-coordinator.md#restart-recovery)): *When the app opens* (`openOnLaunch` select, `LAUNCH_CHOICES`: Start empty / Reopen my tabs / Reopen tabs and continue, one patch of `restoreTabs` + `autoResumeAfterRestart`), *Reopen after Windows restarts*, Start with Windows, Start minimized, Close to system tray. Advanced holds *Offer a separate Git copy*, *Show sessions started outside the app* and *Session start speed* (`startSpeed` select, `START_SPEEDS`: Gentle 5 s/1, Normal 3 s/3, Fast 0 s/6, one patch of `staggerSeconds` + `maxConcurrentStarts`; any other pair shows as Custom). Look and typing has a *Look* group (Theme, Amber workspace — disabled in High contrast — and Reduce motion), then a *Message box* group (Send message with, Wrap long lines, Text size). `select()` takes `current`, `patch`, `keys` (for the shared Reset link and save-error focus), `disabled` and `rerender`.
- A disabled row fades only its control and label; its reason text stays readable.
- A row's *Reset* link (`data-reset-for`) shows only when its value differs from the snapshot's `settingsDefaults`. *Reset section…* and *Reset all settings…* stay. Startup and restart is one group without sub-headings. Reset links are at least 24 px tall.
- Look and typing › Message box adds *Check spelling and grammar* (`grammarCheck`), *Suggest my repeated sentences* (`learnPhrases`) and *Forget learned sentences…* (`phrases.forget`, native confirm, cancel returns `OpResult.Cancelled`).
- Usage lists *Pause near usage limits*, *Warn me at 90%*, then *5-hour limit* (Pause at, *Skip if reset is within*: a list of Always pause / 30 min / 1 h / 2 h / 3 h / 5 h) and *Weekly limit*. Storage shows one *Using X of Y* line, plus *Lowered to …* when low disk space shrank the limit. Cancelled file pickers (back up, import, Notepad++) return `OpResult.Cancelled` and show nothing.
- Cancel in a host confirm (shorter history, reset list, reset section, reset all, remove data, remove all) returns `OpResult.Cancelled` (`data.cancelled`): the control reverts with no error row or toast.
- Settings dropdowns share one width (13em). Backup, Import, Forget learned sentences, Clean up now, Check now, Recheck and Choose another… carry a plain `title` explaining them.
- General contains Settings backup (`settings.export`, `settings.import`). Storage ends with the red Danger zone, which holds *Reset all settings…* (`settings.resetAll`), Remove selected and Remove everything, all through native dialogs in `Bridge.cs`. *Reset section…* shows a success toast; a failure uses the `failure` toast.
- Updates and tools starts with *Updates*: *Check for updates at startup* (`CheckUpdates`, default on; turning it off shows `updatesWaiver` and sends `updates.setAuto` with `acceptRisk`), the waiting updates and *Check now* (`updates.check`). It offers Choose and Find automatically on the Notepad++ row.
- Help with an ID opens via `infoBtn` (`aria-expanded`). Disabled rows always show help.
- *Never record these folders* has an ⓘ explanation and is a chip list with Add and Browse; *Edit as text* (`.folders-text`, opens itself on a validation error) holds the one-per-line box. It takes folder names or paths inside the project (`src/generated`); drive paths, wildcards and `..` are refused (`Coordinator.ValidFolders`, `ChangeCapture.NormalizeExclude`).
- Removing a subscription account shows *Also sign out and delete its saved sign-in* (ticked) and sends `removeCredentials`; the host deletes only `profiles/<account id>`.
- A broken Claude Code install shows **Repair Claude Code** in Updates and tools and in setup (`components.repairClaude`).
