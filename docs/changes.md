# Technical Changes Log

Technical changes only, under `## [Unreleased]`. `build.cmd` stamps that section with the release version. User-facing impact goes to [CHANGELOG.md](CHANGELOG.md).

## [Unreleased]

### Restart pick-up, sleep, sign-in and UI simplification
- Core: `Coordinator.Resume.cs` (exit kinds in `ui/exit-kind`, `LastExitByUser`, `PrepareForSystemShutdown`, `EnqueueContinueLocked`, `CheckForSleepLocked` via `Environment.TickCount64` gap > 30 s → `ResumedAfterPauseLocked` shifts `DispatchAttemptAt` and touches leases, connectivity failures enqueue `ContinueAfterNetworkText` ≤ 3/h). `RecoverAfterRestart` picks up after a system stop when `AppSettings.ResumeAfterWindowsRestart` (default true): no `restart` hold, continue prompt at queue front, tabs kept even with `RestoreTabs` off, info notice. `ShutdownAsync` writes `exit-kind = user`. `ControlLease`: `LastControllerViewId`, `Heartbeat` returns true when it gives control back after expiry, `Touch`. `SignInSession.Pump` reads blocks and emits a partial line after 300 ms (`PartialLineWait`). `(s)` plurals replaced by `Coordinator.Plural`.
- Host: `App.SessionEnding` → `PrepareForSystemShutdown`, `SystemEnding` guard in `ExitCompletely`/`OnClosing`; `ApplyRunningRegistration` keeps the HKCU Run entry while pick-up or Start with Windows is on and a user exit resets it to Start with Windows; `RegisterApplicationRestart("--startup")`; `--startup` continues when the last exit was not by the user. `MainWindow.OnClosing` posts `ExitCompletely` via `BeginInvoke` (fixes "Cannot set Visibility … while a Window is closing").
- UI: `plural()` in `dom.ts`; title row without `.m-title` (state with "Starting…", folder, model); grouped `tabMenuItems`; finder search-first with toggled `.finder-new` and `confirmOtherAccount`; start screen `fillRecent`; `editStat`/`lineDelta` on tool cards; card button labels and `.note-text`; one-row `.side-head`; `openSignIn` rewritten (radio choices, steps, status, 4 s `accounts.authStatus` poll, reopen link, collapsed log); account cards single column; settings `infoBtn` and hidden `.help[id]`; new `resumeAfterWindowsRestart` row. Tests: `ResumeTests` (10), `SignInPromptWithoutANewLineIsShownBeforeTheCodeIsSent`, renderer checks UX1-UX10, XACC, SIGNIN additions; AUD1/AUD6/Handover checks follow the new menu and tab rename.

### Settings audit (SET1-SET26)
- `openSettings` rewritten: `check`/`num`/`select` rows with `for`/`aria-describedby` help, `select.onPick` veto (Turbo default → `confirmTurbo`), dependent rows disabled, `show(name, focus)` refreshes in place (keeps scroll, refocuses by `data-fk`/`data-setting`, falls back to the heading), `refresh()` re-reads `state`, search box with debounced cross-section filter, `lastSettingsSection`, `SECTION_ALIAS` (History/Data → Storage), Storage merges History and Data with `.danger-zone`, Advanced `<details>` in General, idle switch and retention as selects, Restore default list for `excludePatterns`, `openReplaceKey` + `revealButton`. New Turbo confirm for tab menu New session here. Main Esc clears a non-empty `input[type=search]` first. Host: `ChangeCapture` takes `Func<AppSettings>` (live exclusions/retention), `Coordinator.ResetAllSettings`, `ExportSettingsJson`/`ImportSettingsJson` (`format: agentstotabs-settings-1`, machine settings excluded, clamped via `UpdateSettings`), `ReplaceApiKey`; bridge `settings.resetAll` (native confirm), `settings.export`, `settings.import` (256 KB cap), `accounts.setKey`; `settings.reset` refuses host-only settings. Removed unused `ScreenReader` and `UsageRefreshSeconds`. Tests: 4 core tests, renderer checks SET1-SET26.

