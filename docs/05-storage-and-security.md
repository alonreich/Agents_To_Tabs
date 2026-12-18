# 05 · Storage and security

Source: `src/AgentsToTabs.Core/Storage/` · Tests: `InfraTests.StorageTests`

## Folders (`AppPaths`)

Use the first applicable root. Tests can supply `new AppPaths(root)` directly.

1. Nonblank `AGENTSTOTABS_DATA`.
2. An existing directory named by readable `%LOCALAPPDATA%\AgentsToTabs.location`.
3. `%LOCALAPPDATA%\AgentsToTabs`.

If privacy checks fail, choose a private directory or exit. Check the override before relying on a saved choice.

| Folder | Content |
|---|---|
| `data\agentstotabs.db` (+ `backups\`, 5 kept) | SQLite WAL database |
| `blobs\<account>\` | compressed, encrypted file versions |
| `keys\` | per-scope AES keys wrapped with DPAPI |
| `profiles\<account>\claude` | isolated `CLAUDE_CONFIG_DIR` for added subscriptions/API accounts |
| `profiles\<account>\runtime` | generated per-run settings files |
| `renderer\` | WebView2 user data (one profile per account) |
| `exchange\<account>\` | Notepad++ draft exchange files |
| `attachments\` | pasted images waiting to be sent, encrypted with the account's draft key and bound to their session; removed 2 days after use |
| `memos\` | one voice memo per session (`<missionId>.bin`: WAV, 16 kHz mono, ≤ 2 min), encrypted with the account's draft key and bound to its session (`Coordinator.Memos.cs`); `memos\tmp\` holds the plain WAV only while MCI saves it, deleted right after |
| `diagnostics\`, `staging\`, `runtime\` | logs, temporary files |

`EnsureCreated(harden: true)` applies an ACL allowing only the current user and SYSTEM (`TryHarden`) and verifies it with `IsPrivate` before any subfolder is created; if that fails it returns the problem and the Coordinator throws `StorageNotPrivateException` (the app then offers another folder, stored in `%LOCALAPPDATA%\AgentsToTabs.location`). `instance.lock` (exclusive file handle) keeps a second copy, also from another logon session of the same user, off the same data folder (`InstanceLockedException`). Project folders keep their own permissions: other users who can read a project can read what Claude writes there.

Storage budget: `Retention.Inventory()` lists history blobs, recovery copies of unfinished restores (kept), the database (kept), exchange files (kept), sign-in profiles (kept), session runtime files, handover backups, diagnostics logs and staging; the budget applies to the removable ones. `ChangeCapture.Reserve` → `Retention.TryReserve` refuses a new blob when the effective limit would be exceeded and records a `gap` instead (`CaptureStopped`). Cleanup removes expired history, usage readings after 7 days, old draft revisions (the latest deliberate and the latest per draft are kept), old handover backups and, under pressure, manifest bases of projects with no open session.

## Database (`Db.cs`)

WAL mode, migrations to `PRAGMA user_version = 3`. Tables: `docs` (kind, id, account, json — document records), `changes` (file change records), `blobs` (hash, account, sizes, expiry, protected), `draft_revs`, `usage_obs`, `events`, `journal` (durable multi-step operations such as transfers), `manifests` (baseline file hashes). API: `Put/Get/All/Delete`, `Exec/Scalar/Query`, `InTransaction`, `Backup`, `IntegrityOk`; read-only recovery mode when the integrity check fails.

Run `quick_check` before migration. Failure selects `ReadOnlyRecovery`. Refuse a newer schema to prevent downgrade. Version 0 starts fresh. Back up older nonzero versions with SQLite `BackupDatabase` before migrating. Apply schema changes and set `user_version` in one transaction. Keep five backups. See [recovery](RECOVERY.md).

Append a migration step per version. Keep prior steps intact. `InfraTests.DbMigratesAndStoresDocuments` covers fresh creation and reopening. For upgrades, test copies of older fixtures and verify preserved rows, schema version, integrity and a usable pre-upgrade backup.
- Learned sentences (`docs` kind `phrases`) and recipes (kind `recipes`) are one document per account, encrypted with the account's draft key (`Coordinator.Assist.cs`). `PhraseBook` keeps up to 400 sentences and sentence pairs with 3+ words, skips slash commands, code fences and token-like words, and only offers entries sent at least twice. Sending never learns while *Suggest my repeated sentences* is off.

## Encryption (`Protector.cs`)

- `ProtectString/UnprotectString(scope, …)`: AES-GCM with a per-scope (per-account) random key stored DPAPI-wrapped (CurrentUser). Data from one account cannot be decrypted with another's scope.
- `ProtectSecret/UnprotectSecret` uses Windows DPAPI CurrentUser with entropy and Base64 storage for API keys on creation and replacement (`ReplaceApiKey`).
- Queue text, drafts and blobs are encrypted at rest.

## Blobs (`BlobStore.cs`)

Content-addressed by SHA-256 of plaintext; Brotli then encryption; verified after write before the record commits; reuse extends expiry to the max; `SetProtected` pins blobs referenced by drafts/recovery.

## Removing app data (Settings › Storage (Danger zone))

`Coordinator.RemoveAppData(categories)` (`Coordinator.Data.cs`): `history` (change rows + unreferenced blobs; baselines/protected blobs kept; refused while sessions run), `draftRevisions`, `notices` (actionable unresolved kept; `events` table cleared), `usage`, `diagnostics`; then VACUUM. `ScheduleFullRemoval` sets a flag; on Exit the host unregisters startup and a hidden PowerShell waits for the process to exit and deletes the root — only if `LooksLikeAppRoot` (contains `data\agentstotabs.db` and `keys\`, only known entries including `memos` and `instance.lock`, never a drive root).

## Secrets rules

- Never log API keys or send stored keys back to the renderer. The account snapshot exposes key status (`missing` or `key-saved`) and omits the key. [Show key](UI-SETTINGS.md#accounts) only reveals text entered in the current form.
- Secret files (`.env`, keys, credentials) are never captured into history (see [06-history-and-diff](06-history-and-diff.md)).
- Titles and handover text are scanned for tokens (`TitleDeriver`, `HandoverDocument.ScanSecrets`).

## Settings backup

[Settings](10-web-ui.md) › General › Settings backup › Back up settings… writes an allowlisted set of preferences as JSON (`format: agentstotabs-settings-1`) without machine data (`ClaudePath`, `NotepadPlusPlusPath`, `HiddenSessionIds`, `OnboardingComplete`); accounts, API keys and sign-ins are never part of it. Import accepts only that format (max 256 KB), ignores unknown and machine fields, validates supported preferences, requires prior Turbo consent and previews changes before applying them through `UpdateSettings`.

The host validates a candidate copy before writing. Unsupported fields are skipped. Duplicate supported names, invalid types or values outside the accepted ranges reject the import. Concurrent starts are normalized to 1–10 and folder names are deduplicated without regard to case. The file excludes consent, update checks and skipped versions. A backup cannot grant Turbo consent. Review Turbo in General before importing a Turbo default.

The preview lists changes and skipped fields. Shorter history or smaller storage limits can remove old versions during cleanup. Cancellation, invalid input and failed writes leave the prior preferences active. If settings change during review, reopen the import to review the new differences.

## Settings resets

- `settings.reset` restores one editable preference. Resetting folder exclusions asks before replacing the list.
- `settings.resetGroup` asks before resetting General, Usage, Look and typing, Storage or Updates and tools (the old names Appearance and Components are still accepted, `Coordinator.SectionName`). General includes startup choices except Start with Windows, Start minimized and Reopen after Windows restarts (`ResumeAfterWindowsRestart`), which neither section reset nor Reset all settings changes. These three are editable through `settings.update`/`settings.reset` (`Coordinator.LocalEditable`) but are not portable, so backups never carry them. Updates and tools resets update checks and skipped versions; the chosen Claude Code and Notepad++ stay (like Reset all settings). The native question comes from `Coordinator.ResetGroupPrompt` and names what stays.
- `settings.resetAll` asks before restoring defaults. It keeps the Claude Code and Notepad++ paths, onboarding state, hidden session IDs, Windows startup, recovery and minimized launch choices. Accounts, tabs, drafts, history and local dialog layout survive. Turbo consent and skipped versions return to their defaults.
