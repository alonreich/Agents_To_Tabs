# 12 · Build, test and install

## Prerequisites

.NET SDK 11.0.1xx, Node.js + npm (UI build only), Python 3 + Pillow (only to regenerate icons). WiX v5 comes from NuGet (`WixToolset.Sdk/5.0.2`) — no global install.

## Private CI and signing

After creating a draft, uploading the MSI or publishing, the launcher retries delayed GitHub reads up to ten times at three-second intervals. It never repeats a write during polling.

The launcher compares two authenticated GitHub response dates before registration. For differences of 3 to 65 minutes, it builds a separate copy of the runner SDK under `%LOCALAPPDATA%\ATT-CI-2.339.0-utc` from verified v2.339.0 source and the original runner.zip. This requires the .NET 8 targeting pack, curl and tar. Only OAuth assertion timestamps use the measured offset. Windows time, timezone, token lifetime and the installed runner stay unchanged. Inconsistent samples or larger offsets stop release. An idle registration can be reused for the same commit or replaced for a new one.

Pushes to main queue the Windows offline suite. On the release PC, `build.cmd` checks the clean pushed main commit and starts the installed one-job GitHub Actions runner in `%LOCALAPPDATA%\ATT-CI-2.339.0` when needed. Keep the runner installation there unregistered between jobs. It needs Edge and Python Playwright in addition to the prerequisites above. Each registration uses a commit-specific label. Only run trusted main commits. The workflow restores dependencies and runs the offline suite without uploading artifacts. No hosted runner is used. Run `node build/official.mjs --ci-only` to service main without releasing.

Keep the signing key in the current user's Personal certificate store. Put its SHA-1 thumbprint in the ignored `ssl-certificate/thumbprint.txt`. The self-signed certificate does not establish public trust. After the signed private release, the launcher checks CI on the version commit and compares the MSI version, signer, timestamp and hash with the private release. Only the MSI and generated download instructions with the checksum go to the public repository. Its tag targets the pinned README commit. The launcher checks the draft digest before publication and downloads anonymously to verify it afterward.

If publication is interrupted, keep the signed MSI and rerun `build.cmd` on the same tagged commit. Conflicting assets or changed repository identities stop the process. Run `node build/official.mjs --verify` to check the existing version and local MSI without publishing. The private build log covers the inner builder. Check the final launcher exit code and public verification message for the complete result.

## Commands

```powershell
cd web; npm ci; npx tsc --noEmit; node build.mjs        # UI -> src/AgentsToTabs.App/wwwroot (add --release to minify)
dotnet build AgentsToTabs.sln                           # Debug build; App copies agentstotabs-hook.exe next to itself
.\test\run-tests.cmd                                   # required after each project change, full offline suite with per-file results in .\logs\
dotnet test test/AgentsToTabs.Tests                    # unit + integration tests
.\test\run-tests.cmd -IncludeLive                      # opt-in full suite including installed Claude CLI with a local fake API
.\dev.cmd                                              # sandboxed run: AGENTSTOTABS_DATA=%LOCALAPPDATA%\AgentsToTabs_DEV\data
.\dev_build.cmd                                        # local build -> compiled/Agents_To_Tabs.msi
.\build.cmd                                            # official release (ask the user first)
python tools/make_icon.py                               # regenerate assets/agentstotabs.ico + PNGs
```

The three `.cmd` files run `build/Bootstrap.ps1` -> `build/RepoBuild` (shared with the other projects; master copy in `..\Sanitization\build\RepoBuild`), configured by `build/app.json`. Checks: `build/BuildUi.ps1` (TypeScript check, release bundle, maps removed) and the tests. Build: `dotnet publish` App and Hook self-contained `win-x64` into `obj/publish` → sign (skipped with a warning in dev builds without a certificate) → WiX → `compiled/Agents_To_Tabs.msi` → sign → privacy scan. `compiled\` holds only the MSI. Log: `build.log`. `build.cmd` also needs a clean pushed `main`, `gh` signed in, notes under `## [Unreleased]` in `docs/CHANGELOG.md`, and the code-signing certificate named in `ssl-certificate/thumbprint.txt`.

