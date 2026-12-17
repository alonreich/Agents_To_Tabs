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

See [settings navigation](10-web-ui.md#settings-navigation) for sections, search, resets, folder exclusions and validation.
