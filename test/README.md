# Agents To Tabs tests

| Suite | Location | What it covers |
|---|---|---|
| Core (xUnit) | `test\AgentsToTabs.Tests\` | Domain rules, storage, coordinator flows, snapshot privacy. `AuditRegressionTests` holds the 15 checks from the implementation audit kit (all failed on the audited code); `AuditFollowUpTests` holds the matching positive cases and the checks added with the fixes. `R3RegressionTests` holds one check per defect of the third QA round (folder identity, transfer rollback, queue, restore, capture limits, drafts). `LiveTests` are reported as skipped unless `AGENTSTOTABS_LIVE=1`. |
| Editor checks | `test\ui\editor_checks.mjs` | Node's test runner on the bundled `web/src/main.ts` with simulated DOM and WebView messages: draft switching and closing keep typed text, failed saves block flush acknowledgement, restoring another account's removed session, `/permissions` in simple view. |
| Renderer checks | `test\ui\renderer_checks.py` | The real bundled page in headless Edge with a mocked host: weekly label, newest change reachable with 401 changes, note and checkbox kept across a refresh, Send/Queue visible at 1200×800, 800×580 and 560×420, host tab selection adopted, no tab change behind an open dialog. |

A failing audit regression marks a still-open defect. Its assertion states the intended behavior: fix the cause, never weaken, skip or delete it.

## Run

```powershell
.\test\run-tests.cmd                      # all suites, Debug
.\test\run-tests.cmd -Configuration Release
.\test\run-tests.cmd -SkipUi              # core suite only (no renderer or editor checks)
.\test\run-tests.ps1 -Filter "FullyQualifiedName~AuditRegressionTests|FullyQualifiedName~AuditFollowUpTests"
dotnet test test\AgentsToTabs.Tests        # core suite only, no transcript
```

`dev_build.cmd` and `build.cmd` run the core suite before building. The renderer checks need Python with Playwright and Microsoft Edge; `run-tests` builds the UI first (`build\BuildUi.ps1`). Edge runs with one reused profile, `%LOCALAPPDATA%\AgentsToTabs_TestBrowserProfile`: a fresh profile makes Edge check for a blank Windows password, which Windows logs as a failed sign-in (event 4625) and counts toward account lockout.

## Output: `.\logs\` (git-ignored, latest run only)

| File | Content |
|---|---|
| `AgentsToTabs.Tests_<yyyy-MM-dd_HH-mm-ss>.html` | Every core test with its outcome. |
| `<Suite>_<yyyy-MM-dd_HH-mm-ss>.log` | Console transcript with START/END times (only via `run-tests`). |
| `RendererChecks_<yyyy-MM-dd_HH-mm-ss>\` | `ui-results.json` and screenshots of the small-window layouts. |

Right before a suite runs, its previous files are deleted, so the folder always holds exactly one run per suite. The rule lives in `test\TestLogs.props`, imported through `test\Directory.Build.props`; passing `--logger` or `--results-directory` on the command line overrides it.
