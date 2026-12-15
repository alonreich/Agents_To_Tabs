# 05 · Storage and security

Source: `src/AgentsToTabs.Core/Storage/` · Tests: `InfraTests.StorageTests`

## Folders (`AppPaths`)

Root `%LOCALAPPDATA%\AgentsToTabs` (override: `AGENTSTOTABS_DATA` env var in the app, `new AppPaths(root)` in tests).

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

WAL mode, migrations to `PRAGMA user_version = 3`. Tables: `docs` (kind, id, account, json — all entities), `changes` (file change records), `blobs` (hash, account, sizes, expiry, protected), `draft_revs`, `usage_obs`, `events`, `journal` (durable multi-step operations such as transfers), `manifests` (baseline file hashes). API: `Put/Get/All/Delete`, `Exec/Scalar/Query`, `InTransaction`, `Backup`, `IntegrityOk`; read-only recovery mode when the integrity check fails.

To add a migration: append a step that raises `user_version` by one; never edit existing steps; add a test that opens a fresh DB and checks the new version.

## Encryption (`Protector.cs`)

- `ProtectString/UnprotectString(scope, …)`: AES-GCM with a per-scope (per-account) random key stored DPAPI-wrapped (CurrentUser). Data from one account cannot be decrypted with another's scope.
- `ProtectSecret/UnprotectSecret`: plain DPAPI, used for API keys.
- Queue text, drafts and blobs are encrypted at rest.

## Blobs (`BlobStore.cs`)

Content-addressed by SHA-256 of plaintext; Brotli then encryption; verified after write before the record commits; reuse extends expiry to the max; `SetProtected` pins blobs referenced by drafts/recovery.

## Removing app data (Settings › Storage (Danger zone))

`Coordinator.RemoveAppData(categories)` (`Coordinator.Data.cs`): `history` (change rows + unreferenced blobs; baselines/protected blobs kept; refused while sessions run), `draftRevisions`, `notices` (actionable unresolved kept; `events` table cleared), `usage`, `diagnostics`; then VACUUM. `ScheduleFullRemoval` sets a flag; on Exit the host unregisters startup and a hidden PowerShell waits for the process to exit and deletes the root — only if `LooksLikeAppRoot` (contains `data\agentstotabs.db` and `keys\`, only known entries including `memos` and `instance.lock`, never a drive root).

## Secrets rules

- Never log or display API keys; the UI receives no secrets (`Snapshot` excludes them).
- Secret files (`.env`, keys, credentials) are never captured into history (see [06-history-and-diff](06-history-and-diff.md)).
- Titles and handover text are scanned for tokens (`TitleDeriver`, `HandoverDocument.ScanSecrets`).

## Settings backup

Settings › General › Export settings… writes `AppSettings` as JSON (`format: agentstotabs-settings-1`) without machine data (`ClaudePath`, `NotepadPlusPlusPath`, `HiddenSessionIds`, `OnboardingComplete`); accounts, API keys and sign-ins are never part of it. Import accepts only that format (max 256 KB), ignores unknown and machine fields and applies the rest through `UpdateSettings`, so its clamps apply. Replace key… (`ReplaceApiKey`) overwrites the DPAPI+AES-GCM protected key in place.
