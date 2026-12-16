# 12 · Build, test and install

## Prerequisites

- Installed app — Windows 11 x64, WebView2 and [Claude Code](03-terminal-and-launch.md). Publish is self-contained.
- Build — .NET 11 SDK 11.0.1xx with Windows Desktop support, Node.js and npm. NuGet supplies WiX v5 (`WixToolset.Sdk/5.0.2`).
- [Offline tests](../tests/README.md) — restored dependencies, Edge, Python 3 and Playwright. Only icon regeneration needs Pillow.
- [Official release](RELEASE.md) — additional signing and CI requirements.

## Commands

From the repository root, run only the needed commands.

```powershell
Push-Location web
try {
    npm ci
    if ($LASTEXITCODE) { throw "npm ci failed" }
    npx tsc --noEmit
    if ($LASTEXITCODE) { throw "TypeScript check failed" }
    node build.mjs  # add --release to minify
    if ($LASTEXITCODE) { throw "Bundle failed" }
} finally {
    Pop-Location
}
dotnet build AgentsToTabs.sln                           # Debug build; App copies agentstotabs-hook.exe next to itself
.\test\run-tests.cmd                                   # required after each project change, full offline suite with per-file results in .\logs\
dotnet test test/AgentsToTabs.Tests                    # unit + integration tests
.\dev.cmd                                              # sandboxed run: AGENTSTOTABS_DATA=%LOCALAPPDATA%\AgentsToTabs_DEV\data
.\dev_build.cmd                                        # local build -> compiled/Agents_To_Tabs.msi
python tools/make_icon.py                               # regenerate assets/agentstotabs.ico + PNGs
```

`dev.cmd` and `dev_build.cmd` directly invoke `build/Bootstrap.ps1` -> `build/RepoBuild` (shared with the other projects; master copy in `..\Sanitization\build\RepoBuild`), configured by `build/app.json`. Checks: `build/BuildUi.ps1` (TypeScript check, release bundle, maps removed) and the tests. Build: `dotnet publish` App and Hook self-contained `win-x64` into `obj/publish` → sign (skipped with a warning in dev builds without a certificate) → WiX → `compiled/Agents_To_Tabs.msi` → sign → privacy scan. `compiled\` holds only the MSI. Log: `build.log`.

## Tests

The [offline runner](../tests/README.md) includes the original project and the additional C# and Node tests in the repository's tests folder. Each file's latest report replaces its previous one.

| File | Covers |
|---|---|
| `DomainTests.cs` | TitleDeriver, TabLabels, QueueMachine, Scheduler, Dependencies, UsageEvaluator, ControlLease, PathPolicy, HookPolicy |
| `InfraTests.cs` | LineDiff/Merge3, Db/Protector/BlobStore, Handover build/publish, ConPTY with `cmd.exe` |
| `CoordinatorTests.cs` | Accounts, queue/pause, ownership claim, usage holds, dependencies, handover, transfer/cancel/reclaim, restart persistence, snapshot privacy (`CoordinatorFixture`: temp data root, `StartTimers=false`, sessions created with `start: false`) |
| `AuditRegressionTests.cs` | Coordinator and domain regressions. See [test evidence](TRACEABILITY.md). |
| `AuditFollowUpTests.cs` | Positive paths and related safeguards (undo per step, path and encoding safety, rollback, resume rules, account checks, reclaim, notes, peers) |
| `R3RegressionTests.cs` | Replaced project folders, transfer rollback and recovery, queue persistence and holds, interrupted restores, capture storage limit, drafts and Notepad++ |
| `ResumeTests.cs` | Pick-up after a Windows restart or power loss, user exit stays paused, pick-up off, exit kinds, sleep does not create unknown deliveries, lease given back after sleep, continue after a dropped connection (max 3/h) |
| `LiveTests.cs` | With explicit approval, `-IncludeLive` runs Claude discovery, headless startup, a permission round trip and an image plus session-name round trip. The real CLI runs in disposable profiles with a dummy key and a local fake Anthropic API on 127.0.0.1. See [the test guide](../tests/README.md) for the focused command. |
| `test/ui/renderer_checks.py` | Headless Edge against the real bundle with a mocked host (see [runner](../test/README.md)) |
| `test/ui/editor_checks.mjs` | Node test runner: bundles `web/src/main.ts` in memory with simulated DOM/WebView (draft switching, close, flush, Sessions without a removed list, session delete with Ctrl+Z undo, `/permissions`) |

Use temporary folders, isolated from user projects and `~/.claude`. Offline tests use fixtures and simulated hosts. Node simulates the DOM. Edge runs the bundle with a mock bridge. Neither proves desktop integration.

Only with separate explicit approval run `.\test\run-tests.cmd -IncludeLive`. This exercises the installed CLI with synthetic requests against a loopback fake API and no billing. A fake CLI journey, interactive WebView2 checks and clean VM installation are separate [verification tasks](TRACEABILITY.md).

## Installer (`installer/Package.wxs`)

Per-user (`Scope="perUser"`), installs to `%LOCALAPPDATA%\Programs\AgentsToTabs`, harvests the publish folder with `<Files>`, Start menu + desktop shortcuts (icon + AppUserModelID), ARP icon, `MajorUpgrade`. ICE38/61/64/91 suppressed (per-user file key paths). Uninstall keeps `%LOCALAPPDATA%\AgentsToTabs`. Verify without installing: `msiexec /a compiled\Agents_To_Tabs.msi /qn TARGETDIR=<scratch folder>`. Install: `msiexec /i compiled\Agents_To_Tabs.msi /passive`.

## Versioning

Never edit versions by hand. `build.cmd` stamps `version.txt` and `Directory.Build.props` (scheme `short`: `YY.M.DDHH.0`; dev builds `0.YY.N.M`, always lower). `Package.wxs` takes `$(Version)`; MSI allows major/minor ≤ 255, so do not switch to `calver`. Dev builds (`0.*`, `DevChannel=yes`) use `MajorUpgrade AllowDowngrades` so they can replace a release; release builds block downgrades with a message. `UpgradeCode` never changes.

## Troubleshooting

- `NETSDK1047 … win-x64` during publish: the App's `CopyHook` target must be skipped when a RuntimeIdentifier is set (already conditioned).
- `'Application' is ambiguous`: WinForms implicit usings are removed in the App csproj; keep it that way.
- Tests leaving locked DB files: call `SqliteConnection.ClearAllPools()` before deleting temp folders (see `TempDir`).
