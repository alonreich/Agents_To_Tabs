# 11 · Desktop host (WPF)

Source: `src/AgentsToTabs.App/` → `agentstotabs.exe` (WinExe, net11.0-windows, WPF + WinForms for the tray, `asInvoker`, PerMonitorV2 DPI).

## App.xaml.cs

- AppUserModelID `AgentsToTabs.Workspace` (matches the installer shortcuts).
- Single instance: mutex `Local\AgentsToTabs-<SID>`; a second launch sends `activate` over pipe `agentstotabs-activate-<SID>` and exits. Across logon sessions the data folder's `instance.lock` refuses a second copy with a message (silent when launched at sign-in). A data override adds a root hash to the mutex and activation pipe.
- `--startup` (sign-in launch) exits immediately if startup is off and the last exit was by the user (`Coordinator.LastExitByUser`: clean exit and `exit-kind` not `windows`). `--minimized` starts hidden in the tray. See [recovery after launch](02-coordinator.md#restart-recovery).
- Creates the coordinator using the [active root](05-storage-and-security.md), tray and main window. An environment override suppresses both startup registrations.
- Run entry = `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\AgentsToTabs` (`"<exe>" --startup`). While the app runs it is present when Start with Windows **or** *Reopen after Windows restarts* (`ResumeAfterWindowsRestart`, default on) is set  (`ApplyRunningRegistration`, on every state change). A user exit (`ExitCompletely`) rewrites it to Start with Windows only, independently of recovery. The app also calls `RegisterApplicationRestart("--startup")` while pick-up is on (Windows Update restarts) and unregisters on a user exit.
- `SessionEnding` (Windows sign-out, restart, shutdown, update): sets `SystemEnding`, calls `Coordinator.PrepareForSystemShutdown` (saves each run's state, `exit-kind = windows`) and does not run the user exit; `MainWindow.OnClosing` does nothing while `SystemEnding`.
- `ExitCompletely` (user exit; `MainWindow.OnClosing` posts it with `Dispatcher.BeginInvoke` so the window is not closed from inside its own Closing event): asks the page to save every draft (`MainWindow.FlushDraftsAsync` → `Bridge.FlushDraftsAsync`, acknowledged by `drafts.flushed`, 3 s limit; if confirmation fails or times out a native dialog asks before exiting and Cancel keeps the app open), then coordinator `ShutdownAsync` (stops all sessions), dispose tray, close windows, shut down.
- Errors go to `diagnostics\app.log` under the [active root](05-storage-and-security.md).
- The app targets `net11.0-windows10.0.19041.0` for Windows notifications (WinRT projection ships as `Microsoft.Windows.SDK.NET.dll` and `WinRT.Runtime.dll`).
- `Notifier.cs` runs on every `StateChanged`: `AttentionTracker` compares `Coordinator.AttentionItems()` and raises `needs`, `done` and `cleared`. When the main window is not in front and *Windows notifications* is on, it shows a toast (`ToastXml.Build`, tag = mission id). Permission requests get *Allow once* / *Deny* / *Open*; `AskUserQuestion` only gets *Open*. Buttons call `Coordinator.AnswerFromNotification`, which answers only the still-open request through the run's current controller view and lease generation; anything else opens the session (`command openMission`). Cleared questions remove their toast.
- The same pass sets the taskbar overlay badge (count of sessions that need you, `Notifier.Badge`), an indeterminate progress state while Claude works, and the jump list: *Next session that needs you* (`--next-needs`), *Sessions* (`--sessions`) and *New session in* the five most recent projects (`--new-in "<path>"`, `Coordinator.RecentProjectPaths`).
- A second launch turns those arguments into pipe messages (`JumpArgs.ToPipeMessage`): `next-needs`, `sessions`, `new-in\t<path>`. `new-in` only opens the New session dialog with the folder filled in. `startup` stays silent.
- Git actions run in Core (`GitOps`, `Coordinator.Git.cs`) after the Bridge's native dialogs: the separate-copy prompt in `newSession` (path `<repo>-sessions\<yyyyMMdd-HHmmss>` next to the repository, branch `ata/<same>`; a session started in a subfolder opens the same subfolder of the copy), `ship.run` and `worktree.remove`.
- `Hotkeys.cs` registers Win+Alt+A (`RegisterHotKey`, no repeat) on the main window; it shows the window and sends `command nextNeeds`. If Windows refuses the key, nothing else changes.

## MainWindow

Restores placement (recovering onto a visible monitor), hosts one WebView2 per active account profile (reloaded after the [draft flush](BRIDGE.md) succeeds), closes to the tray when `CloseToTray` and a tray icon exist (otherwise minimizes, never hides unreachably), hides/restores child diff windows with it, and conceals diff windows of other accounts.

## WebHost.cs

Shared `CoreWebView2Environment` with user data in `renderer\`; per-account `ProfileName`. Hardening: dev tools off in Release, no host objects, no default context menu, no browser accelerators, no autofill/password save, navigation limited to `https://agentstotabs.app/`, frames/new windows/downloads/permissions denied, local folder mapping with `Deny` cross-origin access.

## Bridge.cs

See the [bridge contract](BRIDGE.md) for origin, request scope, events, gallery access and replies. The host resolves file links, projects diffs and restores, checks components and restricts `openExternal`.

Main window only — `attention` (`Attention.cs`, `FlashWindowEx`: `needs` flashes the taskbar button until the window is in front and does nothing while it is active, `clear` stops it) and `dictate` (`Dictation.cs`: `SendInput` Win+H, which opens Windows voice typing in the focused field; fails with a plain message).

Voice memos (`MemoRecorder.cs`, winmm MCI `waveaudio`, no extra packages): `memo.start` records the default microphone (main window only), `memo.stop` saves through `Coordinator.SaveMemo` or throws the recording away (`cancel`), `memo.play` plays a session's memo from memory with `SoundPlayer` (`stop: true` stops it), `memo.delete`. One recording at a time; starting another stops the first.

## Tray.cs / DiffWindow.cs

Tray menu: Open, Sessions, live counts, Pause all, Resume all (`ResumeAll`: clears manual and restart holds), Settings, Exit; tooltip shows counts only, never project content. `DiffWindow` is a separate non-modal window bound to account + mission + change; it remembers its size. With `live: true` it is the Live changes window: one per session (`LiveFor`), opened beside the main window the first time, its own remembered placement (`live-placement`), toggled by `liveChanges`, closed from inside by `closeWindow`.

## UpdateProbe.cs

At startup, when `CheckUpdates` is on, `UpdateProbe.RunAsync` reads the installed Node.js, npm and Claude Code versions and asks nodejs.org (`dist/index.json`, newest LTS on the installed major line) and registry.npmjs.org (`npm`, `@anthropic-ai/claude-code`) for the latest. `UpdateCheck.FindAsync` (Core) compares versions and drops versions in `SkippedVersions` until a newer one appears. `updates.install` runs the offered command (`ClaudeRepair.NpmInstallCommand` = `npm install -g @anthropic-ai/claude-code@latest --allow-scripts=@anthropic-ai/claude-code`, `claude update` for native installs) in a visible `cmd /d /s /c` window that pauses only on failure (`ClaudeRepair.WindowCommand`). npm 12 skips install scripts unless allowed, which left a 1 KB placeholder `claude.exe`; `--allow-scripts` permits only Claude Code's own `postinstall`. A Node.js update instead downloads the official `node-vX.Y.Z-<arch>.msi` and `SHASUMS256.txt` from nodejs.org, runs the installer only when its SHA-256 matches (`NodeInstaller`, `msiexec /i /passive /norestart`) and explains installer exit codes (`NodeInstaller.ResultProblem`). Only one update runs at a time (`UpdatingComponent`, snapshot `updating`); a second request is refused until the first window closes. After it exits the host re-detects Claude Code, runs the package's own `install.cjs` with Node.js if `claude.exe` is still a placeholder (`ClaudeRepair.RunPostinstallAsync`), checks for updates again and reports the result as an `update` or `failure` notice (`ReportUpdate`). `components.installClaude` uses the same path; `components.repairClaude` runs `install.cjs` first and falls back to the npm install. Offline or failing lookups find nothing. Claude Code's native installer does not need Node.js; Node.js and npm only matter for the npm install.

Legacy NeverStartAutomatically is migrated to both launch options off. Settings checks registration on the host and offers Retry on failure. Start minimized applies to either automatic launch.

In Settings › Updates and tools, `updatesCheckedAt` distinguishes an uncompleted check from a completed one. Show available updates even when other lookups fail. Name the missed components from `updateFailures` and offer **Check now** (`updates.check`). Report no updates only after a successful check with no offers. `updates.restore` removes a skipped version and checks again.
