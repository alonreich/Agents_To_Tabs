# Agents To Tabs tests

| Suite | Location | What it covers |
|---|---|---|
| Core (xUnit) | `test\AgentsToTabs.Tests\` | Domain rules, storage, coordinator flows, snapshot privacy. `AuditRegressionTests` holds the 15 checks from the implementation audit kit (all failed on the audited code); `AuditFollowUpTests` holds the matching positive cases and the checks added with the fixes. `R3RegressionTests` holds one check per defect of the third QA round (folder identity, transfer rollback, queue, restore, capture limits, drafts). `LiveTests` are reported as skipped unless `AGENTSTOTABS_LIVE=1`. |
| Editor checks | `test\ui\editor_checks.mjs` | Node's test runner on the bundled `web/src/main.ts` with simulated DOM and WebView messages: draft switching and closing keep typed text, failed saves block flush acknowledgement, restoring another account's removed session, `/permissions` in simple view. |
| Renderer checks | `test\ui\renderer_checks.py` | The real bundled page in headless Edge with a mocked host: weekly label, newest change reachable with 401 changes, note and checkbox kept across a refresh, Send/Queue visible at 1200×800, 800×580 and 560×420, host tab selection adopted, no tab change behind an open dialog. |

A failing audit regression marks a still-open defect. Its assertion states the intended behavior: fix the cause, never weaken, skip or delete it.

## Run after each project change

Run `.\test\run-tests.cmd` from the repository root. Both entry points use [the complete offline suite](../tests/README.md) including the tests in `tests/`, the original xUnit project, TypeScript, the local web build, Node and the renderer. With explicit approval, add `-IncludeLive` to exercise the installed Claude CLI against the local test server.

The renderer uses the dedicated Edge test profile under `%LOCALAPPDATA%\AgentsToTabs_TestBrowserProfile`. Keep that profile between runs to avoid repeated first-run checks by Windows. It is separate from the app and personal browser profiles.

## Results

Each test file gets one current transcript at `logs/<file-stem>/result.log`. Renderer screenshots and JSON go under `logs/renderer_checks/`. The next run replaces that file's results. The shared runner serializes agent runs. See [the runner guide](../tests/README.md) for prerequisites and focused commands.
