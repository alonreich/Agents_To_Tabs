# Technical Changes Log

Technical changes only, under `## [Unreleased]`. `build.cmd` stamps that section with the release version. User-facing impact goes to [CHANGELOG.md](CHANGELOG.md).

## [Unreleased]
- Privacy audit: docs/RELEASE.md and docs/12-build-test-install.md gain the private-files and signing notice (`..\Projects_Sensitive_Data\Agents_to_Tabs\`, certificate stays in `Cert:\CurrentUser\My`, `ssl-certificate/thumbprint.txt` readers, fresh-machine setup); stale ignored `artifacts/publish`, `logs/official-build*.txt` and bin/obj folders removed locally.
- Dead code audit: removed unused `LocateProject`, `DraftControlProblem`, `QueueControlProblem`, `IsDeletePending`, `ListClaudeInstalls`, `ConsentSettings`, `Run.SettingsPathCleaned`, `AppPaths.Ledger`, `TerminalWorker.ProcessStartTime`, `ExternalSessions.AdapterVersion`, `Native.CREATE_BREAKAWAY_FROM_JOB`, `Protector.HasKey/DeleteKey`, `HandoverDocument.ParseSections/UserBlocks`, `HistoryStore.LatestConfirmed`, editor `hasImages/setWrap/replaceSelection`, and CSS for `watch`/`high` usage bands, `select.prio`, `button.big`, `.section-reset`.
- Ideas 3, 4: `GitOps` (ArgumentList, no prompts, 120 s timeout), `Coordinator.Git.cs` (`CopyOffer`, `NewSessionInCopy`, `ShipPreview`, `Ship`, `RemoveCopy`), `Mission.WorktreeOf/WorktreeBranch`, setting `OfferOwnCopy`, bridge `ship.preview`/`ship.run`/`worktree.remove` with native confirms, snapshot `git`/`worktree`; `.git` file (worktree) now counts as a repo for StartCommit and handover. AGENTS.md and INDEX project-write rule allow confirmed Git actions. Tests: WorktreeShipTests, renderer SHIP-1/2.
- Ideas 1, 2, 5–10: `assist.ts` (phrase ghost, Harper grammar via `harper.wasm`, CSP `wasm-unsafe-eval` + `connect-src 'self'`), `Coordinator.Assist.cs` + `PhraseBook` (encrypted `phrases`/`recipes` docs), settings `LearnPhrases`/`GrammarCheck`/`WindowsNotifications`; `Notifier` (WinRT toasts, `AttentionTracker`, `AnswerFromNotification`, taskbar overlay, jump list), `Hotkeys` (Win+Alt+A), `JumpArgs` pipe messages; App/tests target `net11.0-windows10.0.19041.0`; `UsageForecast` → `fiveHourRunsOut`/`weeklyRunsOut`; overview grid, Ctrl+Space, finish glow. Tests: AssistTests, NotifierTests, ForecastTests, assist.test.mjs, HeadlessTests notification case, renderer ASSIST/NEXT/NOTIFY/PACE/FINISH/OVERVIEW.
- Settings audit: `.folders-text` details for the exclusion textarea; Storage drops the Configured/Effective line and adds *Lowered to* when `limit < storageBudgetBytes`; `settings.export`/`settings.import`/`settings.browseNotepad` cancels return `OpResult.Cancelled`; `Groups["General"]` no longer resets StartWithWindows, StartMinimized, ResumeAfterWindowsRestart; Usage: earlyHint90 under the master switch, headings *5-hour limit*/*Weekly limit*, *Skip if reset is within*; `.reset-pref` min-height 24 px. Tests: renderer UI-S1/S2/S3/S6/S7, A6/SET9/SA-4 updated, `GeneralResetKeepsWindowsStartupChoices`.
- UI audit: `OpResult.Cancelled` (`data.cancelled`) for native-confirm cancels in `Bridge.cs` settings and data cases, handled silently in `dialogs.ts`; snapshot `settingsDefaults` drives `data-reset-for` visibility (`syncResets`); memo Esc calls `stopMemo(true)`; Ctrl+Z on an empty `.finder` search runs `pendingUndo`; `canSend().quiet` and title-row wait reason hidden while queued; model picker roving tabindex; labels *Default permission mode*, *Reset all settings…*, *Reset list*, onboarding *Project is the default permission mode*; Startup h5 sub-headings removed. Tests: renderer UI-1/3/4/5/6/7, N3 updated, `SnapshotCarriesSettingDefaultsAndCancelIsMarked`.

## [v26.12.1720.0] - 2026-12-17
- `CoordinatorFixture` waits for the background Claude detection so mode and launch tests no longer race it.
- Settings audit: `SetMode` no longer writes `DefaultMode` (main.ts `makeDefaultMode` menu entry); account removal sends `removeCredentials` from a checkbox and deletes only `profiles/<id>`; `ChangeCapture.NormalizeExclude` + path-prefix matching, normalized in `UpdateSettings` and accepted by `ValidFolders`; Repair Claude Code in Settings › Components and setup.
- Claude Code updates: `ClaudeLocator.IsRunnable`/`PlaceholderProblem` stop probing placeholder `claude.exe`; `ClaudeLocator.Pick`/`Broken`, `Coordinator.ApplyClaudeDetection`, `ClaudeBroken`, readiness `broken` and `ClaudeMissingMessage`; `ClaudeRepair` (`NpmInstallCommand` with `--allow-scripts=@anthropic-ai/claude-code`, `WindowCommand`, `RunPostinstallAsync`); `UpdateProbe` serializes installs, waits for the exit code, repairs, rechecks and calls `ReportUpdate`; snapshot `updating`; bridge `components.repairClaude`; `installClaude` uses the same flow.
- UI audit fixes: `openChanges` adds `peek` (notice actions, restored `changesOpen`); memo Esc after drawer/panel branches; `recovery` notice action reshows the banner; change rows are a `button.c-open` plus a sibling `c-toggle` with `aria-expanded`; memo/note labels unified; `toastAction` always Ctrl+Z; `openMenu` toggles closed on an anchor click; Transfer wording.
- Removed the unused terminal renderer, DeleteAttachments, hasHost, stale selectors and unused TypeScript bindings. Updated all five startSession calls.

## [v26.12.1717.0] - 2026-12-17
- Document network grants, external resume checks, diff permissions, dependency navigation, Claude readiness and executable selection.

- Clarify persistence, authorization, recovery and setup. Separate verification evidence from decisions and group diff controls with history.

- Persist optional Settings coordinates in the local layout and clamp pointer and keyboard placement to the viewport.

- Validate portable preferences, separate Windows launch paths, verify project release impact, and update Settings search, accessibility, storage controls and regression tests.

- Guard session opens and handover edits, restore keyboard focus, correct answer selection and live history order, retry failed history loads and scope export folder access to the latest host token.

## [v26.12.1620.0] - 2026-12-16
- Restore identity-bound usage for display and query Claude Code through prompt-free control requests with refresh status, expiry checks and precise percentages. Separate failed usage checks from rejected logins and add account-specific recovery.

## [v26.12.1617.0] - 2026-12-16
- Separate account and model usage windows, deduplicate grants, guard merges and restores, consolidate removal confirmation, and cover settings failures, focus, shortcuts and theme updates in offline Edge.

## [v26.12.1615.0] - 2026-12-16
- Session delete: `Coordinator.DeleteSession` (replaces `RemoveFromList`, used by `finder.remove` and `archive`) hides the session, stores a `PendingSessionDelete` (`session-delete` doc) and commits after `SessionUndoWindow` (10 s), at exit and at the next start; `UndoSessionDelete` (`session.undoDelete`) restores it. `CommitSessionDelete` removes the mission, queue, drafts, cards, checkpoints, dependencies, workspace views and memo, then `ClaudeSessionFiles.Delete` wipes the session's Claude Code files (GUID-validated, config-root bound) and its `history.jsonl` lines. `Reopen`/`OpenMission` refuse pending deletes. UI: no archived filter or Removed sessions link; card shows `accountAlias`; `sessionUndo` toast with Ctrl+Z (`pendingUndo.ctrlZ`).
- Turbo: `AppSettings.TurboRiskAccepted` (host-only, consent setting) via `risk.accept`; `SetMode`/`settings.update` refuse Turbo with `needsWaiver` until accepted; `SetMode` remembers every mode as `DefaultMode`; `NewSession` falls back to Project without the waiver; `startSession` no longer asks; `turboWaiver`/`riskWaiver` in dialogs.ts.
- Updates: `UpdateCheck` (Core) + `UpdateProbe` (App, startup when `CheckUpdates`), snapshot `updates`, requests `updates.check|skip|dismiss|install|setAuto`; `SkippedVersions`; `SetAutoUpdateCheck(off)` needs `acceptRisk`. `ConsentSettings` are excluded from export/import.
- Guard memo discard and deletion, announce replies, focus questions and improve shortcuts, settings help, theme selection, grants and message rendering. Coverage includes FIX1–FIX11, TURBO1, UPD1–3, REV1–2 and `SessionDeleteAndUpdatesTests`.

- Composer prompt recall: Prec.highest ArrowUp/ArrowDown → `PromptEditor.recallStep` over `EditorHost.history()` (`ChatView.userPrompts()`, bubble `rawText`) merged with locally sent texts; only from an empty box or an unchanged recalled entry, skipped while `completionStatus` is active.

- UX4: `initialize` sends `promptSuggestions: true`; `prompt_suggestion` → `ChatView.onSuggestion` → `PromptEditor.setSuggestion` (ghost `StateField`/widget, Tab/ArrowRight `acceptGhost`). `RefreshUsageAsync` sends `get_usage` after each result (45 s per-account throttle) and `UsageFromReply` records five_hour/seven_day (`Source = "get_usage"`). Tool cards open by default with a persisted Collapse/Expand all toggle; tool-result images render as a `.shots` gallery with `shotCaption` and a `modal` lightbox; `.chat.away` shows three `.jump-btn`, Ctrl+End jumps. Amber-on-#232323 ink scope for `.pane-body > .left` and `.diff`. `#6CC28F` spinning busy wheel for `.t-state` and `.state-label`. Tabs drop `.t-num`; the title row drops the mode button (always `mode-cmd` + More › Permission mode; Remove from list moved to Advanced). `Mission.DisplayName()` replaces "Tab N" in host messages, digests and the diff window; the web UI names sessions by title. DWM caption colors differ from the app header in every theme, and `header.top` gets a top border.

- UI audit UX3: Esc closes `.side.peek` before the stop branch (`closeChanges`); Changes panel docked from 1000 px and kept open on resize; full-width conversation with an 880 px column only while Changes or the drawer is open; centered `.tr-title` grid title row with the note box first in `.tr-right`; tablist with roving tabindex, arrow keys, `aria-label` and mouse-only ×; no tab Turbo badge; `MenuEntry.key` with `aria-keyshortcuts`; composer `aria-label` Message Claude, spellcheck/autocorrect on and `replaceText` for `insertReplacementText`/ranged `insertText`; checked results for Dismiss all, reorder, rescan, notice dismiss, recheck and onboarding; cards renamed to messages; Folder & website access in the first menu; start-screen New session; usage banner Keep working with Wait for reset primary; Startup and restart and Message box settings groups; disabled help stays opaque; light `--info`, account email, tab label and nav contrast. `answer.session` → `AnswerAsk(rememberForSession)` sends `updatedPermissions` from `PendingAsk.SessionRulesJson` (allow `addRules`/`addDirectories`, forced `destination: session`).

- Added [task routing](INDEX.md), [bridge scope](BRIDGE.md) and [release steps](RELEASE.md). Reconciled runtime, recovery, storage, ownership and verification guidance with the implementation.

- Isolate CodeMirror history and attachments by draft, guard pending image submission and external editing, and test composer themes, reflow, shortcuts and recovery.

- Bind restore previews to their targets, guard asynchronous saves and search, recover account and queue errors, preserve review focus and selection, and update ARIA, motion, zoom and session shortcuts.

- Make project records per account: `ClaimProject` no longer refuses folders (or parent/child folders) owned by another account; shared-folder handover ids get an account suffix (`StableId`); `PrepareTransfer` refuses a destination that already has its own record for the folder; `ClaimResult` drops `NeedsTransfer`/`OwnerAlias`; remove the start-with-owner dialog and `newSession` owner data.

## [v26.12.1519.0] - 2026-12-15
- Rebuild `openFinder` as a card gallery (all accounts, 10 per page, Show more) with lazy `finder.summary` (`Coordinator.SessionSummary`/`SummaryFrom`, unscoped, main window only, required `kind`/`id`); drop filter chips, account select and the priority/mode panel; `newSession` failures carry `ownerId`/`ownerPath` for a start-with-owner dialog.
- `SetMode` stores a non-Turbo mode as `Settings.DefaultMode`.
- Interface: usage banner Wait for reset and Details, lasting `announce()` live regions instead of rebuilt `role=alert`/`status`, modal focus return by `data-fk`, no-op Wait link removed, Settings wording, Storage text moved to help, Start with Windows built with `check()`.
- Poll GitHub after draft creation, upload and publication without replaying writes. Recheck the draft before promotion.

## [v26.12.1518.0] - 2026-12-15
- Compare two GitHub dates and use a hash-pinned, isolated runner SDK with a bounded OAuth timestamp offset when needed. Keep the five-minute assertion lifetime.
- Check clock skew before runner registration and recover interrupted offline one-job registrations.
- Handle pending GitHub workflows with queued jobs and isolate Windows signature checks from PowerShell Core module paths.
- Automate commit-specific self-hosted CI, verified MSI-only publication to the downloads repository and anonymous SHA-256 verification in build.cmd.

## [v26.12.1517.0] - 2026-12-15
- Require the private Windows offline suite on a self-hosted GitHub Actions runner before release and keep the signing thumbprint local.
- Added opt-in `-IncludeLive` to both test entry points. CLI sessions use the freshly built hook, temporary home directories, an environment allowlist and a local fake API. Test transcripts stay in memory.
- Log empty event data as JSON objects, await the WPF close operation and five asynchronous test calls, and check missing receiver sessions with Assert.DoesNotContain.
- Persist queue changes before updating memory, commit resends atomically and compare attachment IDs on retry. Both offline runners now share per-file results, automatic test discovery and a Windows mutex.
- Recheck the receiving profile in both transfer commit checks and exercise real disposable profile files in transfer fixtures.
- Guard draft switches, tab closure and host flushes against unsaved edits, require explicit flush success and run the original QA regressions by default.

### Coordinator, history and UI safeguards
- Core: `VerifyProjectIdentity` in `PreviewCheckpoint` and `PlanDrift`; `MissionFingerprint` includes decisions and completion criteria; `PrepareHandover` blocked unless sessions belong to the current owner; `PrepareTransfer` blocks an empty eligible selection and applies `transfer` holds only after the preview is built (`PrepareTransferLocked`, released on exceptions); `DropTransferPlan`; `CommitTransfer` refuses zero sessions and restores memory with `Coordinator.CopyInto` when the commit transaction throws, then `ReconcileTransfer` puts the record in `review`; `ReconcileTransfers` releases stale `transfer` holds; `Reclaim` resolves `review` records (`KeepAfterInterruptedTransfer`); `VerifyAccountLocked` clears `VerifiedPrincipal` without an identity; `ClaimProject` checks nested owners when reclaiming a released record and restarts a capture with a stale account/generation; `ReleaseProject` disposes the capture; `CloseView("stop")` holds `manual` without a run; `UsageEvaluator` needs fresh readings (pct present) for the cleared window; `Submit` saves before adding to `Queue`, returns an earlier receipt only for the same text hash; `EditQueued` rejects blank text and conflict markers; `RestoreQueued`/resend copy `Attachments`; `ConfirmStopped` ends the outstanding item; `AutoStartProblem` exempts `stop-edit` when a correction leads (`CorrectionFirst`); `ClearReviewHold` refuses with an open restore/transfer review (`RestoreReviewPending`); `ResolveInterruptedRestore` keeps the journal in `review` on write errors; `OnUserPromptSubmit` ignores a repeated event for the processing item; `HistoryStore.IsCreation` (restore with no previous hash); `Retention` COALESCEs the deliberate-revision subquery; `LooksLikeAppRoot` allows `memos` and `instance.lock`; `ChangeCapture` checks `Reserve` before storing on rescans and renames and tolerates null `ExcludePatterns`; `ImportSettingsJson` skips null for non-nullable settings; drafts: `GetDrafts` hides `sent`, `SaveDraftText` refuses `sent`, `ResolveDraftConflict` refuses an unseen Notepad++ save, recovered drafts deduplicated by `LastWrittenHash`; `BelongsTo("draft")`/`MissionOf` fall back to the queue item of a sent draft.
- Host: `Bridge.FlushDraftsAsync` returns `bool` from `drafts.flushed` `ok`; account switch refuses and `ExitCompletely` asks when a save failed; `Guard` lets `removeWait` name an anonymous `left-behind-` id.
- UI: `PromptEditor.save` snapshots draft id/text/selection at call time and updates `drafts` after a save; draft chips look up the current entry; `smartClose` saves first; `flushDrafts` answers `ok`; `modeChoices` shared by the mode button, More and a hidden `mode-cmd` target for `/permissions` in simple view; finder restores another account's removed session after `accounts.switch`.
- Tests: `R3RegressionTests` (37), `test/ui/editor_checks.mjs` (run by `run-tests.ps1` as `EditorChecks`).

### Voice memos, simple view, quieter screen
- Core: `Mission.NoteMemoSeconds`/`NoteMemoAt`, `Coordinator.Memos.cs` (`SaveMemo` checks RIFF/WAVE and length 0.3 s–2 min, seals `memos\<missionId>.bin` with the draft key + mission binding, `ReadMemo`, `DeleteMemo`), snapshot `memo`, `AppSettings.NoteKind` (`audio`|`text`, clamped) and `SimpleMode` (default true), `memo.start/stop/delete` in `MissionMutations`, `memo.*` in `RequestSchema`. Host: `MemoRecorder.cs` (MCI record/save, `SoundPlayer` playback), bridge `memo.start/stop/play/delete`. UI: memo chip/menu/shortcut, tab note line, *Where you were* strip, `simple()` view, `usageCalm` dot, `LOUD_NOTICES`, quiet toasts, one-line usage banner with auto-resume moved into `openHandover(extra)`, `card-strip`, changes panel always an overlay with its splitter inside, short composer hint. Tests: `MemoTests`, renderer checks N1–N3, S1–S7.

### Session controls
- `main.ts`: `groupChanges`/`changeRow`/`changeTime` (changes grouped per file, expandable, `expandedFiles`), `tabStatus`/`isStarting` shared by tabs and title row, `stopButton` split button replaces Stop + Stop & Edit (`data-fk` `stop-`, `stopmenu-`), mode button label `🛡 <mode> mode`, `.btn-short` labels for `body.narrow`, usage holds skipped while the usage banner shows, `u-updated` only when stale/missing. `dialogs.ts`: Backup and reset → Storage, Notepad++ path → Components, Sessions empty text. `styles.css`: dot-style `.state-label`, `.split-btn`, `.c-toggle`/`.c-sub`. Renderer checks UXR1–UXR7, UX8.

### Session notes and controls
- `Mission.UserNote` + `Coordinator.SetNote` (trim, newlines folded, `NoteMaxLength` 280, `note` in `MissionMutations`/`RequestSchema`), snapshot `note`, `FinderResult.UserNote` (searched with the title); host `note`, `attention` (`Attention.cs`, FlashWindowEx) and `dictate` (`Dictation.cs`, SendInput Win+H). UI: tab state words, need-you chip, note chip/editor (Ctrl+Shift+N), Complete moved to More, *Advanced ›* submenu (details, live, rescan), narrow `body.narrow` changes overlay, queue/composer/header wording, account Remove as link, richer start screen. Tests: `SessionNoteTests`, renderer checks UXN1–UXN7.

### Restart pick-up, sleep, sign-in and UI simplification
- Core: `Coordinator.Resume.cs` (exit kinds in `ui/exit-kind`, `LastExitByUser`, `PrepareForSystemShutdown`, `EnqueueContinueLocked`, `CheckForSleepLocked` via `Environment.TickCount64` gap > 30 s → `ResumedAfterPauseLocked` shifts `DispatchAttemptAt` and touches leases, connectivity failures enqueue `ContinueAfterNetworkText` ≤ 3/h). `RecoverAfterRestart` picks up after a system stop when `AppSettings.ResumeAfterWindowsRestart` (default true): no `restart` hold, continue prompt at queue front, tabs kept even with `RestoreTabs` off, info notice. `ShutdownAsync` writes `exit-kind = user`. `ControlLease`: `LastControllerViewId`, `Heartbeat` returns true when it gives control back after expiry, `Touch`. `SignInSession.Pump` reads blocks and emits a partial line after 300 ms (`PartialLineWait`). `(s)` plurals replaced by `Coordinator.Plural`.
- Host: `App.SessionEnding` → `PrepareForSystemShutdown`, `SystemEnding` guard in `ExitCompletely`/`OnClosing`; `ApplyRunningRegistration` keeps the HKCU Run entry while pick-up or Start with Windows is on and a user exit resets it to Start with Windows; `RegisterApplicationRestart("--startup")`; `--startup` continues when the last exit was not by the user. `MainWindow.OnClosing` posts `ExitCompletely` via `BeginInvoke` (fixes "Cannot set Visibility … while a Window is closing").
- UI: `plural()` in `dom.ts`; title row without `.m-title` (state with "Starting…", folder, model); grouped `tabMenuItems`; finder search-first with toggled `.finder-new` and `confirmOtherAccount`; start screen `fillRecent`; `editStat`/`lineDelta` on tool cards; card button labels and `.note-text`; one-row `.side-head`; `openSignIn` rewritten (radio choices, steps, status, 4 s `accounts.authStatus` poll, reopen link, collapsed log); account cards single column; settings `infoBtn` and hidden `.help[id]`; new `resumeAfterWindowsRestart` row. Tests: `ResumeTests` (10), `SignInPromptWithoutANewLineIsShownBeforeTheCodeIsSent`, renderer checks UX1-UX10, XACC, SIGNIN additions; AUD1/AUD6/Handover checks follow the new menu and tab rename.

### Settings
- `openSettings` rewritten: `check`/`num`/`select` rows with `for`/`aria-describedby` help, `select.onPick` veto (Turbo default → `confirmTurbo`), dependent rows disabled, `show(name, focus)` refreshes in place (keeps scroll, refocuses by `data-fk`/`data-setting`, falls back to the heading), `refresh()` re-reads `state`, search box with debounced cross-section filter, `lastSettingsSection`, `SECTION_ALIAS` (History/Data → Storage), Storage merges History and Data with `.danger-zone`, Advanced `<details>` in General, idle switch and retention as selects, Restore default list for `excludePatterns`, `openReplaceKey` + `revealButton`. New Turbo confirm for tab menu New session here. Main Esc clears a non-empty `input[type=search]` first. Host: `ChangeCapture` takes `Func<AppSettings>` (live exclusions/retention), `Coordinator.ResetAllSettings`, `ExportSettingsJson`/`ImportSettingsJson` (`format: agentstotabs-settings-1`, machine settings excluded, clamped via `UpdateSettings`), `ReplaceApiKey`; bridge `settings.resetAll` (native confirm), `settings.export`, `settings.import` (256 KB cap), `accounts.setKey`; `settings.reset` refuses host-only settings. Removed unused `ScreenReader` and `UsageRefreshSeconds`. Tests: 4 core tests, renderer checks SET1-SET26.

### Navigation and layout
- Protect autocomplete, selections and form controls from global Esc. Improve number validation, Finder menus, undo, keyboard access, usage age, answer status, model entry and theme switching. Coverage includes `NumericSettingsAreKeptInsideTheirRanges` and AUD1–AUD13. AUD5 session access was deferred in this release.

### Copy, images, live changes, names, account wizard
- `copy.ts` (`installCopy`: global context menu via `openMenu(.., at)`, selection bar, Ctrl+Shift+C, `copyButton`, `conversationText`), bridge `clipboard.read`, `clipboard.readImage`. Images: `Coordinator.Attachments.cs`, `QueueItem.Attachments`, `ITerminal.SubmitPrompt(text, images, ..)`, `StreamWorker.UserMessage(text, images)`, `SlimImages`, bridge `attach.add`, `submit.attachments`; `attachments\` added to `LooksLikeAppRoot`. Live changes: `DiffWindow(live, beside)`, `LiveFor`, bridge `liveChanges`, `closeWindow`, `diffpage.ts` `live=1`; `View.ChangesOpen` defaults to false. Names: `--name`, `rename_session`, `ExternalSessions.CustomTitle`, `ExternalSession.Title`, `SyncTitleFromClaude`, `Mission.ClaudeTitle`, `RenameAccount` + bridge `accounts.rename`, tab title line + `renameTab` (double-click on the tab bar, F2), `activate` no longer re-renders the active tab. Wizard: `openAddAccount` rewritten, `aliasEditor`. App slash commands `/rename /resume /config /permissions /accounts /diff`. Tests: 8 `HeadlessTests`, live image + name round trip, 17 renderer checks.

### Headless structured mode (2)
- Sign-in: `Coordinator.SignIn.cs` (`SignInSession`, `auth login`/`auth status --json`, bridge `accounts.signin|signinInput|signinCancel|authStatus|signinLines`, `signin`/`signinEnd` messages; ExistingLogin and API-key accounts refused). Model: `Mission.Model`, `--model`, `SetModel` + `set_model`, bridge `setModel`, snapshot `modelChoice`. Context %: `get_context_usage` after each `result`. UI: `openSignIn`, model picker, `/model` `/login` handled locally, `@codemirror/autocomplete` slash suggestions, Esc stops. Queue wording no longer mentions the terminal. Tests: 5 more `HeadlessTests`, live permission round trip against a local fake API, renderer checks SLASH/ESC/SIGNIN.

### Headless structured mode
- Claude Code runs headless: `StreamWorker` (ITerminal + `IStructuredSession`) over `PipeProcess` (redirected stdio, `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`, suspended, kill-on-close job, `CREATE_NO_WINDOW`) with `--print --input-format/--output-format stream-json --verbose --include-partial-messages --replay-user-messages --permission-prompt-tool stdio`; `initialize` → `app_init`; `stream_event` lines dropped from the 8 MB buffer once the full message arrives; stdout lines reuse the `out`/`snapshot`/`since` channel. `Coordinator.Stream.cs`: `can_use_tool` → `Run.PendingAsk` + `AwaitingInput`, `AnswerAsk` (lease-validated, bridge `answer`), `control_cancel_request`, unsupported requests refused; `result` → cost, context %, turn end when no hook ended it (`ResultsSeen`/`TurnEndsSeen`); `rate_limit_event` → usage (`Source=stream`). `ConversationHistory`/bridge `history` reads the transcript read-only. UI: `chat.ts` `ChatView` replaces xterm (`terminal.ts` unused): safe DOM Markdown, tool cards with results/diffs, permission and AskUserQuestion cards, dividers, working indicator; snapshot `askId`/`model`. Tests: `HeadlessTests` (11), live test now checks stream mode, renderer checks 23/R2-18 rewritten for chat plus CHAT checks.

### Composer redesign
- `PromptEditor` is a one-line auto-growing composer (`.composer`, `.composer-box`; cm-scroller max min(40vh, 360px)); `Prec.highest` keymap: Enter/Mod-Enter send, Shift-Enter newline; removed line numbers, active-line highlight, `indentWithTab`, the position footer and the editor splitter (`editorHeight` layout no longer set by the UI); draft tools moved to a ⋯ `openMenu`; status shown only for problems; Send disabled while empty; `canSend` labels are Send/Queue/Mirror. Renderer checks: R2-43 now checks the composer can grow to the needed lines; COMPOSER checks one-line start, growth and Enter send; UX7 uses the changes splitter.

### Keyboard access and draft safety
- Bridge flushes drafts before `accounts.switch`/switching `finder.open`; handover notes and Settings › Storage use `dirty`/confirm modals; `modal()` blurs the focused field before close; every ignored `ok:false` now toasts a failure; `showToast`/`autoDismiss` moved to `dom.ts` for the diff page; `tabMenuItems()` shared by More ▾ and tab right-click; `saveCheckpoint()` exported (Ctrl+Shift+S); queue ⤒/↑/↓ via `moveQueued`; `queueStateLabel()`; keyboard splitters; menu focus return by `data-fk`; account menu arrow keys; `--field-line`/`--tab-fg` tokens, 24 px icon targets; queue room via `:has()`; drawer placed under the header; wording: Handover…, Autosaved, Undo whole file, Undo the partial restore, plain mode names, shorter Settings labels. Renderer checks UX1-UX26 added.

### Request validation and navigation
- `Domain/RequestSchema` (required string ids per request, checked before `Handle`); bridge drops replies whose request began under another account (`stale: true`).
- `.editor` min-height 144 px (120 px under 500 px height), `.ed-host` min 170 px; renderer checks for readable lines (computed line height and padding) and horizontal overflow at three sizes.
- `NavigateSuggestion` only for missions with no holds after release; `busyReason` adds hidden, unfocused, menus and resizing; suggestion no longer auto-expires.
- removed unused `AppSettings.EditorTheme`; `DraftCheckpointSeconds` drives the editor debounce (`debounce` accepts a delay function); test fails on settings without a consumer.
- fallback toast for unknown actions and missing missions (`openMission` with `start:false`).
- failed start clears `TurboRunId` and reverts the mode.
- `HistoryStore.ReplaceWithRetry` (up to 6 tries, 25 ms steps) for restores, rollbacks and handover publish: a scanner briefly holding the file no longer fails a multi-file restore.

### External drafts and conflict resolution
- `Draft.ProtectedExternalBase`; `WriteExchange` with exclusive staging, link refusal and last-moment hash check; merge base from the stored base; plaintext notice on open; `LaunchExternalEditor` test seam.
- `DraftConflictParts` (bridge `draftConflict`), `HasConflictMarkers` checked by `ResolveDraftConflict` and `Submit`; both originals written to `draft_revs`; editor conflict dialog per part with live result and stale detection.
- editor save chain with sequence numbers, Retry toast, successor text after Send; host flush (`flushDrafts` / `drafts.flushed`, `Bridge.FlushDraftsAsync`) before exit.

### History capture and restore
- `FileReservation.Started`, `WriteEvidence.Started`; `Attribute` and `ConfirmRecent` ignore changes observed before the intent; new kind `external`; UI badges "outside" and "not recorded".
- `ResolveFileLink` follows renames, strips brackets/quotes; `FileLinkResult.NewestInProject` stops false "latest".
- `HistoryStore.Page` with `before`/`after` cursors; bridge `changes` returns `{ items, more }`; `sessionChanges` unlimited; Changes panel keeps pages and the scroll anchor.
- tests for split line selection, BOM and three-file named checkpoints.
- `ApplyJournaled`, `RestoreJournal`/`RestoreStep` (journal kind `restore`), `ReconcileRestores`, `ResolveInterruptedRestore` (bridge `restore.recover`, notice action `restore-recover:`), `HistoryStore.ProposedBytes` / `WriteAtomic`.
- `Retention.Inventory` / `StorageItem` with protected flag, `ProtectedBytes`; budget over removable data; diagnostics cleanup; settings show kept vs removable.

### Handover and review drafts
- `HandoverInput.Branch/Commit/HasGit`, `HandoverMission.StartCommit/Unknowns/Blockers`; `Mission.StartCommit` recorded after launch; `HandoverDocument.Redact`; `HandoverPlan.Continuations` per selected mission.
- `PlanEntry` (fingerprints, binding, receiver, committing flag), `MissionFingerprint`, `PlanBinding`, `PlanDrift`, `PlanLifetime` = 15 min; publish and commit return `reviewAgain` on drift; cancel/reclaim refused while committing.
- in-place `HandoverDocument.Build` with `Segments`, `MarkerProblem`, `MergeInsertions`, `SectionConflict`; `handover-base` docs; bridge `choices` on `handover.prepare` / `transfer.prepare`; dialog conflict picker.
- `TransferRecord.NewFileHash/BackupDir/Recovered`; stages `prepared` → `publishing` → `published` → `committed`; `ReconcileTransfers` covers all non-terminal stages (`aborted` / `review` / `committed`); `FailTransferAt` test seam.
- `DeliverCard` reopens/focuses the recipient tab, returns `viewId`, specific stale reasons and keeps edited text; UI writes the clipboard first and waits for the tab before loading the draft.

### Usage and billing
- `UsageObservation.FiveHourSeenAt` / `WeeklySeenAt`; inherited metrics keep their own time; `UsageEvaluator` clears a decision or verifies exhaustion only with a metric reading after the reset/creation; snapshot `usage.fiveHourAt` / `weeklyAt`.
- snapshot `accounts[].billingScope` (`unverified` / `verified` / `shared`); tests for shared, distinct and unverified profiles.
- `Domain/Refusals.cs` (`RefusalKind`, `Classify`, `Backoff`, `Explain`), `ProviderBlock` persisted as `provider-block`, hold `provider-refused`, `BlockProviderLocked` / `ReleaseProviderBlockLocked` / `ExpireProviderBlocksLocked` (tick), `RecheckProvider` (bridge `provider.recheck`, notice action `recheck-provider:`); snapshot `usage.providerBlock`.
- boundary tests at 94.9/95 % with 119/120 min, 97.9/98 %, 100 %, unknown reset; snapshot `usage.affectedProjects` with background tabs.
- `Account.ConfirmedPrincipal`, `PreviousEmail`, `IdentityRevision`; returning to the confirmed principal releases the `billing` hold; `ConfirmBilling(accountId, revision)` returns `OpResult` and refuses a stale revision; new missions inherit the hold on tick.
- `PlanRemoval` (bridge `accounts.removalPlan`), `ReleaseProject` (bridge `projects.release`); `RemoveAccount` archives sessions, cancels queued prompts and deletes the account in one transaction; removal dialog lists blockers and per-project Release / Transfer.

### Scheduling and external sessions
- auto-start limited by `MaxConcurrentStarts` minus opening runs; `_autoStartAttempts` holds failures and next try (`AutoStartBackoff`, `AutoStartMaxFailures` = 3); `RetryStart` (bridge `retryStart`, notice action `retry-start:`).
- `TrimEvidence` runs on every tick (renewal); `ReleaseReservation` needs the matching `tool_use_id`; writes reserved in sorted order.
- `Terminal/ProcessTable.cs`; `CoordinatorOptions.ForeignClaudeProcesses`; `ExternalActivityFor` (`active` / `uncertain` / `closed`), `ConfirmExternalClosed` (bridge `external.confirmClosed`), `Mission.ExternalClosedConfirmedAt`; snapshot `externalState`; `ResumeExternal` refuses while another claude.exe runs.
- renderer checks for split UTF-8 and run replacement (no code change needed).
- `MarkComplete(..., overrideActive)` returns `needsOverride` with affected tabs; UI dialog "Complete anyway"; `DependencyLink.ArtifactBaseline`.
- `Dependencies.Remap`, `Dependencies.LeftBehind` condition; transfer no longer uses the Review hold for dependencies.
- Tests: fixture `ForeignClaude`; `F25_AutoStartFailureIsVisibleNotSilent` and `LeftBehindBlockerKeepsReceivedSessionInReview` now assert the stricter behavior.

### Dispatch and corrections
- `Domain/PromptPayload.cs` (`Canonical`, `SameAsReceived`) used by `TerminalWorker.SubmitPrompt` and `OnUserPromptSubmit`; `OnTurnEnd` ignores a `session_id` from another conversation.
- removed the 6 s `Task.Run`; `Coordinator.StopConfirmWait`, `StillStopping(run)`, `Run.StillStoppingAnnounced` (tick); snapshot `stillStopping`; UI Wait / Claude has stopped / Force stop (`stopProcess`).
- `ITerminal.SubmitPrompt(text, safeToEnter)` returns whether Enter was sent; `SafeToEnterLocked`; withheld Enter → `DeliveryUncertain` + hold, event `dispatch-enter-withheld`.
- `Mission.StopEditDraftId` / `StopEditQueueId`; `Submit` gives priority only to that draft; `ResumeAfterStopEdit`, `CancelCorrection` (bridge `stopEdit.resume`, `stopEdit.cancel`); `ResumeQueue` no longer clears `stop-edit`; snapshot `stopEdit`.

### Grant lifetime and restore access
- Centralize scoped [grant expiry and consumption](04-hooks-and-permissions.md#grants-ui) in `GrantLifetime`. Track `Grant.RunIds`, `UsedBy`, `UsedRunId`, `CoordinatorOptions.TimeZone`, `PolicyContext.WithGrant` and `grants[].until`.
- `Coordinator.Restore.cs` (`RestoreChange`, `BuildRestoreSet`, `ApplyRestoreSet`, `BeginRestore` / `EndRestore`, `RestoreLocks`), moved from `Bridge`; `ApplyCheckpoint` uses the same lock; pre-tool denies writes to a file being restored. `DiffWindow` bridge has `BoundMissionId` / `BoundViewId`, and its mutations go through `MutationProblem`.
- Test fixture takes a time zone (default UTC).

### Controller checks and spend
- `Reclaim` validates through `ReclaimProblem` (only the source account, only while the destination still owns it at `TransferRecord.CommittedGeneration`), re-checks owner and generation after stopping destination runs, and always clears `Project.Grants`.
- `AddGrant` / `RevokeGrant` take the acting account; the bridge passes it, so only the current owner changes access.
- `Coordinator.MissionMutations` plus `MissionOf` / `MutationProblem` replace the bridge `ControllerOnly` tables. Stopped missions keep one controller view (`OpenViewLocked`, `TakeControl`, run exit); `ViewIsControllerLocked` feeds the snapshot. `CloseView(..., "stop")` from a mirror only closes the tab. UI: `setViewResolver` adds the view id to mission calls; `PromptEditor.setMirror` makes the editor read-only.
- `Domain/CostLedger.cs` (`CostSegment` per run, stored in table `cost`), `RecordCostLocked`, `CostFor`; snapshot `usage.cost` has session, project and 7-day totals.

### Test seams and runtime safeguards
- Test seams: `ITerminal` (`TerminalWorker` implements it), `CoordinatorOptions.TerminalFactory`, `HookForTests`/`StatusForTests`, `GateForTests`; `CoordinatorFixture(terminal)`. New `AuditRemainingTests` (41 tests) and renderer checks "23".
- `WriteEvidence.AfterHash`; `Attribute(..., newHash)` confirms only a completed write whose after-hash equals the captured hash; `HistoryStore.ConfirmRecent`; pre-tool and failed writes are not evidence.
- `GitRemotes` reads `.git/config`; `HookPolicy.CheckGit` (remote edits refused, push needs a send grant for the canonical remote or host, fetch from configured remotes); network direction detection, redirects refused when sending; `AddGrant` validates kind, direction and target.
- `ProtectionProblem(mode)` gates StartRun and readiness; `ProtectionVerified`/`StatusObserved`/`IdentityVerified`; `Mission.TurboLaunchApproved`; SetMode reports the effective mode and reverts Turbo on a failed restart. `ClaudeLocator.Compare` returns -1 for unparsable versions.
- reservations no longer depend on Busy, carry `ToolUseId`, become `Uncertain` on crash, are renewed for busy runs and released per tool use.
- Delivery checks the normalized payload and run context. Dispatch rechecks under `Run.InputLock`.
- output batches carry `first`/`lens`; renderer buffers while attaching, skips duplicates, queues output during `since` resync, resets and shows one marker on eviction.
- Tick auto-starts missions with approved work (`AutoStart`, retry after 2 min, ManualPause + notice on failure); transfer opens a tab for each received session; `OpenMission`/`OpenView` report launch failures.
- `SameIdentity`, shared `RecordUsage`, sibling usage answers; identity change sets `Account.IdentityChangedAt`, Billing hold, clears usage.
- `Mission.Notes` (`HandoverNotes`), `handover.notes` route; handover uses full goal (4000) and queued text (1500), changes outside the session to preserve, verification commands from `posttool` events (redacted command now logged); `ContinuationPrompt(missionIds)`.
- `ExternalSessions.Ownership`/`Quiet`; `ResumeExternal(asCopy)` forks with `--fork-session` and a new session id.
- verified exchange writes advance the base hash; reattach and reconcile on start; UTF-16/strict UTF-8 decoding; deletion detaches; conflicts keep both originals.
- `Retention.Breakdown()` (all categories), `TryReserve` write-time ceiling with capture gaps, usage expiry 7 days, old deliberate draft revisions (latest kept), handover backups, idle-project manifest bases released under pressure; storage route returns `parts` and `captureStopped`.
- `Coordinator.ResolveFileLink` (moved from Bridge) returns a chooser when several versions exist.
- one Turbo notice per tool use, redacted detail, file action.
- `ClaudeReadiness` (checking/missing/unverified/incompatible/ready) in the snapshot; `onboarding.complete` refused until ready; `SignInState` per account; `ApiKeyProblem`; `components` runs off the UI thread.
- `AppPaths.EnsureCreated` returns a problem when the root cannot be made private (`StorageNotPrivateException`); `instance.lock` (`InstanceLockedException`) across logon sessions; startup offers another folder (`AgentsToTabs.location`), silent at sign-in.
- `RestoreTabs=false` moves tabs to the closed stack at start; idle navigation switches after `IdleNavigateSeconds` of quiet with Go now/Stay here; `Editor.applySettings`; priority help in the chooser and the tab menu.
- `Coordinator.Instructions` (`instructions` route) lists profile/project/rules files with detected/pending/confirmed loaded/excluded/not loaded/unknown, reads `claudeMdExcludes` read-only.
- `Coordinator.Checkpoints` (create/list/preview/apply, retention-bound blobs), line and whole-file restore previews, paged prompt sets.

### Persistence and recovery
- History: `PreviewRestoreSet` reverses each confirmed step newest-first with `Merge3.Revert` and blocks on overlap, missing before-image or rename; `PreviewRestore` refuses modify/delete without `OldHash`, renames, non-UTF-8 text and paths outside the root or through reparse points (`HistoryStore.SafeTarget`). `ApplyRestore` keeps the BOM and stages to a unique `FileMode.CreateNew` file. `restoreSet.apply` checks the full hash set and rolls back finished files with `RevertRestore` on failure.
- Recovery: `RecoverySummary` holds counts only and is computed per account (`RecoveryFor`); `ResumeEligible(account, missionIds?)` clears restart holds only; new `ResumeAll` (tray) clears manual + restart holds.
- Queue: `QueueItem.DraftId`; `Submit` returns the original receipt for a consumed draft, refuses drafts of other missions and unsaved text; new `RestoreQueued` (undo of a cancel, 10 min). `QueryClose` treats pending and uncertain items as work.
- Usage: `AnswerUsage(..., decisionId)` answers only `UsageEvaluator.Shown` (week first) and no longer writes `Mission.AutoResumeOnReset`; snapshot sends `kind: "weekly"`; a refusal without reset time clears after a fresh, complete, non-refused reading.
- Dependencies: `Reopen` re-arms dependents (`ConditionRevision`) so the wait returns.
- Ownership: transfer needs a verified destination principal (preview and commit); one preview per project; cancel releases only that preview's holds; commit runs in `Db.InTransaction`, persists the `published` stage and clears grants; dependency text for unselected missions is anonymous and the received mission gets a review hold; only the handing-over account can reclaim. Checkpoint preview warns when the file changed since the last publish.
- [Bridge authorization](BRIDGE.md) scopes requests and events. Settings patches reject host-only fields and invalid enums on a copy. Claude and Notepad++ paths come from host dialogs or the detected list. Data removal needs native confirmation naming the folder.
- `RemoveAccount` of the last account leaves `ActiveAccountId` null; startup ignores a stale saved account.
- Peers: only the current owner's sessions; peer context is skipped when unchanged for that session and includes the activity line. `DeliverCard` is idempotent (`Card.DeliveredDraftId`).
- Watcher error callback ignores events after `Stop`.
- UI: focus kept across re-renders (`data-fk`), host tab selection adopted, card text/checkbox kept, changes list paged newest-first by id, editor area with its own scrolling region, shortcuts blocked under dialogs, heartbeat for every controlling view, send aborts on failed save, mode as a menu, drawer focus handling, toasts pause on hover/focus, `prefers-reduced-motion`.
- MSI: release builds block downgrades; dev builds (`0.*`) keep `AllowDowngrades`.
- `test/run-tests.cmd` runs both test trees. `TestLogs.props` keeps the latest results under `logs/`. Live checks require separate approval.

### Build and agent rules
- New shared build system: `dev.cmd` and `dev_build.cmd` directly, `build.cmd` through [the official launcher](RELEASE.md) -> `build/Bootstrap.ps1` -> `build/RepoBuild` (master copy in the Sanitization project), configured by `build/app.json`. Output: one file, `compiled/Agents_To_Tabs.msi`. `build/BuildUi.ps1` runs the TypeScript check and release bundle.
- Adopt [short MSI versions and development downgrade rules](12-build-test-install.md#versioning).
- `AGENTSTOTABS_DATA` set (used by `dev.cmd`): single-instance mutex and activation pipe get a data-root suffix, and the HKCU Run entry is never written, so a dev sandbox runs beside an installed copy.
- `AGENTS.md` with the shared order of work, `CLAUDE.md` points to it; `developer_tools\Find_and_Remove_Comments.cmd` and `Sanitize_Check.cmd`; shared git hooks (leak check).
