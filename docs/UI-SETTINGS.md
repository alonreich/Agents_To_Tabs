# Settings, onboarding and account controls

Start in `web/src/dialogs.ts`. See the [UI shell](10-web-ui.md#shell) and [bridge contract](BRIDGE.md).

## Onboarding and consent

`dialogs.ts` handles onboarding and risk waivers for Turbo and update checks (`riskWaiver`: a list of risks, an agree box that enables the red accept button).
For account setup, use [Accounts](#accounts). If setup blocks **Start working**, check [Claude Code readiness](RECOVERY.md) before retrying.

## Accounts

- Cards show the name, current selection, sign-in status and action, billing source, usage and account actions. *Use … now* switches accounts. Rename inline with `aliasEditor` → `accounts.rename`.
- Add account follows Choose → Name and key check → Sign in where applicable. It suggests names and offers Paste and a Console link for keys. See [creation and switch retries](08-handover-ownership.md).
- `openSignIn` provides numbered steps, three radio choices, status, **Open the sign-in page again**, a code box after start and a collapsed **Messages from Claude Code** log.
- Add account (`accounts.add`) and Replace key (`accounts.setKey`) start with an empty password field. **Show key** and **Hide key** toggle only the text typed or pasted into that field. Neither form retrieves the saved key. Both clear the field after a successful save or on close. See [key storage](05-storage-and-security.md#secrets-rules).
- Settings › Accounts › Sign in… opens `openSignIn` (dialogs.ts).
- Settings › Accounts displays saved usage, refresh progress and failures. Refresh usage checks one subscription without submitting a message. A banner identifies signed-out accounts and rejected sign-ins, including background accounts. Sign in again opens the matching profile. Unavailable usage offers Retry.
- Account switcher (`accountSwitcher`/`openAccMenu` in `main.ts`): shows alias + full signed-in email; the menu (mounted on `<body>` so header re-renders don't close it) lists every account with a color stripe, email and both subscription meters. `accountWho()` and `accountMeters()` in `dialogs.ts` are the shared helpers; Settings › Accounts renders one card per account with email, both percentages, reset times and separate reading ages.

## Settings navigation

- General, Usage, Appearance, Storage, Components, Accounts and Shortcuts reopen on the last section used, also after a restart (`localStorage` key `att.settingsSection`, unknown names fall back to General). History and Data alias Storage. Search filters across sections. `show()` preserves scroll and focus.
- General includes Show Live changes and context % (stored inverted as `simpleMode`), My session notes (voice or text), a *While working* group (Jump to a resumed tab), a *Startup and restart* group ([restart settings](02-coordinator.md#restart-recovery), Start with Windows) and Advanced (stagger and simultaneous starts). Appearance has Theme and Reduce motion, then a *Message box* group (Send with Ctrl+Enter, Wrap long lines, Text size). Every row has ⓘ help.
- General, Usage, Appearance and Storage end with *Restore … defaults…* (`settings.resetSection`, native confirm, `Coordinator.SettingSections`/`ResetSection`); on Storage it sits above the Danger zone.
- *Never record these folders* takes folder names or paths inside the project (`src/generated`). Drive paths, `.` and `..` entries are named in an inline alert and not saved; `UpdateSettings` normalizes the list with `ChangeCapture.NormalizeExclude`.
- Removing a subscription account shows *Also sign out and delete its saved sign-in* (ticked) and sends `removeCredentials`; the host deletes only `profiles/<account id>`.
- A disabled row fades only its control and label; its reason text stays readable.
- Storage contains Backup and reset (`settings.export`, `settings.import`, `settings.resetAll` through native dialogs in `Bridge.cs`) and ends with the red Danger zone.
- Components starts with *Updates*: *Check for updates at startup* (`CheckUpdates`, default on; turning it off shows `updatesWaiver` and sends `updates.setAuto` with `acceptRisk`), the waiting updates and *Check now* (`updates.check`). It offers Choose and Find automatically on the Notepad++ row.
- Help with an ID opens via `infoBtn` (`aria-expanded`). Disabled rows always show help.
- Theme = Settings › Appearance › Theme (`system` / `dark` / `light` / `contrast`) or the ☀/☾ header button (always shown; it switches to light when dark or high contrast is showing, else to dark, and saves `system` when the target matches Windows). Add new colors as CSS variables in all three theme blocks.
- Esc in a non-empty search box clears it before closing the dialog.

## Validation and accessibility

- Settings number boxes (`num()` in `dialogs.ts`) refuse empty input and clamp to their min/max with a toast; `Coordinator.UpdateSettings` clamps again (retention 1–168 h, 5-hour threshold 50–99, weekly 50–99.5, minimum time left 0–5 h, stagger 0–60 s, starts at once 1–10, auto-switch 0–120 s, editor font 10–28 px).
- Settings nav buttons carry `aria-current=page`.
- Settings rows: `check()`, `num()` (label `for` the input, unit and help linked by `aria-describedby`, Reset outside the label) and `select()` (optional `onPick` veto).
- A Turbo default asks for `turboWaiver` unless already accepted. Start in the tray needs Start with Windows. Limit settings need Ask me near usage limits.
- Search groups the removal controls. A single host confirmation names the selected categories. Failed storage and component requests offer Retry.
- **Settings › Storage › Backup and reset › Export settings** follows the [portable settings contract](05-storage-and-security.md).
