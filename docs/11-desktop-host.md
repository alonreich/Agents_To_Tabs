# 11 · Desktop host (WPF)

Source: `src/AgentsToTabs.App/` → `agentstotabs.exe` (WinExe, net11.0-windows, WPF + WinForms for the tray, `asInvoker`, PerMonitorV2 DPI).

## App.xaml.cs

- AppUserModelID `AgentsToTabs.Workspace` (matches the installer shortcuts).
- Single instance: mutex `Local\AgentsToTabs-<SID>`; a second launch sends `activate` over pipe `agentstotabs-activate-<SID>` and exits. Across logon sessions the data folder's `instance.lock` refuses a second copy with a message (silent when launched at sign-in).
- `--startup` (sign-in launch) exits immediately if *Never start automatically* is set or startup is off; `--minimized` starts hidden in the tray.
- Creates the `Coordinator` (data root override `AGENTSTOTABS_DATA`), the tray and the main window.
- Start with Windows = `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\AgentsToTabs` (`"<exe>" --startup`), added/removed to match settings on every state change.
- `ExitCompletely`: asks the page to save every draft (`MainWindow.FlushDraftsAsync` → `Bridge.FlushDraftsAsync`, acknowledged by `drafts.flushed`, 3 s limit), then coordinator `ShutdownAsync` (stops all sessions), dispose tray, close windows, shut down.
- Errors are logged to `%LOCALAPPDATA%\AgentsToTabs\diagnostics\app.log`.

## MainWindow

Restores placement (recovering onto a visible monitor), hosts one WebView2 per active account profile (reloaded on account switch; `accounts.switch` and an account-switching `finder.open` first flush every open draft through `flushDrafts`, up to 3 s), closes to the tray when `CloseToTray` and a tray icon exist (otherwise minimizes, never hides unreachably), hides/restores child diff windows with it, and conceals diff windows of other accounts.

## WebHost.cs

Shared `CoreWebView2Environment` with user data in `renderer\`; per-account `ProfileName`. Hardening: dev tools off in Release, no host objects, no default context menu, no browser accelerators, no autofill/password save, navigation limited to `https://agentstotabs.app/`, frames/new windows/downloads/permissions denied, local folder mapping with `Deny` cross-origin access.

## Bridge.cs

Validates the message source origin, dispatches `Handle(name, args)` to the coordinator, replies `{t:"res", id, ok, error, message, data, resultId}`. Batches terminal output per run every 16 ms and state every 120 ms. Diff windows (`isMain = false`, `BoundAccountId`) get only read/restore requests. Also implements file-link resolution, diff/restore projections, component checks and a restricted `openExternal` allow-list.

## Tray.cs / DiffWindow.cs

Tray menu: Open, Open or start a session, live counts, Pause all, Resume all (`ResumeAll`: clears manual and restart holds), Settings, Exit; tooltip shows counts only, never project content. `DiffWindow` is a separate non-modal window bound to account + mission + change; it remembers its size. With `live: true` it is the Live changes window: one per session (`LiveFor`), opened beside the main window the first time, its own remembered placement (`live-placement`), toggled by `liveChanges`, closed from inside by `closeWindow`.
