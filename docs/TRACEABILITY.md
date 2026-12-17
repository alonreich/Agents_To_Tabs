# Traceability checklist

Use the [verification legend](CAPABILITIES.md#verification-scope). The [offline suite](../tests/README.md) runs tests from `test/AgentsToTabs.Tests`, `test/ui` and `tests`. The four live CLI tests require separate approval.

## Decisions

| ID | Status | Where / note |
|---|---|---|
| Q01 / Q03 | I | ACL-hardened data, `CurrentUserOnly` pipes, per-SID mutex. Second-user test pending. |
| Q02 | V / I | `ControlLease` (tests: mirror, take control, replay, expiry). UI *Take control* implemented; the host refuses mutations from mirrors and stale views (`Coordinator.Access.cs`). |
| Q04 | V | `ClaudeLocator` + live test against npm Claude Code 2.1.346. |
| Q05 | V | Tabs with left-truncated folder suffix (`TabLabels` tests), 16 px italic title; UI render checked. |
| Q06 | V | `TitleDeriver` tests; inline rename (Enter/Escape). |
| Q07 | V / I | Same-folder missions (coordinator tests); peer panel implemented. |
| Q08 | I | Digest-based peer updates via UserPromptSubmit `additionalContext`; cards. |
| Q09 | V / I | “Put in my message box” or “Send to tab N” prepares a review draft. `DeliverCard` focuses or reopens the controller without sending to Claude. See R2-32. |
| Q10 | V / I | Queue while busy (tests); dispatch on hook-evidenced readiness implemented. |
| Q11 / Q12 | I | First-writer file reservations in PreToolUse; conflict hold. |
| Q13 | V / I | Diff/merge tests; capture via watcher + manifest reconcile implemented. |
| Q14 | V / I | Evaluator and recorded stream tests. Signed-in [usage](07-usage-scheduling.md) pending. |
| Q15, Q17, Q18 | V | Usage tests (95 %/2 h, stale holds, reset clears own hold, one Continue per window, auto-resume flag). |
| Q15A, Q16 | V | One `TASK-IN-PROGRESS.md` with per-mission markers; checkpoint preserves other sections and user text. |
| Q15B | V | Transfer test: received missions paused unless chosen; old copy never restarted. |
| Q19 | V | Scheduler tests: priority, FIFO, anti-starvation, one start per project, stagger. |
| Q20, Q22 | V / I | 3-way merge tests; Notepad++ exchange file with echo suppression and late-save recovery implemented. |
| Q21, Q23, Q51 | I | [Composer](09-drafts-editor.md) grows upward. Enter sends by default (`CtrlEnterToSend=false`). Settings › Appearance can require Ctrl+Enter. Shift+Enter adds a line, Ctrl+S saves, F6 moves focus. Keep the view open and retry an unsaved draft. |
| Q24 | I | Stop & Edit: interrupt, correction draft, backlog held. |
| Q25 | V / I | File, block and multi-file (per prompt / whole session) restore with preview, hash recheck and all-or-nothing preflight (`RestoreSetTests`). |
| Q26, Q27 | V / I | Exclusions, sensitive paths, seven-day expiry and adaptive 2 GB budget. `RetentionTests` and `R2_39_*` cover storage rules. Eight-day workload pending. |
| Q28, Q29 | I | Changes panel, separate diff windows, Earlier/Later, session file list. |
| Q30 | I | Smart close (background / stop), finder (Ctrl+T, middle-click), Ctrl+Shift+T. |
| Q31 | I | Read-only external session discovery with account-UUID verification; MSI; API accounts. |
| Q32 | V / I | Snapshot privacy test; per-account renderer profiles. |
| Q33, Q34 | V | `SessionGalleryTests.TwoAccountsWorkInTheSameFolderWithSeparateProjects` and `SharedFolderHandoverSectionsDoNotCollideAndTransferIntoAnOwnCopyIsRefused` cover [record isolation](08-handover-ownership.md). Selective transfer has separate coordinator tests. |
| Q35 | V / I | Both checkboxes honored in code; return path tested for the default combination. |
| Q36 | V | Cycle refusal and release on completion tests; suggestions shown. |
| Q37 | P | Permanent Mark Complete; automatic completion verification not implemented. |
| Q38 | V / I | Folder/network/MCP grants enforced by policy (tests); per-project access dialog (More › Project access). |
| UI review | V / I | Offline Edge checks cover access, manual merges, restore, settings, focus, shortcuts, themes and account usage. HeadlessTests covers account windows. R2Tests checks duplicate grants. |
| Usage 19–20 | V / I | HeadlessTests covers cached windows, identity changes, refresh without a user message and precise percentages. Edge checks cover refresh, errors and sign-in recovery for both account types. |
| Q39, Q42, Q43 | V | Policy tests: quiet deny with short agent message, direction heuristics, Turbo bell notices. |
| Q40, Q41 | I | Turbo = `bypassPermissions`, session-only (reset on process exit); default setting. |
| Q44, Q45 | V | Git compound commands allowed without extra notifications. |
| Q46 | I | Native CLAUDE.md/AGENTS.md loading; InstructionsLoaded evidence shown in mission details. |
| Q47, Q48 | I | Close-to-tray, Exit, HKCU Run startup with Never veto. Pick-up after a Windows restart, update or power loss: Run entry kept while running, removed to the Start-with-Windows choice on a user exit; `SessionEnding` → `PrepareForSystemShutdown` (tests: `ResumeTests`). |
| Q49 | P | Detection of Windows/WebView2/Node/npm/Git/Notepad++/Claude. With consent, visible winget installation of Node.js LTS and npm installation of Claude Code. Clean VM check pending. |
| Q50 | V / I | Settings › Storage (Danger zone): selective removal (`DataRemovalTests`); full removal after Exit (native confirmation names the folder), only for a recognized app folder. |
| Q52 | I | [Navigation](CAPABILITIES.md) waits for release and quiet time. Zero suggests only. Focus and busy guards defer switching. See R2-45. |
| Q53 | V | This document, capability report and threat model. |

## Acceptance scenarios

| IDs | Status |
|---|---|
| A02, A31 | Lease logic V; multi-view UI I |
| A03, A32 | I (labels/titles V) |
| A05, A33 | Queue states V; crash-around-delivery recovery V (restart test); UI I |
| A08, A39 | Merge V; Notepad++ round-trip I |
| A11, A46 | V (dependency tests) |
| A12, A36, A37, A13 | Policy V; live tool runs I |
| A15, A16, A40 | Diff/revert V; watcher/restore I |
| A17, A41 | I |
| A18, A19, A20, A42 | V (evaluator and coordinator usage tests) |
| A21 | Scheduler V |
| A22, A44, A45 | Transfer/cancel/reclaim V; crash between publish and commit I (`ReconcileTransfers`) |
| A23, A43 | Handover publish/hash V; exhaustion block V |
| A26 | MSI build + administrative extract V; install/upgrade/uninstall on a clean machine pending |
| A28, A48 | Locator + capability matrix V (live) |
| A01, A04, A06, A07, A09, A10, A14, A24, A25, A27, A29, A30, A34, A35, A38, A47 | I — require interactive or multi-user runs |

## Regression coverage and pending checks

Tests establish the specific behavior they exercise. Pending integration checks remain marked I.

| Reference | Status | Evidence |
|---|---|---|
| 01 | V | `UndoLeavesManualEdit`, `UndoSetReversesEachStepAndKeepsManualLine` |
| 02 | V | `MissingBeforeImageCannotBeInverted`, `UndoSetBlocksWhenAStepHasNoBeforeImage`, `RestoreKeepsByteOrderMark`, `RestoreRefusesNonUtf8Text` |
| 04 | V / I | `RestoreRefusesPathsOutsideTheProject`, `RevertRestorePutsExactBytesBack`; interrupted multi-file run after restart is I |
| 05 | V / I | `NewAccountHasNoPriorRecoveryTitles`; bridge event filtering is I |
| 06 | V / I | `UnsentDraftFromOtherMissionSurvivesSend`, `AccountChecksKeepItemsApart`; bridge guard is I |
| 07 | I | typed settings, host-picked executables, native removal confirmation |
| 08 | I | Onboarding describes Project Mode as hook policy. OS containment remains blocked under R2-01. |
| 12 | V | `SelectionKeepsOtherTitlePrivate`, `LeftBehindBlockerKeepsReceivedSessionInReview` |
| 13 | V | `ExtraFolderDoesNotMoveToAnotherOwner` |
| 14 | V | `UnknownRecipientHeld`, `OnlyTheHandingOverAccountCanReclaim` |
| 15 | I | stage persisted, commit in one transaction |
| 16 | V | `UsageReplyBoundToOneShownWindow`, `AnsweringOneUsageWarningKeepsMissionPreferences`, renderer "16 Weekly label" |
| 17 | V | `RecoveryDoesNotOverrideManualPause`, `ResumeAllLiftsManualPause`, `ResumeEligibleClearsOnlySelectedRestartHolds` |
| 18 | V | `SamePromptCannotBeSentTwiceFromOneDraft`, `SameDraftRetryReturnsOriginalReceiptAndFreshDraftStillSends` |
| 21 | V | renderer "21 Adopt explicit host selection" |
| 22 | I | heartbeat for every controlling view |
| 24 | V | `ClosingQueuedTabIsDeliberate`, `QueuedOnlyTabCanStillBeClosedQuietlyWhenIdle` |
| 26 | V | `RefusalHasRecoveryPath` |
| 27 | I | label says "Session cost (est.)", reading age says "read …" |
| 29 | I | usage answer sent only after a verified save |
| 31 | V | `CheckpointDoesNotReplaceManualSectionEditSilently` |
| 32 | V | `NewerTransferPreviewReplacesOlderOne` |
| 33 | V | `ReopeningBlockerRestoresWait`, `CompletingReopenedBlockerReleasesWaitAgain` |
| 35 | I | opens the returned correction draft |
| 36 | I | send refused when the save fails or text changed; discard undo bound to its draft |
| 39 | V | renderer "39 Latest of 401" |
| 41 | V | renderer "41" checks |
| 42 | V | renderer "42" checks at three sizes |
| 43 | V | renderer "43" check |
| 44 | V / I | `DeliveringANoteTwiceCreatesOneReviewDraft`; Send to tab UI is I |
| 45 | V | `PeersShowOnlyTheCurrentOwnersSessions` |
| 48 | V | `RemovingLastProfileReturnsToSetup`, `AccountCanBeAddedAgainAfterRemovingTheLastOne` |
| 50 | I | all accounts in the active data root, each card labelled with its account email or name |
| 52 | I | release MSI blocks downgrades |
| 55 | V | live tests report as skipped; junction fallback replaces the early return |
| 03 | V | `F03_OnlyACompletedWriteWithMatchingContentIsConfirmed`, `F03_FailedWriteIsNotEvidence` |
| 09 | V | `F09_GitPushNeedsSendGrantForThatRemote`, `F09_RemoteChangesAndUnknownDestinationsAreRefused`, `F09_DownloadGrantDoesNotAllowSending` |
| 10 | V | `F10_ProtectionRequiresHelperAndCapabilities`, `F10_ProtectionIsVerifiedOnlyAfterAHookArrives` |
| 11 | V | `F11_SecondWriterIsHeldEvenWhenFirstIsNotBusy` |
| 19 | V | `F19_SimilarPromptDoesNotMarkDeliveryAndOrphansNothing`, `F19_OtherConversationDoesNotMarkDelivery`, `F19_ExactTextInSameConversationIsDelivered`, `F19_UnacknowledgedSendBecomesUncertainAndManualSentIsResultUnknown` |
| 20 | V | `F20_StopWithoutProofKeepsQueueClosed`, `F20_UserCanConfirmStopOnlyWithACleanPrompt` |
| 23 | V | renderer "23" checks (delayed snapshot, duplicate, skipped batch, one eviction marker), `F23_EvictedResyncReturnsEverythingRetained` |
| 25 | V / I | `F25_QueuedWorkWithoutAProcessIsStartedAutomatically`, `F25_AutoStartFailureIsVisibleNotSilent`, `F25_ReadySendWaitsForVerifiedIdentityThenDispatches`; transfer receive with a real CLI is I |
| 28 | V | `F28_SharedSignInSharesUsage`, `F28_IdentityChangeHoldsWorkAndClearsUsage` |
| 30 | V | `F30_HandoverCarriesFullGoalOwnerNotesAndQueuedText`, `F30_MissingFactsAreMarkedUnknown` |
| 34 | V | `F34_OwnershipAndQuietAreExplicit`, `F34_ResumeOfUnverifiedConversationIsRefusedButCopyIsAllowed` |
| 37 | V / I | `F37_ExchangeDecodingHandlesBomsAndRejectsBrokenUtf8`; live Notepad++ save/delete is I |
| 38 | V | `F38_StorageCountsEveryCategoryAndStopsCaptureAtTheLimit`, `F38_ReservationsWithinBudgetSucceed` |
| 40 | V | `F40_FileLinkOffersAChoiceWhenSeveralVersionsExist` |
| 46 | V | `F46_TurboKeepsOneNoticePerActionWithRedaction` |
| 47 | V | `F47_TurboIsNotLaunchedWithoutApproval`, `F47_ModeChangeWhileStoppedReportsNextStart` |
| 49 | V / I | `F49_ApiKeyShapeIsCheckedBeforeSaving`, `F49_SignInStateDistinguishesNotSignedIn`, `F10_ProtectionRequiresHelperAndCapabilities` (readiness); clean Windows profile run is I |
| 51 | V / I | `F51_PrivateFolderAndSingleInstanceLock`, `F51_SecondCoordinatorOnSameDataIsRefused`; second Windows user needs a VM, I |
| 53 | V / I | `F53_RestoreTabsSettingIsHonored` (both values); idle switch and live editor settings are I |
| 54 | V | `F54_InstructionStatusFollowsEvidence`, `F54_ExcludedAndDetectedWithoutRun` |
| 56 | V | `F56_CheckpointRestoresWholeFileAndExpires`, `F56_CheckpointApplyRefusesStalePreview`, `F56_SelectedLineUndoKeepsOtherLines` |
| UX3 | V / I | `renderer_checks.py` `UX3-*` (Esc closes Changes without Stop, docked panel keeps Send clickable, panel survives widening, memo beside Changes, full-width conversation, tab keyboard pattern, menu shortcuts, spelling replacement, wording, settings groups, light contrast, start screen); `AllowForThisSessionSendsOnlySessionScopedAllowRules`. Real Windows text suggestions, Narrator and live CLI session rules are I |
| UX4 | V / I | `renderer_checks.py` `UX4-*` (ghost prompt suggestion with Tab/Right arrow and dismissal, tool cards open with Collapse/Expand all, ordered image gallery with one-line captions and lightbox, follow/stop scrolling with one accessible jump button, amber-on-dark ink in conversation and message box, green spinning busy wheel, no tab numbers or mode button), `S1`, `AUD6/UX3`, `A3`; `AfterATurnTheFiveHourAndWeeklyLimitsAreReadWithGetUsage`, `UsageRepliesAcceptFractionsPercentagesAndNestedWindows`, R2 dependency messages by name. The real `get_usage` / `prompt_suggestion` shapes from the live CLI and the DWM caption on screen are I |
| UX5 | V | `renderer_checks.py` `UX5-1` (Up/Down step through the session's sent prompts newest first with repeats collapsed, typed text is never replaced, an edited recalled prompt is kept) |

## R2 verification plan

See [verification scope](CAPABILITIES.md#verification-scope). Each last column identifies the remaining evidence.
Tests are in `test/AgentsToTabs.Tests/R2Tests.cs` unless named otherwise.

| ID | Item | Status | Changed / evidence | Still needed |
|---|---|---|---|---|
| R2-01 | Project Mode trustworthy | Blocked | Project mode is labeled "policy-enforced, not an OS sandbox" | Windows containment prototype and disposable-profile test |
| R2-02 | Network direction | Partially implemented | Download / send grants (first audit) | Mediated network boundary, local endpoint fixture |
| R2-03 | Git within approved repos | Partially implemented | Push only to the project's own remote (first audit) | Disposable bare-repo fixture for push, fetch, redirect |
| R2-04 | Grants removed on ownership change | Implemented, awaiting verification | `Reclaim` always clears grants, checks source, destination and generation; `CommitTransfer` stores `CommittedGeneration`. `R2_04_ReturningOwnerInheritsNoGrants`, `R2_04_RecipientThirdAccountAndDoubleReclaimAreRejected`, `R2_04_OldTransferCannotBeReclaimedAfterOwnershipMovedOn`, `R2_04_ExternalReturnClearsGrants` | Restart journey in the desktop host |
| R2-05 | Mirrors read-only | Implemented, awaiting verification | One host check (`MissionMutations`, `MutationProblem`) for every session change, stopped sessions too; one controller per mission survives run exit; closing a mirror never stops the worker; mirror editor is read-only. `R2_05_EveryMutationIsRefusedFromAMirror` (each mutation, running and stopped), `R2_05_StoppedSessionKeepsOneControllerAndTakeControlMovesIt`, `R2_05_ControllerSurvivesRunExitAndClosingAMirrorKeepsTheWorker` | Real WebView2 keyboard and paste test |
| R2-06 | Authorize each request | Partially implemented | `RequestSchema` refuses requests missing required ids; replies that finish after an account switch are dropped (`stale`); grant changes need the current owner; `R2_06_*` tests | Host-bound window identity per request, full snapshot scoping review, A/B canary run on the desktop |
| R2-07 | Protection and readiness | Partially implemented | `ProtectionVerified`, Claude readiness states (first audit) | Fake-CLI proof per state |
| R2-08 | Windows-user separation | Blocked | Private folder ACL and instance lock (first audit) | Second Windows user on a VM |
| R2-09 | Diagnostics privacy | Partially implemented | Redacted command logging (first audit) | Canary scan of logs, events and exports |
| R2-10 | Permission lifetimes | Implemented, awaiting verification | `GrantLifetime` resolves Once (one tool use, bound to its id), This session (ends with its processes), Until tomorrow (local midnight, DST-safe) and Always for launch, hooks, display and pruning. `R2_10_OnceGrantAuthorizesExactlyOneOperation`, `R2_10_SessionGrantEndsWithItsProcessAndNeverReachesAnotherLaunch`, `R2_10_UntilTomorrowEndsAtLocalMidnightAndIsRemoved`, `R2_10_EndOfDayHandlesDaylightSavingChanges`, `R2_10_RevokeTakesEffectBeforeTheNextOperationAndLegacyGrantsKeepTheirTime` | Sleep / resume and restart journey with the fake CLI |
| R2-11 | Exact queued prompt match | Implemented, awaiting verification | `PromptPayload.Canonical` is the one payload both sent and matched (line endings only; whitespace, Unicode and code indentation must match exactly); a turn end from another conversation is ignored; terminal fixture prompts keep origin `terminal`. `R2_11_OnlyTheExactPayloadMatches` (equal 100-char prefix, indentation, accents), `R2_11_ExactUnicodeAndLineEndingsMatch`, `R2_11_TurnEndFromAnotherConversationDoesNotCompleteWork`, `R2_11_DirectTerminalPromptHasItsOwnProvenance` | Fake-CLI disconnect journey |
| R2-12 | Honest Stop | Implemented, awaiting verification | The 6-second fallback task is gone; `StillStopping` uses the injected clock and the tick; the tab shows Still stopping with Wait, Claude has stopped and a described Force stop that ends only that run. `R2_12_StopWaitsOnTheFakeClockAndNeverMarksReadyByItself`, `R2_12_ForceStopEndsOnlyThisRun`, `F20_*` | Fake-CLI long tool action, real process tree |
| R2-13 | Input serialization | Implemented, awaiting verification | Production uses [stream JSON](03-terminal-and-launch.md). In the terminal fixture, paste and Enter run under the run's input lock; `SubmitPrompt(text, safeToEnter)` rechecks question, stop, readiness, op and ownership before Enter and otherwise withholds Enter and marks the item delivery unknown. `R2_13_QuestionBetweenPasteAndEnterWithholdsEnter`, `R2_13_StopBetweenPasteAndEnterWithholdsEnter`, `R2_13_NormalDispatchStillSubmitsOnce` | ConPTY menu fixture for legacy path, desktop IME for chat |
| R2-14 | Stop & Edit | Implemented, awaiting verification | Only the correction draft created by Stop & Edit (`Mission.StopEditDraftId`) can pass the hold; the tab shows the stopped request, waiting count, Edit correction, Cancel correction (keeps text as recovered, queue stays paused) and Resume remaining queue (clears only this hold). `R2_14_CorrectionGoesFirstAndTheRestWaitsForExplicitResume`, `R2_14_OtherCorrectionsCannotPassTheHold`, `R2_14_CancelKeepsTextAndBacklogPaused`, `R2_14_ResumeClearsOnlyTheStopEditHoldAndSecondStopReusesTheCorrection` | Desktop journey with diff review |
| R2-15 | Start eligible stopped missions | Implemented, awaiting verification | Tick starts eligible stopped missions (no tab needed) up to `MaxConcurrentStarts`; `StartRun` is idempotent under the lock; failures back off 2, 4 min, then pause with a Retry notice (`RetryStart`). Held, handed-over or paused work never starts by itself. `R2_15_EligibleStoppedMissionStartsOnceWithoutAVisibleTab`, `R2_15_HeldOrHandedOverWorkNeverStartsByItself`, `R2_15_FailedStartsBackOffThenPauseWithRetry`, `R2_15_StartsRespectTheConcurrencyLimit`, `F25_AutoStartFailureIsVisibleNotSilent` | Fake-CLI reset and A→B→A journey |
| R2-16 | First writer protected | Implemented, awaiting verification | Reservations are renewed on every tick while the writer is live and busy, kept in stable order, and released only by the matching tool-use id; a crashed writer leaves them uncertain. `R2_16_LongWriteStaysProtectedAndOnlyItsOwnCompletionReleasesIt`, `R2_16_CrashedWriterLeavesTheFileProtectedUntilReviewed`, `F11_*` | Rename and external-editor cases with the fake CLI |
| R2-17 | Duplicate external writers | Implemented, awaiting verification | `ExternalActivityFor` = active (recent write) / uncertain (another claude.exe not started by this app, or probe unavailable) / closed; uncertain needs an explicit "I closed it" that a newer transcript write revokes; first open refuses while another Claude Code runs. `ProcessTable` (Toolhelp snapshot). `R2_17_OldTranscriptWithAnotherClaudeRunningIsUncertainNotWritable`, `R2_17_RecentWriteIsActiveAndCannotBeConfirmedAway`, `R2_17_ExplicitConfirmationAllowsOneResumeAndANewWriteRevokesIt` | Real external terminal fixture |
| R2-18 | Reconnect without lost output | Implemented, awaiting verification | Watermark, pending buffer during attach, duplicate trimming, gap resync and eviction marker (second audit); host flushes output before exit. Renderer checks: `23 Delayed snapshot...`, `23 Evicted output...`, `R2-18 A character split across two batches...`, `R2-18 After the run is replaced...` | Desktop mirror and account-switch journey, memory over many runs |
| R2-19 | Verify completion before dependents | Implemented, awaiting verification | Completing a busy session or one with queued prompts is refused with the list of tabs it would release; Complete anyway is an explicit override (logged). Artifact waits ignore a file that already existed (`ArtifactBaseline`). Two blockers, cycles and reopen re-hold. `R2_19_BusyCompletionNeedsAnOverrideThatNamesTheWaitingTabs`, `R2_19_TwoBlockersReleaseOnlyWhenBothAreDoneAndReopenHoldsAgain`, `R2_19_PreExistingArtifactDoesNotSatisfyTheWait` | Check-result condition (no check runner yet); desktop navigation |
| R2-20 | Dependencies through transfer | Implemented, awaiting verification | `Dependencies.Remap` rebuilds waits after all received ids exist: selected blockers map to the recipient's copy, left-behind ones become anonymous `left-behind` waits (no title or id) that only Remove wait clears. `R2_20_DependenciesFollowTheTransferAndPrivateBlockersStayAnonymous`, `LeftBehindBlockerKeepsReceivedSessionInReview` | Repeated transfer recovery after a crash |
| R2-21 | Meaningful API spend | Implemented, awaiting verification | `CostLedger` sums cumulative readings per run (reset-safe, ordered, per currency, 7 days); header shows tab and 7-day account totals. `R2_21_CumulativeReadingsAreNotDoubleCounted` (1, 1, 3 + 2 = 5), `R2_21_ResetsStaleReadingsAccountsAndMissingValues`, `R2_21_StatusLineCostFeedsTheLedger` | Fake CLI stream cost journey. Status-line tests cover the alternate input. |
| R2-22 | Usage freshness | Implemented, awaiting verification | Per-metric SeenAt; `R2_22_*` tests; header shows each bar's reading time | Desktop check of the freshness labels |
| R2-23 | Duplicate billing identities | Implemented, awaiting verification | `SameIdentity` sharing; `R2_23_SharedAllowancePausesBothProfilesButNotADistinctOne`; billingScope in snapshot | Two real sign-ins of one Anthropic account on a VM |
| R2-24 | Limit recovery | Implemented, awaiting verification | `Refusals.Classify`, persisted `ProviderBlock`; `R2_24_*` tests (6 kinds, throttle release, spend cap survives success) | Fake CLI fixture emitting each refusal text |
| R2-25 | Account-wide near-limit decision | Implemented, awaiting verification | `R2_25_*` boundary tests; `affectedProjects` in banner incl. background tabs | Desktop check of the banner list |
| R2-26 | Identity changes visible | Implemented, awaiting verification | ConfirmedPrincipal + IdentityRevision; `R2_26_*` tests (restore, stale confirm, unrelated holds kept) | Real /login switch on a VM |
| R2-27 | Account removal guidance | Implemented, awaiting verification | `PlanRemoval`, `ReleaseProject`; `R2_27_*` tests; dialog lists blockers with Release / Transfer | Desktop walk-through of the removal dialog |
| R2-28 | Single-file handover | Implemented, awaiting verification | Blockers, unknowns, start commit, redaction, per-mission continuations; `R2_28_*` tests | Fresh-reviewer read of a generated file |
| R2-29 | Stale transfer approvals | Implemented, awaiting verification | Plan fingerprints + binding + 15 min single-use; `R2_29_*` tests (changed session, expiry, receiver, double commit) | Desktop: preview left open while another tab works |
| R2-30 | Handwritten handover notes | Implemented, awaiting verification | In-place merge, private bases, conflicts with explicit choice, marker checks; `R2_30_*` tests (3 saves, merge, overlap, missing base, damaged markers) | Desktop: external edit before and during review |
| R2-31 | Interrupted handovers | Implemented, awaiting verification | Durable stages + startup reconcile; `R2_31_*` tests kill at publishing / published / transaction, restart twice | Kill a disposable app at each boundary on a VM |
| R2-32 | Review drafts for closed tabs | Implemented, awaiting verification | `DeliverCard` reopens closed tab, one review draft, stale reasons; `R2_32_*` tests | Desktop: close tab 5, use Send to tab 5 from tab 2 and verify no automatic send |
| R2-33 | Who changed a file | Implemented, awaiting verification | Intent vs outcome, `external` kind, confirmed-only undo; `R2_33_*` tests | Two agents + external editor against an independent event log |
| R2-34 | Undo while running | Implemented, awaiting verification | Restores moved into the Coordinator; they wait for a session writing the same file and lock the files while restoring. The history window is bound to the session and tab that opened it, so a former controller cannot undo from an old window. `R2_34_UndoWaitsForAWriterOfTheSameFile`, `R2_34_AgentWritesAreDeniedWhileAFileIsBeingRestored`, `R2_34_FormerControllerCannotUndoFromAnOldWindow` | Fake-CLI journey with the real popup |
| R2-35 | Open the clicked historical edit | Partially implemented | Rename following, no false latest, chooser; `R2_35_*` tests | Terminal output ranges are not bound to change ids; the chooser is the fallback |
| R2-36 | Retained history reachable | Implemented, awaiting verification | `HistoryStore.Page` cursors; `R2_36_*` (2,501 rows, insert while paging); renderer check reaches oldest of 401 | 10,000-row desktop run with background edits |
| R2-37 | Line selection and checkpoints | Implemented, awaiting verification | Line selection, BOM, 3-file named checkpoint; `R2_37_*` + `F56_*` tests | Desktop keyboard selection walk-through |
| R2-38 | Crash during multi-file restore | Implemented, awaiting verification | Journaled restore + startup reconcile; `R2_38_*` (crash after 1 and 2 files, finish/rollback, external edit kept, restart twice) | Kill a real app midway on a VM |
| R2-39 | Seven-day cleanup, adaptive storage | Implemented, awaiting verification | `Retention.Inventory` kept/removable, budget on removable, log cleanup; `R2_39_*`, `F38_*` | Eight-day simulated workload compared with real files |
| R2-40 | Lossless Notepad++ sync | Implemented, awaiting verification | Stored exact base, last-moment check, closed-app merge, late save → recovery; `R2_40_*` tests | Real Notepad++ in a disposable Windows profile |
| R2-41 | Conflict comparison | Implemented, awaiting verification | Per-part conflict dialog, marker blocking, both originals kept; `R2_41_*` test | Keyboard-only and pointer resolution on the desktop |
| R2-42 | Drafts persist before transitions | Partially implemented | Ordered saves, Retry, successor text, host flush on exit; `R2_42_*` test | No automatic flush before account switch/tab dispose beyond fire-and-forget save; crash checkpoints rely on autosave |
| R2-43 | Room to type | Implemented, awaiting verification | Editor gets room first (minimum 144 px, 120 px below 500 px height); renderer checks measure computed line height and padding: 3 lines at 1200×800 and 800×580, ≥ 2 at 560×420, with a note open | Desktop run at 100–200 % scaling; per-view full-screen editor |
| R2-44 | Controls reachable | Partially implemented | Renderer check: no page-wide horizontal scroll at 1200×800, 800×580, 560×420; existing More menu and send button checks | Overflow menu for header at 200 % scaling, keyboard reachability walk-through |
| R2-45 | Navigate without stealing focus | Implemented, awaiting verification | Navigate only when a tab is fully released (no other holds), once, lowest priority value first; zero idle threshold suggests only. Switching waits while minimized, another window has focus, a dialog/menu is open, resizing, selecting or typing; Go now / Dismiss stay until used; `R2_45_*` tests | Desktop focus test with IME and composer input |
| R2-46 | Settings have effect | Partially implemented | Unused `EditorTheme` removed; `DraftCheckpointSeconds` now sets the autosave delay; `R2_46_EverySettingHasARuntimeConsumer` fails if a setting has no consumer | Per-setting restart behaviour in a VM (sign-in launch, Never start) |
| R2-47 | Useful notifications | Partially implemented | Expired targets and unknown actions show a fallback instead of doing nothing; Turbo events per tool (first audit) | Typed action payloads, read/resolved/dismissed split, notification walk-through |
| R2-48 | Turbo matches the process | Implemented, awaiting verification | Temporary Turbo ends when the start fails, the process exits or it is stopped; default Turbo applies only to new sessions; factory default Project; `R2_48_*` tests | Fake-CLI proof that the replacement process reports the mode |
| R2-49 | Beginner first prompt | Partially implemented | Onboarding readiness and component checks (second audit); instruction status for CLAUDE.md / AGENTS.md (first audit) | Resumable wizard, WebView2-missing native message, clean-VM walk-through with a human tester |
| R2-50 | End-to-end journeys | Partially implemented | In-process `FakeTerminal`, simulated Node DOM, mocked Edge host and separate [installed CLI with fake API](12-build-test-install.md#tests). Isolated WebView2 checks cover individual interactions. | Fake CLI fixture, full desktop automation, clean VM installer, Release configuration and journeys 1–12 |

The renderer audit checks in test/ui/renderer_checks.py cover session actions, setup, keyboard focus, handover notes, questions, settings and change history.

PreferencesTests and renderer_checks cover validated backups, consent, independent startup, settings layout, update failures, release impact, threshold warnings, keyboard editing, masking, storage, search and theme selection. Windows registration, live accounts and assistive technology still require manual checks.
