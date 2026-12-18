# 12 · Build, test and install

## Prerequisites

- Installed app — Windows 11 x64, WebView2 and [Claude Code 2.1.295 or later for setup](03-terminal-and-launch.md#claude-readiness). Publish is self-contained. Check [Claude readiness and feature versions](03-terminal-and-launch.md#claude-readiness).
- Build — .NET 11 SDK 11.0.1xx with Windows Desktop support, Node.js and npm. NuGet supplies WiX v5 (`WixToolset.Sdk/5.0.2`).
- [Offline tests](../tests/README.md) — restored dependencies, Edge, Python 3 and Playwright. Only icon regeneration needs Pillow.
- [Official release](RELEASE.md) — additional signing and CI requirements.

## First offline run

1. Install the listed SDK, Node.js with npm, Microsoft Edge and Python 3. In the Python environment used for testing, run `python -m pip install playwright`. The renderer uses Edge with a mock host.
2. From the repository root run `dotnet restore AgentsToTabs.sln` and `npm --prefix web ci`. Prepare dependencies while package sources are available.
3. Run `.\test\run-tests.cmd` from the root. Check the exit code and `logs/<file-stem>/result.log`. Use the [shared runner guide](../tests/README.md) for focused runs. Live CLI checks need separate approval.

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
- `web/build.mjs` copies `harper.js`'s `harper_wasm_slim_bg.wasm` to `wwwroot/harper.wasm` (about 20 MB) and stubs Node's `fs` in the browser bundle. After changing the target framework, restore the test project once with `-p:DirectoryBuildPropsPath=tests\Offline.props`, since the runner builds with `--no-restore`.

## Tests

The [offline runner](../tests/README.md) includes the original project and the additional C# and Node tests in the repository's tests folder. Each file's latest report replaces its previous one.

See [test files and coverage](VERIFICATION.md#test-files) and [pending journeys](VERIFICATION.md#r2-verification-plan).

Use temporary folders, isolated from user projects and `~/.claude`. Offline tests use fixtures and simulated hosts. Node simulates the DOM. Edge runs the bundle with a mock bridge. Neither proves desktop integration. Renderer checks reuse one Edge profile (`%LOCALAPPDATA%\AgentsToTabs_TestBrowserProfile` with `launch_persistent_context`) to avoid repeated first-run authentication checks.

Only with separate explicit approval run `.\test\run-tests.cmd -IncludeLive`. This exercises the installed CLI with synthetic requests against a loopback fake API and no billing. A fake CLI journey, interactive WebView2 checks and clean VM installation are separate [verification tasks](TRACEABILITY.md). The CLI runs in disposable profiles with a dummy key on 127.0.0.1. Checks cover discovery, headless startup, permissions, images and session names. See the [focused command](../tests/README.md).

## Installer (`installer/Package.wxs`)

Per-user (`Scope="perUser"`), installs to `%LOCALAPPDATA%\Programs\AgentsToTabs`, harvests the publish folder with `<Files>`, Start menu + desktop shortcuts (icon + AppUserModelID), ARP icon, `MajorUpgrade`. ICE38/61/64/91 suppressed (per-user file key paths). Uninstall keeps `%LOCALAPPDATA%\AgentsToTabs`. Verify without installing: `msiexec /a compiled\Agents_To_Tabs.msi /qn TARGETDIR=<scratch folder>`. Install: `msiexec /i compiled\Agents_To_Tabs.msi /passive`.

## Versioning

Never edit versions by hand. `build.cmd` stamps `version.txt` and `Directory.Build.props` (scheme `short`: `YY.M.DDHH.0`; dev builds `0.YY.N.M`, always lower). `Package.wxs` takes `$(Version)`; MSI allows major/minor ≤ 255, so do not switch to `calver`. Dev builds (`0.*`, `DevChannel=yes`) use `MajorUpgrade AllowDowngrades` so they can replace a release; release builds block downgrades with a message. `UpgradeCode` never changes.

## Troubleshooting

- `NETSDK1047 … win-x64` during publish: the App's `CopyHook` target must be skipped when a RuntimeIdentifier is set (already conditioned).
- `'Application' is ambiguous`: WinForms implicit usings are removed in the App csproj; keep it that way.
- Tests leaving locked DB files: call `SqliteConnection.ClearAllPools()` before deleting temp folders (see `TempDir`).
