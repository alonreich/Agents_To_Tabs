# Agents To Tabs

**Run several Claude Code sessions side by side on Windows — one tab each, with queues, usage-limit awareness, full change history and safe handover.**

Agents To Tabs is a personal, local Windows 11 desktop app. It runs the genuine, unmodified Claude Code CLI in its JSON streaming mode and shows each conversation in the app itself (no terminal), with a workspace around it:

- **Tabs per mission**: stable tab numbers, folder labels, editable titles, smart close, Ctrl+Shift+T reopen, session finder (Ctrl+T) including sessions started outside the app.
- **Prompt editor + queue**: **Enter** = send or queue, **Shift+Enter** = new line, **Ctrl+S** = save; priorities (Critical / Normal / Low); Stop & Edit; explicit handling of uncertain delivery; optional two-way Notepad++ sync.
- **Conversation in the app**: Markdown replies, tool steps with their results and edit diffs, and Claude's questions and permission requests answered with buttons in the conversation.
- **Easy copy and paste**: right-click anywhere for Copy / Paste / Quote in message; select text for a Copy bar; each message has a copy button; paste or drop images into the message box.
- **Live changes window**: press **F12** (or the Live changes button) for a separate window that shows each file change as Claude makes it.
- **Names everywhere**: rename a session by double-clicking its tab (or F2); the name is also Claude Code's own session name, so search and resume find it. Rename an account by clicking its name in Settings › Accounts.
- **Sign-in in the app**: Settings › Accounts › Sign in… opens the browser sign-in for an account's private profile; **/model** and the tab's More › Model… choose the model; typing **/** suggests Claude's commands; **Esc** stops Claude.
- **Permission modes**: Restricted (Claude asks in the app), **Project** (default; risky or out-of-project actions are denied quietly by a blocking hook; policy-enforced, *not* an OS sandbox), Turbo (no prompts, session-only).
- **Usage awareness**: 5-hour and weekly windows from Claude Code's rate-limit events; pauses for a decision at 95 % (with ≥ 2 h left) and 98 % weekly; resumes after reset if you allow it.
- **Change history**: every observed file version, attributed to the session that wrote it; diff windows with Earlier/Later; revert a block or undo a change with preview.
- **Coordination**: peers in the same folder, review-before-send notes between sessions, Wait for tab dependencies, Mark Complete.
- **Accounts and ownership**: your regular login, extra subscriptions (isolated profiles) or API keys; one owning account per project; verified `TASK-IN-PROGRESS.md` handover; selective ownership transfer and reclaim.
- **Tray app**: close to tray, Exit, optional start with Windows (with a *Never* veto).

## Install

Download/build `Agents_To_Tabs.msi` and run it. It installs per user to `%LOCALAPPDATA%\Programs\AgentsToTabs` without admin rights, and adds Start menu and desktop shortcuts.

Requirements: Windows 11 x64, WebView2 Runtime (built in), Node.js and Claude Code (`npm install -g @anthropic-ai/claude-code`). Notepad++ is optional.

User data lives in `%LOCALAPPDATA%\AgentsToTabs` and is kept on uninstall. Your projects are never modified except for `TASK-IN-PROGRESS.md` (only after you preview and approve it) and restores you approve.

## Build from source

```powershell
git clone <repo-url> Agents_to_Tabs
cd Agents_to_Tabs
.\dev.cmd                        # run the app in a sandbox (%LOCALAPPDATA%\AgentsToTabs_DEV)
.\dev_build.cmd                  # UI bundle → tests → publish → compiled\Agents_To_Tabs.msi (local, unsigned OK)
.\build.cmd                      # official release: signed, versioned, tagged, published to GitHub
```

Development loop:

```powershell
cd web; npm ci; node build.mjs; cd ..            # UI → src/AgentsToTabs.App/wwwroot (generated)
dotnet build AgentsToTabs.sln
.\test\run-tests.cmd
src/AgentsToTabs.App/bin/Debug/net11.0-windows/agentstotabs.exe
```

The offline runner excludes live Claude tests. See [the test guide](docs/12-build-test-install.md) for the separate opt-in command.
Run the app against an isolated data folder: set `AGENTSTOTABS_DATA=<folder>`.

Tooling: .NET SDK 11, Node.js/npm, WiX v5 (restored from NuGet automatically), Python + Pillow only for regenerating the icon.

## Repository layout

```
src/AgentsToTabs.Core    coordinator, domain rules, Claude process hosting, hooks IPC, storage, history, handover
src/AgentsToTabs.App     WPF + WebView2 host (agentstotabs.exe), tray, bridge
src/AgentsToTabs.Hook    agentstotabs-hook.exe (Claude Code hook + status-line bridge, fail-closed)
web/                     TypeScript UI (xterm.js, CodeMirror 6, esbuild)
test/                    original xUnit project and UI checks
tests/                   full offline runner and additional regression tests
installer/               WiX v5 MSI
docs/                    topic documentation
```

**Documentation starts at [`project_structure.txt`](project_structure.txt)** — it maps every folder and tells you which `docs/` file to read for a given task. Status of features: [`docs/CAPABILITIES.md`](docs/CAPABILITIES.md), [`docs/TRACEABILITY.md`](docs/TRACEABILITY.md). Security: [`docs/THREAT-MODEL.md`](docs/THREAT-MODEL.md). Operations: [`docs/RECOVERY.md`](docs/RECOVERY.md).

## Keyboard

| Key | Action |
|---|---|
| Enter / Shift+Enter | Send or queue / new line by default |
| Ctrl+Enter | Send or queue in either keyboard mode |
| Ctrl+Shift+E | Expand or collapse the message box |
| Ctrl+S | Save draft (never sends) |
| F6 | Message box ↔ conversation |
| Ctrl+T / Ctrl+K | Sessions |
| Ctrl+N | New session in the current folder |
| Ctrl+Plus / Ctrl+Minus / Ctrl+0 | Zoom in / zoom out / reset zoom |
| Ctrl+W / Ctrl+Shift+T | Smart close / reopen closed tab |
| Ctrl+Tab, Ctrl+1…9 | Switch tabs |

## Status

Version 0.1.2, personal/local use. Dark (slate) and light themes, themed Windows 11 title bar. The [offline test guide](tests/README.md) lists automated coverage and remaining interactive checks. See [`docs/CAPABILITIES.md`](docs/CAPABILITIES.md) for what is verified and the known limitations. Binaries are unsigned.

## Contributing

Read `project_structure.txt` first. Keep all state changes inside the Coordinator, add tests for new rules, keep `docs/` and `docs/TRACEABILITY.md` in sync, and never commit `compiled/`, `artifacts/`, `bin/`, `obj/`, `node_modules/` or the generated `wwwroot/`.