### UI/UX audit 2 (AUD1-AUD13)
- Global Esc stop skips open `.cm-tooltip-autocomplete`, visible `.sel-bar` and focused INPUT/TEXTAREA/SELECT; `num()` refuses empty input and clamps with a toast, retention max 168; `UpdateSettings` clamps thresholds, stagger, starts, idle switch, font size; Finder menu uses `openMenu(input, entries, {x,y})` (+Shift+F10, Undo via `toastAction` → `reopenMission`), `openMenu` keeps `aria-expanded` on comboboxes; `--panel` removed (copy button, selection bar use `--btn`/`--btn-fg`/`--btn-line`); `tabMenuItems` Priority… / Wait for another tab… sub-menus; shortcut sheet adds F2, F12, Ctrl+Shift+C, Shift+F10, splitter keys; settings nav `aria-current`; usage age "Updated … / Old"; ask outcomes Denied/Answered/Skipped; Enter in the model name; theme button always shown. Tests: `NumericSettingsAreKeptInsideTheirRanges`, renderer checks AUD1-AUD13. AUD5 (allow for session) not done: Project mode denies instead of asking and Restricted ignores grants.

### Copy, images, live changes, names, account wizard
- `copy.ts` (`installCopy`: global context menu via `openMenu(.., at)`, selection bar, Ctrl+Shift+C, `copyButton`, `conversationText`), bridge `clipboard.read`, `clipboard.readImage`. Images: `Coordinator.Attachments.cs`, `QueueItem.Attachments`, `ITerminal.SubmitPrompt(text, images, ..)`, `StreamWorker.UserMessage(text, images)`, `SlimImages`, bridge `attach.add`, `submit.attachments`; `attachments\` added to `LooksLikeAppRoot`. Live changes: `DiffWindow(live, beside)`, `LiveFor`, bridge `liveChanges`, `closeWindow`, `diffpage.ts` `live=1`; `View.ChangesOpen` defaults to false. Names: `--name`, `rename_session`, `ExternalSessions.CustomTitle`, `ExternalSession.Title`, `SyncTitleFromClaude`, `Mission.ClaudeTitle`, `RenameAccount` + bridge `accounts.rename`, tab title line + `renameTab` (double-click on the tab bar, F2), `activate` no longer re-renders the active tab. Wizard: `openAddAccount` rewritten, `aliasEditor`. App slash commands `/rename /resume /config /permissions /accounts /diff`. Tests: 8 `HeadlessTests`, live image + name round trip, 17 renderer checks.

### Headless structured mode (2)
- Sign-in: `Coordinator.SignIn.cs` (`SignInSession`, `auth login`/`auth status --json`, bridge `accounts.signin|signinInput|signinCancel|authStatus|signinLines`, `signin`/`signinEnd` messages; ExistingLogin and API-key accounts refused). Model: `Mission.Model`, `--model`, `SetModel` + `set_model`, bridge `setModel`, snapshot `modelChoice`. Context %: `get_context_usage` after each `result`. UI: `openSignIn`, model picker, `/model` `/login` handled locally, `@codemirror/autocomplete` slash suggestions, Esc stops. Queue wording no longer mentions the terminal. Tests: 5 more `HeadlessTests`, live permission round trip against a local fake API, renderer checks SLASH/ESC/SIGNIN.

### Headless structured mode
- Claude Code runs headless: `StreamWorker` (ITerminal + `IStructuredSession`) over `PipeProcess` (redirected stdio, `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`, suspended, kill-on-close job, `CREATE_NO_WINDOW`) with `--print --input-format/--output-format stream-json --verbose --include-partial-messages --replay-user-messages --permission-prompt-tool stdio`; `initialize` → `app_init`; `stream_event` lines dropped from the 8 MB buffer once the full message arrives; stdout lines reuse the `out`/`snapshot`/`since` channel. `Coordinator.Stream.cs`: `can_use_tool` → `Run.PendingAsk` + `AwaitingInput`, `AnswerAsk` (lease-validated, bridge `answer`), `control_cancel_request`, unsupported requests refused; `result` → cost, context %, turn end when no hook ended it (`ResultsSeen`/`TurnEndsSeen`); `rate_limit_event` → usage (`Source=stream`). `ConversationHistory`/bridge `history` reads the transcript read-only. UI: `chat.ts` `ChatView` replaces xterm (`terminal.ts` unused): safe DOM Markdown, tool cards with results/diffs, permission and AskUserQuestion cards, dividers, working indicator; snapshot `askId`/`model`. Tests: `HeadlessTests` (11), live test now checks stream mode, renderer checks 23/R2-18 rewritten for chat plus CHAT checks.

### Composer redesign
- `PromptEditor` is a one-line auto-growing composer (`.composer`, `.composer-box`; cm-scroller max min(40vh, 360px)); `Prec.highest` keymap: Enter/Mod-Enter send, Shift-Enter newline; removed line numbers, active-line highlight, `indentWithTab`, the position footer and the editor splitter (`editorHeight` layout no longer set by the UI); draft tools moved to a ⋯ `openMenu`; status shown only for problems; Send disabled while empty; `canSend` labels are Send/Queue/Mirror. Renderer checks: R2-43 now checks the composer can grow to the needed lines; COMPOSER checks one-line start, growth and Enter send; UX7 uses the changes splitter.

### UI/UX audit fixes (UX1-UX26)
- Bridge flushes drafts before `accounts.switch`/switching `finder.open`; handover notes and Settings › Data use `dirty`/confirm modals; `modal()` blurs the focused field before close; every ignored `ok:false` now toasts a failure; `showToast`/`autoDismiss` moved to `dom.ts` for the diff page; `tabMenuItems()` shared by More ▾ and tab right-click; `saveCheckpoint()` exported (Ctrl+Shift+S); queue ⤒/↑/↓ via `moveQueued`; `queueStateLabel()`; keyboard splitters; menu focus return by `data-fk`; account menu arrow keys; `--field-line`/`--tab-fg` tokens, 24 px icon targets; queue room via `:has()`; drawer placed under the header; wording: Handover…, Autosaved, Undo whole file, Undo the partial restore, plain mode names, shorter Settings labels. Renderer checks UX1-UX26 added.

### R2 audit, ninth increment (R2-06, R2-43 to R2-50)
- R2-06: `Domain/RequestSchema` (required string ids per request, checked before `Handle`); bridge drops replies whose request began under another account (`stale: true`).
- R2-43/44: `.editor` min-height 144 px (120 px under 500 px height), `.ed-host` min 170 px; renderer checks for readable lines (computed line height and padding) and horizontal overflow at three sizes.
- R2-45: `NavigateSuggestion` only for missions with no holds after release; `busyReason` adds hidden, unfocused, menus and resizing; suggestion no longer auto-expires.
- R2-46: removed unused `AppSettings.EditorTheme`; `DraftCheckpointSeconds` drives the editor debounce (`debounce` accepts a delay function); test fails on settings without a consumer.
- R2-47: fallback toast for unknown actions and missing missions (`openMission` with `start:false`).
- R2-48: failed start clears `TurboRunId` and reverts the mode.
- `HistoryStore.ReplaceWithRetry` (up to 6 tries, 25 ms steps) for restores, rollbacks and handover publish: a scanner briefly holding the file no longer fails a multi-file restore.

### R2 audit, eighth increment (R2-40 to R2-42)
- R2-40: `Draft.ProtectedExternalBase`; `WriteExchange` with exclusive staging, link refusal and last-moment hash check; merge base from the stored base; plaintext notice on open; `LaunchExternalEditor` test seam.
- R2-41: `DraftConflictParts` (bridge `draftConflict`), `HasConflictMarkers` checked by `ResolveDraftConflict` and `Submit`; both originals written to `draft_revs`; editor conflict dialog per part with live result and stale detection.
- R2-42: editor save chain with sequence numbers, Retry toast, successor text after Send; host flush (`flushDrafts` / `drafts.flushed`, `Bridge.FlushDraftsAsync`) before exit.

### R2 audit, seventh increment (R2-33, R2-35 to R2-39)
- R2-33: `FileReservation.Started`, `WriteEvidence.Started`; `Attribute` and `ConfirmRecent` ignore changes observed before the intent; new kind `external`; UI badges "outside" and "not recorded".
- R2-35: `ResolveFileLink` follows renames, strips brackets/quotes; `FileLinkResult.NewestInProject` stops false "latest".
- R2-36: `HistoryStore.Page` with `before`/`after` cursors; bridge `changes` returns `{ items, more }`; `sessionChanges` unlimited; Changes panel keeps pages and the scroll anchor.
- R2-37: tests for split line selection, BOM and three-file named checkpoints.
- R2-38: `ApplyJournaled`, `RestoreJournal`/`RestoreStep` (journal kind `restore`), `ReconcileRestores`, `ResolveInterruptedRestore` (bridge `restore.recover`, notice action `restore-recover:`), `HistoryStore.ProposedBytes` / `WriteAtomic`.
- R2-39: `Retention.Inventory` / `StorageItem` with protected flag, `ProtectedBytes`; budget over removable data; diagnostics cleanup; settings show kept vs removable.

### R2 audit, sixth increment (R2-28 to R2-32)
- R2-28: `HandoverInput.Branch/Commit/HasGit`, `HandoverMission.StartCommit/Unknowns/Blockers`; `Mission.StartCommit` recorded after launch; `HandoverDocument.Redact`; `HandoverPlan.Continuations` per selected mission.
- R2-29: `PlanEntry` (fingerprints, binding, receiver, committing flag), `MissionFingerprint`, `PlanBinding`, `PlanDrift`, `PlanLifetime` = 15 min; publish and commit return `reviewAgain` on drift; cancel/reclaim refused while committing.
- R2-30: in-place `HandoverDocument.Build` with `Segments`, `MarkerProblem`, `MergeInsertions`, `SectionConflict`; `handover-base` docs; bridge `choices` on `handover.prepare` / `transfer.prepare`; dialog conflict picker.
- R2-31: `TransferRecord.NewFileHash/BackupDir/Recovered`; stages `prepared` → `publishing` → `published` → `committed`; `ReconcileTransfers` covers all non-terminal stages (`aborted` / `review` / `committed`); `FailTransferAt` test seam.
- R2-32: `DeliverCard` reopens/focuses the recipient tab, returns `viewId`, specific stale reasons and keeps edited text; UI writes the clipboard first and waits for the tab before loading the draft.

### R2 audit, fifth increment (R2-22 to R2-27)
- R2-22: `UsageObservation.FiveHourSeenAt` / `WeeklySeenAt`; inherited metrics keep their own time; `UsageEvaluator` clears a decision or verifies exhaustion only with a metric reading after the reset/creation; snapshot `usage.fiveHourAt` / `weeklyAt`.
- R2-23: snapshot `accounts[].billingScope` (`unverified` / `verified` / `shared`); tests for shared, distinct and unverified profiles.
- R2-24: `Domain/Refusals.cs` (`RefusalKind`, `Classify`, `Backoff`, `Explain`), `ProviderBlock` persisted as `provider-block`, hold `provider-refused`, `BlockProviderLocked` / `ReleaseProviderBlockLocked` / `ExpireProviderBlocksLocked` (tick), `RecheckProvider` (bridge `provider.recheck`, notice action `recheck-provider:`); snapshot `usage.providerBlock`.
- R2-25: boundary tests at 94.9/95 % with 119/120 min, 97.9/98 %, 100 %, unknown reset; snapshot `usage.affectedProjects` with background tabs.
- R2-26: `Account.ConfirmedPrincipal`, `PreviousEmail`, `IdentityRevision`; returning to the confirmed principal releases the `billing` hold; `ConfirmBilling(accountId, revision)` returns `OpResult` and refuses a stale revision; new missions inherit the hold on tick.
- R2-27: `PlanRemoval` (bridge `accounts.removalPlan`), `ReleaseProject` (bridge `projects.release`); `RemoveAccount` archives sessions, cancels queued prompts and deletes the account in one transaction; removal dialog lists blockers and per-project Release / Transfer.

### R2 audit, fourth increment (R2-15 to R2-20)
- R2-15: auto-start limited by `MaxConcurrentStarts` minus opening runs; `_autoStartAttempts` holds failures and next try (`AutoStartBackoff`, `AutoStartMaxFailures` = 3); `RetryStart` (bridge `retryStart`, notice action `retry-start:`).
- R2-16: `TrimEvidence` runs on every tick (renewal); `ReleaseReservation` needs the matching `tool_use_id`; writes reserved in sorted order.
- R2-17: `Terminal/ProcessTable.cs`; `CoordinatorOptions.ForeignClaudeProcesses`; `ExternalActivityFor` (`active` / `uncertain` / `closed`), `ConfirmExternalClosed` (bridge `external.confirmClosed`), `Mission.ExternalClosedConfirmedAt`; snapshot `externalState`; `ResumeExternal` refuses while another claude.exe runs.
- R2-18: renderer checks for split UTF-8 and run replacement (no code change needed).
- R2-19: `MarkComplete(..., overrideActive)` returns `needsOverride` with affected tabs; UI dialog "Complete anyway"; `DependencyLink.ArtifactBaseline`.
- R2-20: `Dependencies.Remap`, `Dependencies.LeftBehind` condition; transfer no longer uses the Review hold for dependencies.
- Tests: fixture `ForeignClaude`; `F25_AutoStartFailureIsVisibleNotSilent` and `LeftBehindBlockerKeepsReceivedSessionInReview` now assert the stricter behavior.

### R2 audit, third increment (R2-11 to R2-14)
- R2-11: `Domain/PromptPayload.cs` (`Canonical`, `SameAsReceived`) used by `TerminalWorker.SubmitPrompt` and `OnUserPromptSubmit`; `OnTurnEnd` ignores a `session_id` from another conversation.
- R2-12: removed the 6 s `Task.Run`; `Coordinator.StopConfirmWait`, `StillStopping(run)`, `Run.StillStoppingAnnounced` (tick); snapshot `stillStopping`; UI Wait / Claude has stopped / Force stop (`stopProcess`).
- R2-13: `ITerminal.SubmitPrompt(text, safeToEnter)` returns whether Enter was sent; `SafeToEnterLocked`; withheld Enter → `DeliveryUncertain` + hold, event `dispatch-enter-withheld`.
- R2-14: `Mission.StopEditDraftId` / `StopEditQueueId`; `Submit` gives priority only to that draft; `ResumeAfterStopEdit`, `CancelCorrection` (bridge `stopEdit.resume`, `stopEdit.cancel`); `ResumeQueue` no longer clears `stop-edit`; snapshot `stopEdit`.

### R2 audit, second increment (R2-10, R2-34)
- R2-10: `Domain/GrantLifetime.cs` (scopes `once`, `session`, `tomorrow`, `persistent`, legacy `timed`); `Grant.RunIds`, `UsedBy`, `UsedRunId`; `CoordinatorOptions.TimeZone`; `PolicyContext.WithGrant`; once grants consumed in `OnPreToolUse` only when needed; `PruneGrantsLocked` on tick, run exit and launch; snapshot `grants[].until`; dialog offers the four scopes (no Once for folders).
- R2-34: `Coordinator.Restore.cs` (`RestoreChange`, `BuildRestoreSet`, `ApplyRestoreSet`, `BeginRestore` / `EndRestore`, `RestoreLocks`), moved from `Bridge`; `ApplyCheckpoint` uses the same lock; pre-tool denies writes to a file being restored. `DiffWindow` bridge has `BoundMissionId` / `BoundViewId`, and its mutations go through `MutationProblem`.
- Test fixture takes a time zone (default UTC).

### R2 audit, first increment (R2-04, R2-05, R2-21, part of R2-06)
- R2-04: `Reclaim` validates through `ReclaimProblem` (only the source account, only while the destination still owns it at `TransferRecord.CommittedGeneration`), re-checks owner and generation after stopping destination runs, and always clears `Project.Grants`.
- R2-06: `AddGrant` / `RevokeGrant` take the acting account; the bridge passes it, so only the current owner changes access.
- R2-05: `Coordinator.MissionMutations` plus `MissionOf` / `MutationProblem` replace the bridge `ControllerOnly` tables. Stopped missions keep one controller view (`OpenViewLocked`, `TakeControl`, run exit); `ViewIsControllerLocked` feeds the snapshot. `CloseView(..., "stop")` from a mirror only closes the tab. UI: `setViewResolver` adds the view id to mission calls; `PromptEditor.setMirror` makes the editor read-only.
- R2-21: `Domain/CostLedger.cs` (`CostSegment` per run, stored in table `cost`), `RecordCostLocked`, `CostFor`; snapshot `usage.cost` has session, project and 7-day totals.

### Implementation audit, second batch (03, 09, 10, 11, 19, 20, 23, 25, 28, 30, 34, 37, 38, 40, 46, 47, 49, 51, 53, 54, 56)
- Renderer checks reuse one Edge profile (`%LOCALAPPDATA%\AgentsToTabs_TestBrowserProfile`, `launch_persistent_context`). Each fresh profile ran Edge's blank-password check, logging a failed Windows sign-in (4625) per run.
- Test seams: `ITerminal` (`TerminalWorker` implements it), `CoordinatorOptions.TerminalFactory`, `HookForTests`/`StatusForTests`, `GateForTests`; `CoordinatorFixture(terminal)`. New `AuditRemainingTests` (41 tests) and renderer checks "23".
- 03: `WriteEvidence.AfterHash`; `Attribute(..., newHash)` confirms only a completed write whose after-hash equals the captured hash; `HistoryStore.ConfirmRecent`; pre-tool and failed writes are not evidence.
- 09: `GitRemotes` reads `.git/config`; `HookPolicy.CheckGit` (remote edits refused, push needs a send grant for the canonical remote or host, fetch from configured remotes); network direction detection, redirects refused when sending; `AddGrant` validates kind, direction and target.
- 10/47: `ProtectionProblem(mode)` gates StartRun and readiness; `ProtectionVerified`/`StatusObserved`/`IdentityVerified`; `Mission.TurboLaunchApproved`; SetMode reports the effective mode and reverts Turbo on a failed restart. `ClaudeLocator.Compare` returns -1 for unparsable versions.
- 11: reservations no longer depend on Busy, carry `ToolUseId`, become `Uncertain` on crash, are renewed for busy runs and released per tool use.
- 19/20: delivery needs exact normalized text, same run and conversation; an unrelated prompt during a pending dispatch makes it `DeliveryUncertain` instead of orphaning it; `QueueState.ResultUnknown`; Stop sets `StopUnconfirmed` immediately, cleared by a turn-end event or `ConfirmStopped` (refused while the prompt line is dirty); dispatch rechecks under `Run.InputLock`.
- 23: output batches carry `first`/`lens`; renderer buffers while attaching, skips duplicates, queues output during `since` resync, resets and shows one marker on eviction.
- 25: Tick auto-starts missions with approved work (`AutoStart`, retry after 2 min, ManualPause + notice on failure); transfer opens a tab for each received session; `OpenMission`/`OpenView` report launch failures.
- 28: `SameIdentity`, shared `RecordUsage`, sibling usage answers; identity change sets `Account.IdentityChangedAt`, Billing hold, clears usage.
- 30: `Mission.Notes` (`HandoverNotes`), `handover.notes` route; handover uses full goal (4000) and queued text (1500), changes outside the session to preserve, verification commands from `posttool` events (redacted command now logged); `ContinuationPrompt(missionIds)`.
- 34: `ExternalSessions.Ownership`/`Quiet`; `ResumeExternal(asCopy)` forks with `--fork-session` and a new session id.
- 37: verified exchange writes advance the base hash; reattach and reconcile on start; UTF-16/strict UTF-8 decoding; deletion detaches; conflicts keep both originals.
- 38: `Retention.Breakdown()` (all categories), `TryReserve` write-time ceiling with capture gaps, usage expiry 7 days, old deliberate draft revisions (latest kept), handover backups, idle-project manifest bases released under pressure; storage route returns `parts` and `captureStopped`.
- 40: `Coordinator.ResolveFileLink` (moved from Bridge) returns a chooser when several versions exist.
- 46: one Turbo notice per tool use, redacted detail, file action.
- 49: `ClaudeReadiness` (checking/missing/unverified/incompatible/ready) in the snapshot; `onboarding.complete` refused until ready; `SignInState` per account; `ApiKeyProblem`; `components` runs off the UI thread.
- 51: `AppPaths.EnsureCreated` returns a problem when the root cannot be made private (`StorageNotPrivateException`); `instance.lock` (`InstanceLockedException`) across logon sessions; startup offers another folder (`AgentsToTabs.location`), silent at sign-in.
- 53: `RestoreTabs=false` moves tabs to the closed stack at start; idle navigation switches after `IdleNavigateSeconds` of quiet with Go now/Stay here; `Editor.applySettings`; priority help in the chooser and the tab menu.
- 54: `Coordinator.Instructions` (`instructions` route) lists profile/project/rules files with detected/pending/confirmed loaded/excluded/not loaded/unknown, reads `claudeMdExcludes` read-only.
- 56: `Coordinator.Checkpoints` (create/list/preview/apply, retention-bound blobs), line and whole-file restore previews, paged prompt sets.

### Implementation audit fixes (03-Implementation-Audit)
- History: `PreviewRestoreSet` reverses each confirmed step newest-first with `Merge3.Revert` and blocks on overlap, missing before-image or rename; `PreviewRestore` refuses modify/delete without `OldHash`, renames, non-UTF-8 text and paths outside the root or through reparse points (`HistoryStore.SafeTarget`). `ApplyRestore` keeps the BOM and stages to a unique `FileMode.CreateNew` file. `restoreSet.apply` checks the full hash set and rolls back finished files with `RevertRestore` on failure.
- Recovery: `RecoverySummary` holds counts only and is computed per account (`RecoveryFor`); `ResumeEligible(account, missionIds?)` clears restart holds only; new `ResumeAll` (tray) clears manual + restart holds.
- Queue: `QueueItem.DraftId`; `Submit` returns the original receipt for a consumed draft, refuses drafts of other missions and unsaved text; new `RestoreQueued` (undo of a cancel, 10 min). `QueryClose` treats pending and uncertain items as work.
- Usage: `AnswerUsage(..., decisionId)` answers only `UsageEvaluator.Shown` (week first) and no longer writes `Mission.AutoResumeOnReset`; snapshot sends `kind: "weekly"`; a refusal without reset time clears after a fresh, complete, non-refused reading.
- Dependencies: `Reopen` re-arms dependents (`ConditionRevision`) so the wait returns.
- Ownership: transfer needs a verified destination principal (preview and commit); one preview per project; cancel releases only that preview's holds; commit runs in `Db.InTransaction`, persists the `published` stage and clears grants; dependency text for unselected missions is anonymous and the received mission gets a review hold; only the handing-over account can reclaim. Checkpoint preview warns when the file changed since the last publish.
- Bridge: `Guard` checks every id against the active (or bound) account and requires the controlling view for mutations (`Coordinator.Access.cs`); terminal output, exits, navigation and draft events only for the active account; diff windows receive theme only. Settings patches reject host-only fields and bad enums (validated on a copy); Claude and Notepad++ paths only from host dialogs or the detected list; data removal needs a native confirmation naming the folder.
- `RemoveAccount` of the last account leaves `ActiveAccountId` null; startup ignores a stale saved account.
- Peers: only the current owner's sessions; peer context is skipped when unchanged for that session and includes the activity line. `DeliverCard` is idempotent (`Card.DeliveredDraftId`).
- Watcher error callback ignores events after `Stop` (crashed the test host).
- UI: focus kept across re-renders (`data-fk`), host tab selection adopted, card text/checkbox kept, changes list paged newest-first by id, editor area with its own scrolling region, shortcuts blocked under dialogs, heartbeat for every controlling view, send aborts on failed save, mode as a menu, drawer focus handling, toasts pause on hover/focus, `prefers-reduced-motion`.
- MSI: release builds block downgrades; dev builds (`0.*`) keep `AllowDowngrades`.
- Tests: `test/` (was `tests/`), `TestLogs.props` keeps only the latest results in `logs/`, `run-tests.cmd`, `AuditRegressionTests`, `AuditFollowUpTests`, `test/ui/renderer_checks.py`; live tests report as skipped.

### Build and agent rules
- New shared build system: `dev.cmd`, `dev_build.cmd`, `build.cmd` -> `build/Bootstrap.ps1` -> `build/RepoBuild` (master copy in the Sanitization project), configured by `build/app.json`. Output: one file, `compiled/Agents_To_Tabs.msi`. `build/BuildUi.ps1` runs the TypeScript check and release bundle.
- Version scheme `short` (`YY.M.DDHH.0`, dev `0.YY.N.M`) because MSI versions allow a major/minor of at most 255. `Package.wxs` takes its version from `$(Version)`; `MajorUpgrade AllowDowngrades="yes"` for dev builds so they can replace a release (release builds block downgrades).
- `AGENTSTOTABS_DATA` set (used by `dev.cmd`): single-instance mutex and activation pipe get a data-root suffix, and the HKCU Run entry is never written, so a dev sandbox runs beside an installed copy.
- `AGENTS.md` with the shared order of work, `CLAUDE.md` points to it; `developer_tools\Find_and_Remove_Comments.cmd` and `Sanitize_Check.cmd`; shared git hooks (leak check).
