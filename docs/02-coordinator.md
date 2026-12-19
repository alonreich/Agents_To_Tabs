# 02 · Coordinator

Source: `src/AgentsToTabs.Core/Coordinator/` · Model: `src/AgentsToTabs.Core/Model/Models.cs` · Tests: `test/AgentsToTabs.Tests/CoordinatorTests.cs`

## Partial files

| File | Responsibility |
|---|---|
| `Coordinator.cs` | Options (`CoordinatorOptions`: paths, hook exe, test seams `StartTimers`, `ClaudeExeOverride`, `Clock`), in-memory dictionaries, `Start` (load docs, recovery, hook server, Claude detection, timers), `RecoverAfterRestart`, `ShutdownAsync`, Save* helpers, `Hold`/`Release`, `AddNotice` (coalesced by `GroupKey`), settings, `RunCleanup`, events. |
| `Coordinator.Workspace.cs` | `OpResult`; accounts (add/verify/switch/remove, billing confirmation); `ClaimProject` (canonical path + folder identity, per-account records, see [08](08-handover-ownership.md)); `NewSession`, `OpenMission`; views/tabs (activate, reorder, layout, `QueryClose`/`CloseView`, `ReopenClosed`); rename, priority, pin, archive. |
| `Coordinator.Runs.cs` | `StartRun`/`StopRunAsync`/`OnRunExited`; `TerminalInput`/`Resize`/`Snapshot` (lease validated); `TakeControl`; `SetMode`; `HandleHookAsync` and per-event handlers; change attribution (`confirmed`/`possible`/`unknown`); capture start/stop. |
| `Coordinator.Queue.cs` | `Submit`, `EditQueued`, `CancelQueued`, `ReorderQueue`, `ResolveDelivery`, `Stop(andEdit)` (no timer; `StillStopping` after `StopConfirmWait` on the injected clock), `ConfirmStopped`, `ResumeAfterStopEdit` / `CancelCorrection` (only `Mission.StopEditDraftId` passes the `stop-edit` hold), `ResumeQueue` (manual and restart holds, not `stop-edit`), `PauseAll`, `ResumeEligible` (restart holds only, optional mission list), `ResumeAll` (manual + restart holds), `RestoreQueued` (undo a cancel within 10 min), `WaitFor`, `MarkComplete` (refuses a busy mission or one with queued prompts unless `overrideActive`, returning the dependents it would release), `Reopen`, `RecordUsage`/`EvaluateUsageLocked`/`AnswerUsage(decisionId)` (answers only the shown decision; never changes per-session auto-resume), `Tick`. |
| `Coordinator.Resume.cs` | Exit kinds (`ExitUser`/`ExitWindows`/`ExitRunning`), `LastExitByUser`, `PrepareForSystemShutdown`, `EnqueueContinueLocked`, sleep detection (`CheckForSleepLocked`, `ResumedAfterPauseLocked`), continue after a dropped connection, `Plural`. |
| `Coordinator.Drafts.cs` | See [09-drafts-editor](09-drafts-editor.md). |
| `Coordinator.Coordination.cs` | Peer rows/digests, coordination cards (`DeliverCard` resolves the recipient by mission id, reopens or focuses its controller tab without starting it, creates one `incoming-card` review draft and returns `Data.viewId`; archived, moved or foreign-owned recipients mark the card `stale` and keep the edited text), `ResumeExternal`, grants. |
| `Coordinator.Finder.cs` | `Search` across accounts, including [external sessions and copy-only results](03-terminal-and-launch.md#external-sessions-externalsessionscs). |
| `Coordinator.Ownership.cs` | See [08-handover-ownership](08-handover-ownership.md). |
| `Coordinator.Finder.cs` | `finder.search` → `Search` across accounts. With external discovery enabled, the all, external and recent filters also search external sessions. `DiscoverCached` caches discovery per config directory for 15 seconds. Only verified, quiet external sessions can resume directly. Others are copy-only. See [session deletion](#session-deletion). |
| `Coordinator.Data.cs` | App-data removal (see [05](05-storage-and-security.md)). |
| `Coordinator.Snapshot.cs` | Active workspace tabs plus account metadata (ID, alias, color, kind, billing, email, usage and attention), counts and weekly metrics across accounts. Separate [gallery requests](BRIDGE.md) can cross accounts. |

## Session deletion

Stop a running session first. `finder.remove` and `archive` invoke `Coordinator.DeleteSession`. The tab closes immediately. A persisted `PendingSessionDelete` (`session-delete`) prevents reopening. `session.undoDelete` calls `UndoSessionDelete` during the 60-second `SessionUndoWindow`.

After the window or at exit, `CommitSessionDelete` removes the session, queue, drafts, cards, checkpoints, dependencies, workspace views and memo. After a crash, pending deletions finish at the next start. `ClaudeSessionFiles.Delete` removes the matching transcript, subagent folder, todos, file history, session environment, tasks, debug files and matching `history.jsonl` entries. For Codex (`PendingSessionDelete.Provider = Codex`) `CodexSessionFiles.Delete` removes only `rollout-*-<id>.jsonl` files under `sessions` and `archived_sessions` of the account's `CODEX_HOME`, plus `~/.codex` (`ExtraDirs`) when the chat was continued from there or listed from there. Keep the [session ID and account-root checks](THREAT-MODEL.md). See [UI controls](10-web-ui.md#sessions).

## Persistence

Missions, queue items and other document records use JSON in `docs` (kind, id, account). Changes, blobs, revisions, usage, events, journals and manifests have [dedicated tables](05-storage-and-security.md#database-dbcs). Helpers `SaveMission`, `SaveQueue`, … write through immediately. Queue text and drafts are encrypted per account (`Protector`). See [05-storage-and-security](05-storage-and-security.md).

## Holds

`Mission.Holds` is a set of `HoldKinds` (usage-5h, usage-week, usage-exhausted, ownership, conflict, dependency, review, manual-pause, billing, permissions, restart, stop-edit, delivery-uncertain, transfer). Dispatch and automatic start require all applicable holds to clear. Only the designated correction (`Mission.StopEditDraftId`) at the front of the queue may pass its own `stop-edit` hold. Every other hold still applies and the backlog waits for explicit resume. `HoldKinds.DisplayOrder` + `Describe()` produce the wait reason shown in the UI. Add a new hold: constant + DisplayOrder + Describe + the single rule that clears it.

## Queue lifecycle

`QueueMachine` (Domain) defines legal transitions per actor (User / Scheduler / Evidence / Recovery):
`Approved → Reserved → DispatchAttempted → Submitted → Processing → Finished|Failed|Interrupted`, plus `Blocked`, `Canceled`, `DeliveryUncertain`, `ResultUnknown` (user said "it was sent").
- `Tick`: expires silent leases, turns dispatches still pending after 25 s without confirmation into `DeliveryUncertain` (+ hold), asks `Scheduler.Plan` for candidates (ready = `Ready`, identity verified, no unconfirmed stop), dispatches under `Run.InputLock` after `FinalDispatchCheckLocked` (failure returns the item to `Approved`), then auto-starts missions with approved work and no process (`AutoStart`).
- `OnUserPromptSubmit` (hook) confirms delivery only for exactly the dispatched text in the same run and conversation; a different prompt makes the pending dispatch `DeliveryUncertain`. An ordered stream `result` can also confirm a pending `DispatchAttempted` when the hook is absent. `result`, `Stop`/`Interrupt` evidence finishes the turn and clears `StopUnconfirmed`.
- `Stop` sets `StopUnconfirmed` at once; nothing is dispatched until a turn-end event or `ConfirmStopped` (user, only after checking the conversation is idle), which also ends the outstanding item (`interrupted`, or `delivery uncertain` if never confirmed) and clears `OutstandingOpId`.
- `Submit` writes the queue row before adding it to memory; a failed write sends nothing. Queue edits, cancel and undo update memory only after saving. Resends store the original and replacement in one transaction. Restored (`RestoreQueued`) and resent (`ResolveDelivery resend`) copies keep their attachments. A repeated `UserPromptSubmit` for the item already processing (same `prompt_id`, or same text without one) is ignored. Closing a tab with *Stop* adds a manual pause even when no process runs.
- `DeliveryUncertain` is resolved only by the user (`ResolveDelivery`: sent → `ResultUnknown` / resend / discard).

## Restart recovery

Read `ui.clean-exit` (1 after `ShutdownAsync`) and `exit-kind` (`running` while open, `windows` after `PrepareForSystemShutdown`, `user` on explicit exit). [Sign-in launch](11-desktop-host.md) is a separate decision.

`RecoverAfterRestart` returns Reserved to Approved, marks DispatchAttempted as DeliveryUncertain and Submitted/Processing as Interrupted. Busy work is flagged interrupted.

| Previous exit | Settings | Once the app opens |
|---|---|---|
| Unclean or Windows | ResumeAfterWindowsRestart on (default) | `PickedUpAfterSystemStop` reopens tabs even with tab reopening off. No restart hold. Show “Picked up after Windows restarted”. |
| Any other case | AutoResumeAfterRestart off (default) | Hold interrupted or pending work for review. Resume interrupted releases only the restart hold. |
| Any other case | AutoResumeAfterRestart on | “Auto-send queue after reopening” skips that hold. It creates no continuation. |

Only pickup puts `ContinueAfterRestartText` (origin `pickup`) first for open, started missions previously Busy, AwaitingInput or Stopping without uncertain delivery. `Tick` resumes with `--resume`. All other holds remain. Unknown delivery always needs a user decision.

Sleep (`Coordinator.Resume.cs`): `Tick` compares `Environment.TickCount64` between ticks; a gap over `SleepGap` (30 s) calls `ResumedAfterPauseLocked`, which shifts `DispatchAttemptAt` of in-flight items by the gap (no false *delivery unknown*) and refreshes every lease. `ControlLease.Heartbeat` gives control back to the view that lost it by expiry (`LastControllerViewId`) when nobody else took it, so no *Take control* click is needed after waking. A turn that fails with a connectivity error (`Refusals` Connectivity) gets a continue prompt (`ContinueAfterNetworkText`, `Origin = network`) at most `MaxNetworkContinuesPerHour` (3) times per hour per session; it is sent after the provider block's short retry pause. `ReconcileTransfers` handles transfers interrupted after publication.

## Adding a new operation

1. Under `_gate`, validate the account and any required ownership generation and control lease. Prepare the change, persist related writes in one transaction, then publish the saved state and call `Changed()`. Return `OpResult`. On failure roll back staged changes and keep the previous state visible. Never dispatch an unsaved queue item. Keep file reads, hashing, blob writes and transcript scans outside `_gate`: copy what you need under the lock, do the I/O, then lock again and recheck (see `CreateCheckpoint`, `WrittenFileHash`, `Search`, `ResumeExternal`).
2. Register the request and enforce [bridge scope](BRIDGE.md) in `RequestSchema` and `Bridge.cs`.
3. UI call via `call("name", args)` in `web/src`.
4. Test in `CoordinatorTests.cs` (use `CoordinatorFixture`, `start: false` to avoid launching Claude). For runs and hooks pass a fake `ITerminal` factory (`new CoordinatorFixture((_, _) => new FakeTerminal())`, see `AuditRemainingTests`) and send events with `HookForTests`.

`Coordinator.Access.cs`: `BelongsTo(account, kind, id)`, `ControlProblem(account, mission, viewId)`, `RunAccount`. See [guard exceptions](BRIDGE.md). `RecoveryFor(accountId)` computes live counts for that account without titles.