## Tests

The [offline runner](../tests/README.md) includes the original project and the additional C# and Node tests in the repository's tests folder. Each file's latest report replaces its previous one.

| File | Covers |
|---|---|
| `DomainTests.cs` | TitleDeriver, TabLabels, QueueMachine, Scheduler, Dependencies, UsageEvaluator, ControlLease, PathPolicy, HookPolicy |
| `InfraTests.cs` | LineDiff/Merge3, Db/Protector/BlobStore, Handover build/publish, ConPTY with `cmd.exe` |
| `CoordinatorTests.cs` | Accounts, queue/pause, ownership claim, usage holds, dependencies, handover, transfer/cancel/reclaim, restart persistence, snapshot privacy (`CoordinatorFixture`: temp data root, `StartTimers=false`, sessions created with `start: false`) |
| `AuditRegressionTests.cs` | The 15 checks from the implementation audit kit (all failed on the audited code) |
| `AuditFollowUpTests.cs` | Positive cases for those fixes and checks for the other audit fixes (undo per step, path and encoding safety, rollback, resume rules, account checks, reclaim, notes, peers) |
| `R3RegressionTests.cs` | Third QA round: replaced project folders, transfer rollback and recovery, queue persistence and holds, interrupted restores, capture storage limit, drafts and Notepad++ |
| `ResumeTests.cs` | Pick-up after a Windows restart or power loss, user exit stays paused, pick-up off, exit kinds, sleep does not create unknown deliveries, lease given back after sleep, continue after a dropped connection (max 3/h) |
| `LiveTests.cs` | With explicit approval, `-IncludeLive` runs Claude discovery, headless startup, a permission round trip and an image plus session-name round trip. The real CLI runs in disposable profiles with a dummy key and a local fake Anthropic API on 127.0.0.1. See [the test guide](../tests/README.md) for the focused command. |
| `test/ui/renderer_checks.py` | Headless Edge against the real bundle with a mocked host (see `test/README.md`) |
| `test/ui/editor_checks.mjs` | Node test runner: bundles `web/src/main.ts` in memory with simulated DOM/WebView (draft switching, close, flush, *Removed sessions* restore, `/permissions`) |

Rules: tests use temp folders only, never the user's projects or `~/.claude`, and never send prompts.

## Installer (`installer/Package.wxs`)

Per-user (`Scope="perUser"`), installs to `%LOCALAPPDATA%\Programs\AgentsToTabs`, harvests the publish folder with `<Files>`, Start menu + desktop shortcuts (icon + AppUserModelID), ARP icon, `MajorUpgrade`. ICE38/61/64/91 suppressed (per-user file key paths). Uninstall keeps `%LOCALAPPDATA%\AgentsToTabs`. Verify without installing: `msiexec /a compiled\Agents_To_Tabs.msi /qn TARGETDIR=<scratch folder>`. Install: `msiexec /i compiled\Agents_To_Tabs.msi /passive`.

## Versioning

Never edit versions by hand. `build.cmd` stamps `version.txt` and `Directory.Build.props` (scheme `short`: `YY.M.DDHH.0`; dev builds `0.YY.N.M`, always lower). `Package.wxs` takes `$(Version)`; MSI allows major/minor ≤ 255, so do not switch to `calver`. Dev builds (`0.*`, `DevChannel=yes`) use `MajorUpgrade AllowDowngrades` so they can replace a release; release builds block downgrades with a message. `UpgradeCode` never changes.

## Troubleshooting

- `NETSDK1047 … win-x64` during publish: the App's `CopyHook` target must be skipped when a RuntimeIdentifier is set (already conditioned).
- `'Application' is ambiguous`: WinForms implicit usings are removed in the App csproj; keep it that way.
- Tests leaving locked DB files: call `SqliteConnection.ClearAllPools()` before deleting temp folders (see `TempDir`).
