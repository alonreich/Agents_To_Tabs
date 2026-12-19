# WebView2 bridge

`web/src/bridge.ts` → `src/AgentsToTabs.App/Bridge.cs` → coordinator. Add operations to `RequestSchema`, the handler and the relevant authorization checks together.

## Wire format

- `call(name, args)` posts `{id,name,args}`. `send` uses ID 0 for fire-and-forget. Register events with `on(type, fn)`.
- Validate the virtual host origin and required fields before dispatch. A reply uses `{t:"res", id, ok, error, message, data, resultId}`. When the account changes during a call, discard its data (`stale: true`) except for intentional switches identified by `RequestSchema.SwitchesAccount`.
- Requests that read transcripts, scan sessions, diff or restore files (`history`, `finder.search`, `diff`, `fileVersions`, `sessionChanges`, restore and checkpoint requests) run on a background thread (`await Task.Run`); the reply is posted from the UI thread. Native dialogs stay on the UI thread.
- `openExternal` opens only https links on the default port, without user info, whose host is one of `ExternalLinks.Domains` or a subdomain of one.
- Before switching, `flushDrafts` requests saves from every pane. Reply with `drafts.flushed` and `ok`. A failed save or three-second timeout vetoes the switch.

## Window scope

| Window | Access |
|---|---|
| Main | Active account [snapshot](02-coordinator.md), session controls and account management. `finder.search` spans accounts. `finder.summary` accepts a known kind and ID, never a renderer path. |
| Diff | Names beginning with `diff` plus `fileVersions`, `sessionChanges`, `restorePreview`, `restoreApply`, `markReviewed`, `clipboard.write`, `clipboard.read`, `closeWindow`, `liveChanges`, `state` and `theme` only. State contains theme and reduced motion. No gallery. |

[Sessions](10-web-ui.md#sessions) displays a user note first or a summary from the last 256 KB of transcript (last three reply lines, falling back to the prompt). Confirm before opening another account and flush drafts. See [local visibility](THREAT-MODEL.md).

`Guard` checks owned IDs and change IDs against the active or bound account. `removeWait` accepts a left-behind dependency marker. Mission mutations resolve the target and use `MutationProblem` with the controlling view. A diff mutation requires `BoundMissionId` and uses `BoundViewId` and the bound account. An explicit different mission is rejected. Keep [restore version and hash checks](06-history-and-diff.md) in the coordinator.

These bypass the generic ID guard and rely on handler checks. Window restrictions still apply.

- `finder.open`, `finder.remove`, `finder.summary`, `reclaim`
- `accounts.switch`, `accounts.remove`, `accounts.removalPlan`, `accounts.confirmBilling`
- `state`, `theme`, `drafts.flushed`

## Events

Batch state at 120 ms and output at 16 ms. See [stream replay](03-terminal-and-launch.md) for sequence gaps.

`signin`, `signinEnd`, `state`, `out` (`runId, seq, data` base64), `exit`, `toast`, `navigate` (resumed-tab toast with Go now / Dismiss; switches after a positive idle threshold only when `busyReason()` is null), `change` (reload changes list), `draftChanged`, `flushDrafts` (save every pane, answer `drafts.flushed` with `ok`), `command` (`finder`, `settings`, `activity`, `exiting` from the tray).

## Main request examples

Names handled in `src/AgentsToTabs.App/Bridge.cs` (`Handle` switch), e.g. `submit`, `input`, `resize`, `activate`, `newSession`, `queryClose`, `close`, `stop`, `mode`, `priority`, `waitFor`, `complete`, `drafts`, `saveDraft`, `changes`, `openChange`, `diff`, `restorePreview`, `restoreApply`, `usage.answer`, `handover.*`, `transfer.*`, `reclaim`, `accounts.*`, `settings.*`, `components*`, `cards.*`, `notices.*`.

Spelling and revise: `grammar.projectWords {missionId}` (up to 3000 words from the project's file and folder names, hidden and excluded folders skipped, background thread), `spelling.import` / `spelling.export` (native file dialogs, one word per line, 1 MB import limit), `spelling.clear` (native confirm with counts; clears the dictionary and ignored items), `revise {missionId, text, answers?: [{question, answer}]}` (one-off Claude Code process for the session's account; returns `corrected`, `questions[{question, options[4]}]`, `improved`, `billed`, `account`), `revise.cancel {missionId}` (cancel returns `OpResult.Cancelled`).

Message box assists: `phrases` (repeated learned sentences of the active account, empty when `learnPhrases` is off), `phrases.forget` (native confirm), `recipes`, `recipes.save {text, label?}` (max 50 recipes, 4000 characters) and `recipes.delete {id}`. Git: `ship.preview {missionId}` (branch, changed files, remote, whether `gh` works), `ship.run {missionId, message, push?, pullRequest?}` (native confirm listing the commands; cancel returns `OpResult.Cancelled`; `data.url` is the new pull request), `ship.openPullRequest {missionId}` (opens only the https URL that the host's own `gh pr create` returned for that session), `worktree.remove {missionId}`. `newSession` shows a native Yes/No/Cancel when the folder is a Git repository that already has an open session and *Offer a separate copy* is on (`noCopy: true` skips it). Host commands to the page: `nextNeeds`, `openMission {missionId}`, `newSession {path}`.

For `usage.answer`, bind the response to the [displayed decision](07-usage-scheduling.md#identity-and-freshness) using `decisionId`.

`usage.refresh` takes an accountId and requests subscription usage. The Coordinator verifies the profile, rejects overlapping checks and publishes the result through state. `accounts.openLogin` accepts only an ExistingLogin account and opens the installed CLI after native confirmation.

After settings.export succeeds, settings.openExport accepts the latest opaque export token for this main window. The host opens the folder it recorded during export. The renderer cannot supply a path.

The main window checks startup registration with `settings.startup`. See [reset scope](05-storage-and-security.md#settings-resets) and [update retries](11-desktop-host.md#updateprobecs). Project release requires a native impact preview and matching Coordinator state. Diff theme snapshots include amberWorkspace.

## Settings layout

`settings.layout` stores section, width, height and optional left and top in viewport pixels. The host returns `settingsLayout` and `settingsDefaults` (a default `AppSettings`) in the snapshot. A missing coordinate pair uses the default placement. Dragging and closing save the layout locally. Reopening clamps the dialog to the available space. See [movement and recentering](UI-SETTINGS.md#settings-navigation).
