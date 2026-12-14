# 12 · Build, test and install

## Prerequisites

.NET SDK 11.0.1xx, Node.js + npm (UI build only), Python 3 + Pillow (only to regenerate icons). WiX v5 comes from NuGet (`WixToolset.Sdk/5.0.2`) — no global install.

## Commands

```powershell
cd web; npm ci; npx tsc --noEmit; node build.mjs        # UI -> src/AgentsToTabs.App/wwwroot (add --release to minify)
dotnet build AgentsToTabs.sln                           # Debug build; App copies agentstotabs-hook.exe next to itself
dotnet test tests/AgentsToTabs.Tests                    # unit + integration tests
$env:AGENTSTOTABS_LIVE=1; dotnet test tests/AgentsToTabs.Tests --filter LiveTests   # real claude, isolated temp profile, sends nothing
.\dev.cmd                                              # sandboxed run: AGENTSTOTABS_DATA=%LOCALAPPDATA%\AgentsToTabs_DEV\data
.\dev_build.cmd                                        # local build -> compiled/Agents_To_Tabs.msi
.\build.cmd                                            # official release (ask the user first)
python tools/make_icon.py                               # regenerate assets/agentstotabs.ico + PNGs
```

The three `.cmd` files run `build/Bootstrap.ps1` -> `build/RepoBuild` (shared with the other projects; master copy in `..\Sanitization\build\RepoBuild`), configured by `build/app.json`. Checks: `build/BuildUi.ps1` (TypeScript check, release bundle, maps removed) and the tests. Build: `dotnet publish` App and Hook self-contained `win-x64` into `obj/publish` → sign (skipped with a warning in dev builds without a certificate) → WiX → `compiled/Agents_To_Tabs.msi` → sign → privacy scan. `compiled\` holds only the MSI. Log: `build.log`. `build.cmd` also needs a clean pushed `main`, `gh` signed in, notes under `## [Unreleased]` in `docs/CHANGELOG.md`, and the code-signing certificate named in `ssl-certificate/thumbprint.txt`.

## Tests (`tests/AgentsToTabs.Tests`)

| File | Covers |
|---|---|
| `DomainTests.cs` | TitleDeriver, TabLabels, QueueMachine, Scheduler, Dependencies, UsageEvaluator, ControlLease, PathPolicy, HookPolicy |
| `InfraTests.cs` | LineDiff/Merge3, Db/Protector/BlobStore, Handover build/publish, ConPTY with `cmd.exe` |
| `CoordinatorTests.cs` | Accounts, queue/pause, ownership claim, usage holds, dependencies, handover, transfer/cancel/reclaim, restart persistence, snapshot privacy (`CoordinatorFixture`: temp data root, `StartTimers=false`, sessions created with `start: false`) |
| `LiveTests.cs` | Opt-in (`AGENTSTOTABS_LIVE=1`): Claude discovery and a real launch in an isolated profile |

Rules: tests use temp folders only, never the user's projects or `~/.claude`, and never send prompts.

## Installer (`installer/Package.wxs`)

Per-user (`Scope="perUser"`), installs to `%LOCALAPPDATA%\Programs\AgentsToTabs`, harvests the publish folder with `<Files>`, Start menu + desktop shortcuts (icon + AppUserModelID), ARP icon, `MajorUpgrade`. ICE38/61/64/91 suppressed (per-user file key paths). Uninstall keeps `%LOCALAPPDATA%\AgentsToTabs`. Verify without installing: `msiexec /a compiled\Agents_To_Tabs.msi /qn TARGETDIR=<scratch folder>`. Install: `msiexec /i compiled\Agents_To_Tabs.msi /passive`.

## Versioning

Never edit versions by hand. `build.cmd` stamps `version.txt` and `Directory.Build.props` (scheme `short`: `YY.M.DDHH.0`; dev builds `0.YY.N.M`, always lower). `Package.wxs` takes `$(Version)`; MSI allows major/minor ≤ 255, so do not switch to `calver`. `MajorUpgrade AllowDowngrades` lets a dev build replace a release. `UpgradeCode` never changes.

## Troubleshooting

- `NETSDK1047 … win-x64` during publish: the App's `CopyHook` target must be skipped when a RuntimeIdentifier is set (already conditioned).
- `'Application' is ambiguous`: WinForms implicit usings are removed in the App csproj; keep it that way.
- Tests leaving locked DB files: call `SqliteConnection.ClearAllPools()` before deleting temp folders (see `TempDir`).
