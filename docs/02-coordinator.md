# 02 · Coordinator

Source: `src/AgentsToTabs.Core/Coordinator/` · Model: `src/AgentsToTabs.Core/Model/Models.cs` · Tests: `test/AgentsToTabs.Tests/CoordinatorTests.cs`

## Partial files

| File | Responsibility |
|---|---|
| `Coordinator.cs` | Options (`CoordinatorOptions`: paths, hook exe, test seams `StartTimers`, `ClaudeExeOverride`, `Clock`), in-memory dictionaries, `Start` (load docs, recovery, hook server, Claude detection, timers), `RecoverAfterRestart`, `ShutdownAsync`, Save* helpers, `Hold`/`Release`, `AddNotice` (coalesced by `GroupKey`), settings, `RunCleanup`, events. |
| `Coordinator.Workspace.cs` | `OpResult`; accounts (add/verify/switch/remove, billing confirmation); `ClaimProject` (canonical path + folder identity, overlap and ownership checks); `NewSession`, `OpenMission`; views/tabs (activate, reorder, layout, `QueryClose`/`CloseView`, `ReopenClosed`); rename, priority, pin, archive. |
| `Coordinator.Runs.cs` | `StartRun`/`StopRunAsync`/`OnRunExited`; `TerminalInput`/`Resize`/`Snapshot` (lease validated); `TakeControl`; `SetMode`; `HandleHookAsync` and per-event handlers; change attribution (`confirmed`/`possible`/`unknown`); capture start/stop. |
| `Coordinator.Queue.cs` | `Submit`, `EditQueued`, `CancelQueued`, `ReorderQueue`, `ResolveDelivery`, `Stop(andEdit)` (no timer; `StillStopping` after `StopConfirmWait` on the injected clock), `ConfirmStopped`, `ResumeAfterStopEdit` / `CancelCorrection` (only `Mission.StopEditDraftId` passes the `stop-edit` hold), `ResumeQueue` (manual and restart holds, not `stop-edit`), `PauseAll`, `ResumeEligible` (restart holds only, optional mission list), `ResumeAll` (manual + restart holds), `RestoreQueued` (undo a cancel within 10 min), `WaitFor`, `MarkComplete` (refuses a busy mission or one with queued prompts unless `overrideActive`, returning the dependents it would release), `Reopen`, `RecordUsage`/`EvaluateUsageLocked`/`AnswerUsage(decisionId)` (answers only the shown decision; never changes per-session auto-resume), `Tick`. |
| `Coordinator.Drafts.cs` | See [09-drafts-editor](09-drafts-editor.md). |
| `Coordinator.Coordination.cs` | Peer rows/digests, coordination cards (`DeliverCard` resolves the recipient by mission id, reopens or focuses its controller tab without starting it, creates one `incoming-card` review draft and returns `Data.viewId`; archived, moved or foreign-owned recipients mark the card `stale` and keep the edited text), finder `Search` (missions + verified external sessions), `ResumeExternal`, grants. |
| `Coordinator.Ownership.cs` | See [08-handover-ownership](08-handover-ownership.md). |
| `Coordinator.Finder.cs` | `Search` over all accounts (missions + sessions started outside, cached 15 s), `RemoveFromList` (`AppSettings.HiddenSessionIds`). |
| `Coordinator.Data.cs` | App-data removal (see [05](05-storage-and-security.md)). |
| `Coordinator.Snapshot.cs` | `Snapshot()` — the only state shape the UI sees; scoped to the active account; other accounts reduced to counts. |

## Persistence

Every entity is a JSON document in table `docs` (kind, id, account). Helpers `SaveMission`, `SaveQueue`, … write through immediately. Queue text and drafts are encrypted per account (`Protector`). See [05-storage-and-security](05-storage-and-security.md).

## Holds

`Mission.Holds` is a set of `HoldKinds` (usage-5h, usage-week, usage-exhausted, ownership, conflict, dependency, review, manual-pause, billing, permissions, restart, stop-edit, delivery-uncertain, transfer). A mission dispatches only with no holds. `HoldKinds.DisplayOrder` + `Describe()` produce the wait reason shown in the UI. Add a new hold: constant + DisplayOrder + Describe + the single rule that clears it.

## Queue lifecycle

`QueueMachine` (Domain) defines legal transitions per actor (User / Scheduler / Evidence / Recovery):
`Approved → Reserved → DispatchAttempted → Submitted → Processing → Finished|Failed|Interrupted`, plus `Blocked`, `Canceled`, `DeliveryUncertain`, `ResultUnknown` (user said "it was sent").
- `Tick`: expires silent leases, turns dispatches without hook confirmation (25 s) into `DeliveryUncertain` (+ hold), asks `Scheduler.Plan` for candidates (ready = `Ready`, identity verified, no unconfirmed stop), dispatches under `Run.InputLock` after `FinalDispatchCheckLocked` (failure returns the item to `Approved`), then auto-starts missions with approved work and no process (`AutoStart`).
- `OnUserPromptSubmit` (hook) confirms delivery only for exactly the dispatched text in the same run and conversation; a different prompt makes the pending dispatch `DeliveryUncertain`. `Stop`/`Interrupt` evidence finishes the turn and clears `StopUnconfirmed`.
- `Stop` sets `StopUnconfirmed` at once; nothing is dispatched until a turn-end event or `ConfirmStopped` (user, clean prompt line only).
- `DeliveryUncertain` is resolved only by the user (`ResolveDelivery`: sent → `ResultUnknown` / resend / discard).

## Restart recovery

`RecoverAfterRestart`: Reserved→Approved, DispatchAttempted→DeliveryUncertain, Submitted/Processing→Interrupted, busy missions flagged interrupted, `restart` hold unless `AutoResumeAfterRestart`. A clean-exit flag distinguishes crashes. `ReconcileTransfers` handles transfers interrupted after publication.

## Adding a new operation

1. Coordinator method: lock, validate (account, owner generation, lease if it writes to a terminal), mutate, Save*, `Changed()`; return `OpResult`.
2. Bridge case in `src/AgentsToTabs.App/Bridge.cs` (and allow-list it for diff windows only if read-only).
3. UI call via `call("name", args)` in `web/src`.
4. Test in `CoordinatorTests.cs` (use `CoordinatorFixture`, `start: false` to avoid launching Claude). For runs and hooks pass a fake `ITerminal` factory (`new CoordinatorFixture((_, _) => new FakeTerminal())`, see `AuditRemainingTests`) and send events with `HookForTests`.

`Coordinator.Access.cs`: `BelongsTo(account, kind, id)`, `ControlProblem(account, mission, viewId)`, `DraftControlProblem`, `QueueControlProblem`, `RunAccount`. The bridge calls them before every request: items of another account are refused, and mutations of a running session need the controlling view. `RecoveryFor(accountId)` computes the restart banner live for one account (counts only, no titles).

