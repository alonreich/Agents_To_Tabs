# 01 · Architecture

## Processes

```
agentstotabs.exe (WPF host, one per Windows user)
 ├─ Coordinator (in-process, AgentsToTabs.Core) ── SQLite + encrypted blobs in %LOCALAPPDATA%\AgentsToTabs
 ├─ WebView2 renderer(s): main window (per-account profile) + diff windows ── UI from wwwroot (virtual host)
 ├─ HookServer: named pipe (CurrentUserOnly) ◄── agentstotabs-hook.exe  ◄── Claude Code hooks / status line
 └─ per live session: Job Object ⊃ claude.exe (+ its children), attached to a ConPTY owned by TerminalWorker
```

- **One coordinator, one lock.** `Coordinator` (partial class across `src/AgentsToTabs.Core/Coordinator/*.cs`) owns all state in memory, persists every mutation to SQLite, and serializes mutations with `_gate`. The plan proposed a separate per-user coordinator process; it runs in the host process instead (documented deviation).
- **Claude Code is unmodified.** It is launched with a private `--settings` file that registers hooks (exec form, pointing at `agentstotabs-hook.exe`) and a status line. Nothing is written to `~/.claude` or the project.
- **The UI has no authority.** `Bridge.cs` converts typed messages to coordinator calls; the coordinator re-validates lease generation, owner generation and account for every mutation.

## Main flows

| Flow | Path |
|---|---|
| User sends a prompt | editor.ts → `submit` → `Coordinator.Submit` (queue item, encrypted) → `Tick` (500 ms) → scheduler plan → `TerminalWorker.SubmitPrompt` (bracketed paste + Enter) once hooks report the session ready. |
| Claude uses a tool | Claude → PreToolUse hook → hook exe → pipe → `HandleHookAsync` (nonce check) → `OnPreToolUse` → `HookPolicy.Decide` → allow/deny JSON back to Claude. |
| Terminal output | ConPTY → `TerminalWorker` ring buffer → `TerminalOutput` event → Bridge batches every 16 ms → `out` message → xterm.js. |
| File changed | `ChangeCapture` (FileSystemWatcher + reconcile) → `ChangeRecord` + blobs → attribution against recent hook write evidence → `change` event → Changes panel. |
| Usage | status line JSON → hook exe `statusline` → `HandleStatusLine` → `RecordUsage` → `UsageEvaluator` → holds on missions → banner. |

## Threading

- Coordinator public methods take `_gate` and return quickly; slow work (process stop, dispatch writes, publication) runs outside the lock with state re-checked afterwards.
- Hook requests arrive on pipe threads; terminal output on worker read threads; UI calls on the WPF dispatcher. Events raised by the coordinator (`StateChanged`, `TerminalOutput`, …) are marshalled by `Bridge.cs` to the dispatcher.
- `Tick` is re-entrancy guarded (`_ticking`).

## Key invariants (do not break)

1. Exactly one controlling view per run (`ControlLease`); mirrors cannot write.
2. One owning account per project; `Project.OwnerGeneration` increments on every ownership change and stale-generation writes/changes are rejected.
3. No input is typed into Claude without hook evidence of readiness; uncertain delivery is never retried automatically.
4. Holds (`HoldKinds`) are independent; each is cleared only by its own rule.
5. Nothing is dispatched automatically after a restart unless the user enabled it.
6. Explicit exit leaves no owned processes (Job Object kill-on-close + `ShutdownAsync`).

Related: [02-coordinator](02-coordinator.md), [04-hooks-and-permissions](04-hooks-and-permissions.md), [THREAT-MODEL](THREAT-MODEL.md).
