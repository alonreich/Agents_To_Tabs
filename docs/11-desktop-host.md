# 11 · Desktop host (WPF)

Source: `src/AgentsToTabs.App/` → `agentstotabs.exe` (WinExe, net11.0-windows, WPF + WinForms for the tray, `asInvoker`, PerMonitorV2 DPI).

## App.xaml.cs

- AppUserModelID `AgentsToTabs.Workspace` (matches the installer shortcuts).
- Single instance: mutex `Local\AgentsToTabs-<SID>`; a second launch sends `activate` over pipe `agentstotabs-activate-<SID>` and exits. Across logon sessions the data folder's `instance.lock` refuses a second copy with a message (silent when launched at sign-in).
- `--startup` (sign-in launch) exits immediately if *Never start automatically* is set, or if startup is off and the last exit was by the user (`Coordinator.LastExitByUser`: clean exit and `exit-kind` not `windows`). After a Windows restart, update, power loss or crash it starts and the coordinator picks the sessions up (see [02](02-coordinator.md)). `--minimized` starts hidden in the tray.
- Creates the `Coordinator` (data root override `AGENTSTOTABS_DATA`), the tray and the main window.
- Run entry = `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\AgentsToTabs` (`"<exe>" --startup`). While the app runs it is present when Start with Windows **or** *Pick up after Windows restarts* (`ResumeAfterWindowsRestart`, default on) is set and Never is off (`ApplyRunningRegistration`, on every state change). A user exit (`ExitCompletely`) rewrites it to Start with Windows only, so the app stays closed after a reboot. The app also calls `RegisterApplicationRestart("--startup")` while pick-up is on (Windows Update restarts) and unregisters on a user exit.
- `SessionEnding` (Windows sign-out, restart, shutdown, update): sets `SystemEnding`, calls `Coordinator.PrepareForSystemShutdown` (saves each run's state, `exit-kind = windows`) and does not run the user exit; `MainWindow.OnClosing` does nothing while `SystemEnding`.
- `ExitCompletely` (user exit; `MainWindow.OnClosing` posts it with `Dispatcher.BeginInvoke` so the window is not closed from inside its own Closing event): asks the page to save every draft (`MainWindow.FlushDraftsAsync` → `Bridge.FlushDraftsAsync`, acknowledged by `drafts.flushed`, 3 s limit; if confirmation fails or times out a native dialog asks before exiting and Cancel keeps the app open), then coordinator `ShutdownAsync` (stops all sessions), dispose tray, close windows, shut down.
- Errors are logged to `%LOCALAPPDATA%\AgentsToTabs\diagnostics\app.log`.

## MainWindow

Restores placement (recovering onto a visible monitor), hosts one WebView2 per active account profile (reloaded on account switch; `accounts.switch` and an account-switching `finder.open` first flush every open draft through `flushDrafts`, up to 3 s, and refuse to switch when a draft could not be saved), closes to the tray when `CloseToTray` and a tray icon exist (otherwise minimizes, never hides unreachably), hides/restores child diff windows with it, and conceals diff windows of other accounts.

## WebHost.cs

Shared `CoreWebView2Environment` with user data in `renderer\`; per-account `ProfileName`. Hardening: dev tools off in Release, no host objects, no default context menu, no browser accelerators, no autofill/password save, navigation limited to `https://agentstotabs.app/`, frames/new windows/downloads/permissions denied, local folder mapping with `Deny` cross-origin access.

## Bridge.cs

Validates the message source origin, dispatches `Handle(name, args)` to the coordinator, replies `{t:"res", id, ok, error, message, data, resultId}`. Batches terminal output per run every 16 ms and state every 120 ms. Diff windows (`isMain = false`, `BoundAccountId`) get only read/restore requests. Also implements file-link resolution, diff/restore projections, component checks and a restricted `openExternal` allow-list. Main window only: `finder.summary` (account-unscoped like `finder.open`; reads the last lines of a known session's transcript off the UI thread; diff windows get null), `attention` (`Attention.cs`, `FlashWindowEx`: `needs` flashes the taskbar button until the window is in front and does nothing while it is active, `clear` stops it) and `dictate` (`Dictation.cs`: `SendInput` Win+H, which opens Windows voice typing in the focused field; fails with a plain message). Voice memos (`MemoRecorder.cs`, winmm MCI `waveaudio`, no extra packages): `memo.start` records the default microphone (main window only), `memo.stop` saves through `Coordinator.SaveMemo` or throws the recording away (`cancel`), `memo.play` plays a session's memo from memory with `SoundPlayer` (`stop: true` stops it), `memo.delete`. One recording at a time; starting another stops the first.

## Tray.cs / DiffWindow.cs

Tray menu: Open, Open or start a session, live counts, Pause all, Resume all (`ResumeAll`: clears manual and restart holds), Settings, Exit; tooltip shows counts only, never project content. `DiffWindow` is a separate non-modal window bound to account + mission + change; it remembers its size. With `live: true` it is the Live changes window: one per session (`LiveFor`), opened beside the main window the first time, its own remembered placement (`live-placement`), toggled by `liveChanges`, closed from inside by `closeWindow`.
