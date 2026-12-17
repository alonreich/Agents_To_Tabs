# 07 · Usage limits, scheduling and dependencies

Source: `src/AgentsToTabs.Core/Domain/UsageDecisions.cs`, `Scheduler.cs`, `Dependencies.cs`; coordinator glue in `Coordinator.Queue.cs` · Tests: `UsageEvaluatorTests`, `SchedulerTests`, `DependencyTests`, `CoordinatorTests`

## Usage source

Headless sessions report usage through `rate_limit_event` stream lines (`rateLimitType` five_hour/seven_day, `utilization`, `resetsAt`) and `result` (`total_cost_usd`). A stream event only carries the window being measured, so after each turn a throttled `get_usage` control request reads the five-hour and weekly windows together; see doc 04. The status line below is not run in print mode and applies only to terminal launches. Claude Code's status line JSON (via the hook exe, every 30 s): `rate_limits.five_hour/seven_day.used_percentage` + `resets_at`, `context_window.used_percentage`, `cost.total_cost_usd`. Subscription percentages appear only after the first API response of a session. `RecordUsage` ignores out-of-order samples and carries forward a metric only while its window is open; each metric keeps its own reading time (`FiveHourSeenAt`, `WeeklySeenAt`), so an inherited value can never prove a reset. Verified identities that share a principal (`SameIdentity`) receive the same observation and decisions; unverified profiles never share.

Only the account-wide seven_day event updates weekly usage. Model-specific events cannot replace it. The snapshot hides percentages after their reset until a new reading arrives. Each subscription meter uses its own sample time.

At startup the Coordinator restores unexpired readings for the same verified profile and identity revision for display only. These values never prove a reset or release a hold. Removing usage history clears the saved display. Active and idle subscriptions can refresh through Claude Code’s get_usage control request without a prompt. The host reuses a live worker or starts a nonpersistent one in the app runtime folder without tools, settings sources or external MCP configuration. Checks run after discovery, on switching, and when readings age past five minutes. Results are discarded after an identity change. A reported 0% five-hour window without a reset is cached for at most five minutes. The CLI reports utilization_precise in percentage points, including values below 1%.

## Provider refusals (`Domain/Refusals.cs`)

`Refusals.Classify` sorts a turn-end failure into SubscriptionLimit (counts as exhaustion), ApiSpendCap, Billing, Authentication, Throttle or Connectivity. All but SubscriptionLimit create a persisted per-account `ProviderBlock` (`provider-block` docs) and a `provider-refused` hold on every open mission of that account, including missions created later. Throttle and Connectivity clear on tick after the retry-after time (or 60 s / 30 s) with doubling backoff up to 1 h. Spend cap, billing and sign-in failures need **Recheck** (`RecheckProvider`, bridge `provider.recheck`); a later successful event does not clear them.

## Decision rules (`UsageEvaluator.Evaluate`)

1. **Exhaustion wins** (≥ 100 % or subscription-limit refusal): `usage-exhausted` hold; Continue is not allowed; no new transfer.
2. **Weekly ≥ `WeeklyThreshold` (98 %)**, any distance to reset: decision required (`usage-week` hold).
3. **5-hour ≥ `FiveHourThreshold` (95 %) with ≥ `FiveHourMinRemainingHours` (2 h) left** (or unknown reset): decision required (`usage-5h` hold).
4. `Hint90` between 90 % and the threshold (no hold).
- One decision per window (`SameWindow` tolerance 15 min; unknown boundary = same window, so a second Continue is never granted by a moved estimate).
- A fresh observation after the recorded reset that shows a new window or a value below the trigger clears **only that window's** decision; the metric's own reading time must be after the reset.
- The decision banner lists every affected project and tab, background tabs included (snapshot `usage.affectedProjects`).

## Identity and removal

- `VerifyAccountLocked` compares the signed-in principal with `Account.ConfirmedPrincipal`. A change adds a `billing` hold, drops usage figures, bumps `IdentityRevision` and records `PreviousEmail`; signing back into the confirmed identity releases it. `ConfirmBilling(accountId, revision)` refuses a stale revision.
- Readings older than 5 min are stale: existing holds are kept, nothing new is decided.
- `AnswerUsage(continue|handover, autoResume)`; with auto-resume off, missions get `manual-pause` when the hold clears.

### Account removal

- `PlanRemoval` lists running workers, unknown deliveries, queued prompts, drafts, owned projects, unfinished transfers and blockers. `ReleaseProject` (owner only, nothing running, no transfer) clears ownership and grants, archives the account's sessions there and cancels their queue. `RemoveAccount` refuses while any blocker remains, then archives sessions, cancels queued prompts and deletes the account in one transaction; project files are never touched.

## Scheduler

`Order`: exclude missions that are not ready or have [blocking holds](02-coordinator.md#holds) → priority (Critical, Normal, Low) → FIFO by waiting time → mission id. Anti-starvation moves the oldest Low item first after `StarvationLimit` (10 min) or after several higher starts. `Plan`: one start per project per round, at most `MaxConcurrentStarts` (minus resource pressure), staggered by `Stagger` (`StaggerSeconds`, 3 s).

Stopped missions with approved work and no [blocking holds](02-coordinator.md#holds) are started by `Tick` → `AutoStart` (a background tab is opened if none exists), at most `MaxConcurrentStarts` minus runs still opening. A failed start retries after 2 and 4 minutes (`AutoStartBackoff`), then the mission gets a `manual-pause` hold and a notice with **Retry** (`RetryStart`).

## Dependencies (Wait for tab)

`ValidateLink` rejects self-links and cycles. `Link` creates a `DependencyLink` (condition "complete", optional artifact hash). `Reevaluate` sets or clears the `dependency` hold. `Suggest` proposes links from shared files and keywords.

### Navigation after completion

`MarkComplete` reevaluates dependents and adds a notice for each released dependency. It emits one `NavigateSuggestion` for the first newly released open session with no remaining holds, ordered by priority then tab number. The bridge forwards it only for the active account. The UI ignores an absent or already active tab.

`IdleNavigateSeconds` defaults to 10. Zero offers manual navigation only. With a positive delay, the UI counts quiet time from the later of the suggestion or the last interaction. Every 500 ms it checks the delay and `busyReason()`. Hidden or unfocused windows, dialogs, menus, resizing, text selection and recent typing defer the switch. **Go now** switches immediately and **Dismiss** cancels. A new eligible suggestion replaces the old one. Closing or activating the target ends the pending switch.
