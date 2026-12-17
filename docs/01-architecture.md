# 01 · Architecture

## Processes

```
agentstotabs.exe (WPF host, see 11 for instance scope)
 ├─ Coordinator (in-process, AgentsToTabs.Core) ── SQLite + encrypted blobs in the active data root
 ├─ WebView2 renderer(s): main window (per-account profile) + diff windows ── UI from wwwroot (virtual host)
 ├─ HookServer: named pipe (CurrentUserOnly) ◄── agentstotabs-hook.exe  ◄── Claude Code hooks
  └─ StreamWorker → PipeProcess → Job Object containing Claude Code and its children
```

- **One coordinator, one lock.** `Coordinator` (partial class across `src/AgentsToTabs.Core/Coordinator/*.cs`) serializes application changes under `_gate`. [Durable records](02-coordinator.md#persistence) live in SQLite. [Transfer previews](08-handover-ownership.md) live only in memory. Renderer preferences such as [tool card expansion](10-web-ui.md#conversation) use localStorage. The plan proposed a separate per-user coordinator process; it runs in the host process instead (documented deviation).
- **Production launch** uses unmodified Claude Code with private `--settings`, exec hooks pointing to `agentstotabs-hook.exe` and stream JSON over pipes. ConPTY, `TerminalWorker` and xterm belong to the test path. See [launch](03-terminal-and-launch.md) and [write boundaries](INDEX.md).
- **The UI has no authority.** `Bridge.cs` converts typed messages to coordinator calls; the host enforces [window scope and operation-specific checks](BRIDGE.md#window-scope). The Coordinator checks account access, ownership generation for project writes and the controlling lease for run commands.

## Main flows

| Flow | Path |
|---|---|
| User sends a prompt | editor.ts → `submit` → `Coordinator.Submit` (queue item, encrypted) → `Tick` (500 ms) → scheduler plan → `StreamWorker` → JSON on stdin after SessionStart readiness and final checks. |
| Claude uses a tool | Claude → PreToolUse hook → hook exe → pipe → `HandleHookAsync` (nonce check) → `OnPreToolUse` → `HookPolicy.Decide` → allow/deny JSON back to Claude. |
| Conversation | stdout JSON → sequenced 8 MB buffer → initial `snapshot`, `since` for catch-up and live `out` → `ChatView` in `chat.ts`. |
| File changed | `ChangeCapture` (FileSystemWatcher + reconcile) → `ChangeRecord` + blobs → attribution against recent hook write evidence → `change` event → Changes panel. |
| Usage | Restore identity-bound readings for display at startup. After discovery, on account switches and when readings age, refresh without a prompt using a live or temporary worker. During a run, stream events update one window and throttled post-turn checks read both. See [usage, cost and context](07-usage-scheduling.md#usage-source). |

## Threading

- Coordinator public methods take `_gate` and return quickly; slow work (process stop, dispatch writes, publication) runs outside the lock with state re-checked afterwards.
- Hook requests arrive on pipe threads; stream output on worker read threads; UI calls on the WPF dispatcher. Events raised by the coordinator (`StateChanged`, `TerminalOutput`, …) are marshalled by `Bridge.cs` to the dispatcher.
- `Tick` is re-entrancy guarded (`_ticking`).

## Key invariants (do not break)

1. Exactly one controlling view per run (`ControlLease`); mirrors cannot write.
2. One owner per [project record](08-handover-ownership.md). Ownership changes increment `OwnerGeneration` and invalidate stale writes.
3. No input is sent to Claude without hook evidence of readiness; uncertain delivery is never retried automatically.
4. Holds (`HoldKinds`) are independent; each is cleared only by its own rule.
5. [Restart policy](02-coordinator.md#restart-recovery) controls pickup. Independent holds still apply.
6. Explicit exit leaves no owned processes (Job Object kill-on-close + `ShutdownAsync`).

Related: [02-coordinator](02-coordinator.md), [04-hooks-and-permissions](04-hooks-and-permissions.md), [THREAT-MODEL](THREAT-MODEL.md).
