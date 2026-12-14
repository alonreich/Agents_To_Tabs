# Master prompt for the implementation agent

**Revision 2 · 14 December 2026** · This is the complete brief for a future, separately authorized build. It embeds the design, the [decision index](#decision-index), all five [validation gates](#15-validation-gates) and all 48 [acceptance scenarios](#16-acceptance-scenarios). No chat history, reference project or companion document is needed.

## Your mandate

Act as the principal Windows systems engineer, security reviewer, interaction designer and test engineer for a personal, installable, browser-style desktop workspace around the real Windows npm distribution of Claude Code. Deliver a polished product that can survive crashes, contradictory events and ordinary human mistakes. Use the complete specification below as the product contract.

**Authorization boundary.** The design phase alone authorizes no implementation. If the owner gives you this file to review, stay in review mode. Once the owner explicitly asks you to build in a designated new or dedicated workspace, execute this brief there. If the build request already specifies that location, proceed without repeating the design interview. If the intended repository is missing or ambiguous, establish it before writing. An existing unrelated project, the referenced editor project, this document directory and the owner's live project data are never implicit build targets.

Read the entire brief, including the security, privacy, lifecycle and acceptance sections, before changing anything. Read in sections if necessary. In a build, maintain a traceability checklist in the designated build workspace. In a review, create no project files. Do not drop requirements because they appear late in the file. The owner already accepted the challenge checkpoint. Reopen a decision only if new evidence, a material incompatibility or required permission changes the available options. If a choice is necessary, ask one plain-language question at a time with exactly four options and label the first one “(Recommended)”.

### Rules for carrying out the build

1. Inspect the target's status, applicable instructions, existing architecture and test conventions first. Preserve unrelated changes and user data. Honor the owner's instructions, platform policies and real authorization boundaries. The application's eventual Turbo, Git and account settings grant no such rights to the build agent.
2. Use a neutral original product identity. Keep all app-owned test state in controlled locations outside user projects. Never import credentials, private settings, actual emails or sensitive transcripts. Never modify the owner's existing CLI configuration, browsers, Notepad++ preferences or real projects during implementation. Do not spend money, use real billable calls, enable overages, install system-wide components, change machine protections, publish, force-push or make destructive external changes without separate authorization.
3. Separate owner decisions from recommended technical choices. Start with the specified Windows-first stack. Validate the current official package, CLI, authentication and operating-system documentation against the installed versions before depending on a feature. Preserve a versioned compatibility matrix and source links. If a recommended tool fails, record the evidence, compare viable substitutes under the same criteria and use the least disruptive compatible alternative. Do not silently weaken safety or change the user's workflow.
4. Start with the smallest experiments that can disprove the hardest assumptions. Exercise the highest-risk assumptions of G1–G4 and a thin G5 prototype before investing in the full UI. Run the full gates on each corresponding implemented slice. Record expected behavior, observed result, version, evidence and precise fallback. A risk with no reliable enforcement must produce an honest blocked or limited capability. Continue independent work. Do not permanently replace any agreed feature with a mock.
5. Implement and run tests in vertical slices. Keep a working build, migrations and regression evidence after each slice. Treat UI previews as illustrations only. Every visible control must exercise a real operation or clearly say why it is unavailable. Do not claim success based on a compilation, a polished screen or a fake provider alone.
6. Keep scope local and personal. Do not add a hosted relay, remote control listener, telemetry pipeline, subscription credential proxy, cloud synchronization or new billing service. Prefer a private typed local channel. If a new dependency is needed, verify provenance, license, maintenance and update path. No remote rendering dependencies at runtime.

## Work breakdown

### A. Prove the foundation

- Build controlled test fixtures for multiple profiles, Windows identities, separate terminals, fake clock/reset data, alternate-screen output, errors, hooks, missing events, known file histories and crash injection. Use dummy repositories and a local test remote for Git. No real accounts are necessary for fixture tests.
- Demonstrate a real local terminal worker, process ownership, safe input handling and reconnect behavior. Verify which features work without billed model activity. Distinguish observed capabilities from simulated results. Analyze native containment as its own experiment. A simple list of permitted commands is insufficient.
- Validate a queue state machine against interleaved events, a profile and project ownership registry against races and a storage journal against partial failure. Define the protocol between the UI and coordinator before wiring privileged actions. Explicitly enumerate who can authorize each state transition.
- Record whether allowed first-party mechanisms support subscription authentication, usage, queued input and continuation for the specific deployed versions. Never bypass a provider limitation or inspect credentials to make a test pass.

### B. Build a working end-to-end session

- Deliver a dedicated shell and private renderer, safe native folder selection, terminal supervision, per-profile data, durable identities, one controller, live mirrors and correctly isolated pop-ups. Wire a real project change through capture, verification, review and reversible recovery.
- Prove Project Mode before enabling it. Include the explicit Restricted and Turbo distinctions. Check every workspace-mediated operation at its authoritative boundary, even if the UI is compromised. Test OS enforcement independently. Never claim to intercept every child action in unrestricted Turbo. Treat terminal output, clipboard and project content as untrusted.
- Make failures actionable. Always retain an escape path to Stop, review, save or recover. Prefer a clear explanation over background retries. Document what “stop”, “restore”, “pause”, “in control”, “transferred” and “usage updated” actually guarantee.

### C. Complete the product experience

- Implement the search and resume flows, single-controller recovery, editor reference behaviors, external editor merging, exact file pop-ups, prompts and queues, asynchronous coordination, dependencies, priority, account selection, quota decisions, handover and scheduling specified below. Include all agreed settings, window behaviors and keyboard shortcuts.
- Exercise the experience with real rendering, keyboard and mouse. Review screenshots at narrow and wide sizes. Test long sessions, 200% scaling, both light and dark palettes, input composition, Hebrew and English keyboard layouts, full-screen review and multi-monitor placement. Ensure status updates and reflow never steal input.
- Validate cleanup under low space, update and downgrade failure handling, onboarding, session discovery, tray, startup veto, forced restart and uninstallation in disposable environments. Test both preservation and removal of application-owned data. Never test removal against a user's own working profile.

### D. Evidence and handoff

Deliver source, reproducible local build and test instructions, versioned settings and data migrations, packaged development build and uninstall path, threat model, permission matrix, dependency licenses, recovery runbook, accessible quick-start guide and capability report in the authorized build workspace. Include a map from each specification section and acceptance ID to implementation areas, tests and evidence. Document which parts require additional permission, a specific CLI version, a signed package or a real-device check.

Run all applicable tests and investigate failures at the cause. Keep existing checks and avoid loosening tests. Report each G1–G5 gate and A01–A48 scenario as Passed, Failed, Blocked or Not run, distinguishing fixture coverage from live integration. Map each Q01–Q53 decision, including the handover amendments, to its tests and evidence. A partial result leaves the unmet behavior open. Preserve redacted logs and before/after evidence. Record environment, performance results, degraded features, remaining risks, known defects and exact reproduction steps. Never claim a real provider, security, restoration or installer guarantee without corresponding evidence.

### Decision rules for ambiguous situations

- Ownership, the selected billing identity and an explicit stop always beat scheduling. Submitted user text is an immutable revision. Missing confirmation means uncertain, never silently retry.
- Recover people’s work before optimizing throughput. A missing snapshot is a visible recovery gap. An unverified completion is a hold. A model or terminal cannot authorize a permission escalation, charge, ownership transfer, secret disclosure or UI action.
- Respect independent preferences. A newly created Turbo session is different from a reopened view, a restarted process or a new owner. Automatic continuation after an allowance reset is separate from post-reboot recovery.
- Keep the interaction short, calm and specific. Surface one useful next action. Preserve the user's chosen autonomy without inventing additional approval screens or concealing native limits.
- The contract preserves all agreed features. A documented fallback is required where a capability is genuinely unavailable. Track unresolved full-fidelity work and state what evidence would allow it to be enabled. Do not report a blocked requirement as complete.

### Corrections that take precedence

- Q10 replaced waiting for a second Send with approved delivery when ready. A held queue after Stop & Edit is different. Allow its reviewed correction only and keep the older backlog paused.
- Q16 superseded the earlier multi-file handover proposal. Publish at most one TASK-IN-PROGRESS.md per project. Distinguish preparing it, explicitly transferring ownership, and resuming selected missions under the new owner. An exhausted source cannot start a new transfer. A reset never reclaims ownership.
- The short and weekly limits, manual pause, ownership, dependencies, interrupted delivery and Windows restart are independent holds. Resolve each by its own rule. Never use freshness of the display as evidence of a fresh account reading.
- The factory mode is Project. Prompt-based caution belongs in Restricted Mode. A per-run Turbo grant expires with its process. The general default is a separate explicit preference for fresh sessions. Suppress Git-specific notifications for approved Git operations, even in Turbo. Approval does not extend to unrelated commands.
- Discover existing conversations automatically only within the Windows owner’s eligible stores. Treat external transcripts as read-only until verified. Opening a view or switching accounts never grants permission to duplicate execution.
- Existing projects, including the example prompt editor, are references only. A design-only review grants no implementation authority.

---

## Embedded product contract

The entire design follows. The date and status identify the baseline at the time of design. Use the most recent explicit owner direction if a later authorized build request refines it.

# A personal Windows workspace for Claude Code

**Design and delivery specification · 14 December 2026 · Revision 2**

The owner approved preserving the full feature set subject to engineering safeguards and early validation. The security challenge checkpoint is complete. This document records product decisions, recommends an architecture and defines how to test it. No software, installer or security boundary has been built or certified.

**The owner’s goal.** Open a dedicated desktop window, choose an account and a folder, work in the real Claude Code terminal, and see what changed without losing your place.

**Revision 2 review.** The [decision index](#decision-index) maps all 53 decisions and later corrections to sections and verification cases. Start there to look up a preference. The [limits table](#account-wide-decision-table), [ownership transaction](#ownership-transaction) and [restart rules](#tray-restart-and-explicit-exit) govern automatic work. The cases are design requirements awaiting implementation.

## Reading guide

| To understand | Read |
|---|---|
| What the user sees, including shortcuts and recovery | [01 Product decisions](#01-product-decisions) · [02 Workspace](#02-workspace) · [03 Session finder](#03-session-finder) |
| How to build it and keep sessions separate | [04 Architecture](#04-architecture) · [05 State and control](#05-state-and-control) · [06 Accounts](#06-accounts) |
| What agents may do | [07 Execution and security](#07-execution-and-security) |
| How people write, queue and coordinate work | [08 Prompt editor](#08-prompt-editor) · [09 Coordination](#09-coordination) |
| How to investigate and undo changes | [10 Change history](#10-change-history) · [11 Storage](#11-storage) |
| How limits, resumption and handovers work | [12 Usage and scheduling](#12-usage-and-scheduling) · [13 Smart Handover](#13-smart-handover) |
| Setup, shutdown, evidence and unresolved decisions | [14 Lifecycle](#14-lifecycle) · [15 Validation gates](#15-validation-gates) · [16 Acceptance scenarios](#16-acceptance-scenarios) · [17 Decisions still open](#17-decisions-still-open) · [Decision index](#decision-index) |

## 01 Product decisions

### Boundaries the owner chose

- Personal, local Windows application for a single signed-in Windows user. Other ordinary Windows accounts must be denied access to that user's workspace. Opening the app under the owner's Windows identity needs no extra password or Windows Hello. A person using that unlocked desktop has the owner's access.
- Dedicated browser-style window with a private rendering profile, icon, tabs and tray presence. Existing Chrome, Edge, extensions, history and windows stay independent. No remote workspace service. Restrict the app’s own traffic to authorized uses including Claude itself. Section 07 distinguishes enforced project network controls from the wider access of Turbo.
- Keep the genuine interactive Claude Code experience, including its menus, questions and permission flows. Target the official native Windows installation through Node.js/npm. Prefer the user's existing compatible npm installation. Never silently substitute a different distribution, a cloud runtime or WSL. The host owns tab behavior, drafts, review, scheduling and recovery.
- One authoritative live Claude Code session process per managed conversation. A second view mirrors the first. Multiple intentional conversations in one project are distinct missions and can run concurrently under one owning account.
- The only persistent file the **workspace's handover feature** may create in a project is `TASK-IN-PROGRESS.md`. No app cache, draft, ownership lock, hidden handover folder, database or generated settings there. Ordinary user-requested project work remains possible.
- The editor reference and any currently open project are examples only. No runtime dependency on either, no changes to either, no reuse of private prompts or credentials.

### Factory behavior

| Control | Initial value |
|---|---|
| Execution | Project Mode. Permit contained work silently. Deny unsupported actions quietly and explain them. Restricted and Turbo are selectable. |
| Priority and dependencies | NORMAL. Suggest dependencies, require user confirmation to link. Verify completion. |
| Editing | Adjustable bottom editor. Enter adds a line, Ctrl+Enter sends or queues, Ctrl+S saves. Notepad++ optional. |
| History | Relevant saves from all sources. Seven-day maximum for disposable history, configurable adaptive 2 GB ceiling across all accounts and projects. |
| Usage | Permanent widget, 30-second refresh cycle, freshness shown. Automatic resumption enabled by default after verified allowance reset, subject to eligibility. |
| Handover | Initial decision thresholds are ≥95% five-hour usage with ≥2 hours left, or ≥98% total weekly usage. Exhaustion takes precedence. Never automatically write the handover merely because a threshold was crossed. |
| Account transfer | Selected missions only. Mandatory preview. Resume selected on receipt checked. Resume unselected on explicit return unchecked. |
| Window | Minimize to taskbar. Close to tray. Explicit complete exit stops managed work. |
| Restart | Manual start. Restore accounts, tabs, drafts and pending queues. Do not execute interrupted work on restart by default. |

**How to resolve conflicting requirements.** A newer explicit choice supersedes the earlier preference on the same point. User choices outrank suggested tuning values. Hard platform restrictions, user identity, project ownership and explicit stops outrank automatic resumption. A dependency or availability signal releases only its own hold. No automatic change of identity, permission mode or billing method to get past a limit. A quiet denial is a visible, reviewable outcome. Never display skipped work as successful.

### A typical day

Open the app and see yesterday's projects. Select **Resume** on a playback mission. The tab shows the folder suffix, its fixed italic title and account usage. Type a prompt, then queue a second while the first runs. Click a changed filename to review that exact edit in a separate window. A different session needs the file. Review its short coordination message and approve it for delivery. Close the window to the tray during a test run. Reopen it to the same terminal, scroll position and draft. At a threshold, choose whether to spend the remaining allowance or preserve a handover. If the PC restarts instead, reopen to a recovery summary with no work sent.

## 02 Workspace

### Main window

The following is a layout sketch. All names and readings in it are examples.

```text
[Personal ▾]   5h 70% used · 1h 23m    Week 40% · Fri 09:00   12s ago  Context 50%  [Bell 2] [Settings]
[3 …\Client\Studio ×] [5 …\Tools\Studio ×] [+]                    [3 running elsewhere]
 Fix playback synchronization  ✎                    [NORMAL ▾] [Project ▾] [In control] [✓ Complete]
────────────────────────────────────────────────────────────┬────────────────────────────
 Claude Code                                        [Stop]  │ Changes              [↗][×]
                                                            │ Session ▾    New changes 2
 Genuine terminal output and interactive controls           │ 14:32  Playback.cs   +32 −18
 Click an observed file reference to inspect its change     │ 14:28  Timeline.cs   +12  −4
                                                            │
──────────────────── drag to resize ─────────────────────────│
 WRITING PROMPT   • Saved               [Notepad++] [Expand]│
 1  Check synchronization after seeking.                    │
 2  Preserve the existing tests.                            │
 Ln 2  Col 30  ~14 tokens    [History] [Diff] [Send Ctrl+↵] │
────────────────────────────────────────────────────────────┴────────────────────────────
```

- Keep the account, usage, tabs, 16 px italic short description, mode, ownership and essential action visible while terminal, editor and history scroll independently. Emphasize the mission over metadata. On narrow screens give the title its own row, collapse secondary labels and put changes in a drawer. Keep the usage numbers visible.
- Derive a short, editable title locally from the first submitted prompt. Strip paths, secrets, markup and boilerplate as appropriate. Fall back to a neutral title. No extra model request. Click to rename, Enter confirms, Escape cancels. Freeze manual titles. Keep a separate short current activity. If an automatic title would expose private content, use the neutral fallback.
- Stable human tab numbers survive reorder. Use separate immutable internal IDs. Truncate from the left, keeping the last folder component and enough parents to disambiguate. Reveal the whole path via keyboard focus or hover. Preserve different drive labels where relevant. Pin, reorder, scroll overflowing tabs and search instead of shrinking names to unreadable widths.
- Use a quiet neutral surface, clear type hierarchy, one primary action per banner, generous spacing, legible contrast, reduced motion, light/dark and high-contrast support. Pair every color with words or shapes. Show relative times with exact local time on focus. Limit notices to a short headline, one sentence and an action, with expandable detail. Coalesce repeated notices. Persist actionable notices until handled.
- Preserve the terminal's reading anchor on resize and incoming output. When scrolled back, show **New output**. Details, account background counters and new diffs must not push content down. The right panel has an independent width and scroll position. Full review and file pop-ups restore their last useful size and recover onto an available monitor if a display disappears.

**Always reachable.** Keep **Stop**, **Stop & Edit** while processing, **Mark Mission Complete** (the compact ✓ Complete control), the **Wait for Tab** selector, the current priority and an activity shortcut accessible without scrolling. Use compact labeled controls on narrow layouts. A mirror shows their status and a clear **Take Control** action. Show active Turbo on the tab as well as the header. The usage strip and mission title remain visible in expanded writing and full review modes. A file window names its bound session and account.

### Focus and controls

| Location or gesture | Behavior |
|---|---|
| Blue outline · **Writing prompt** | Only the editor receives typing. Ctrl+Enter queues or sends. Disable in read-only or unresolved states. |
| Green outline · **Terminal active** | Preserve Claude shortcuts, menus, direct commands, paste safeguards and interactive answers. Ctrl+Enter here must never submit the bottom draft. Never replay input from the editor. |
| Amber · **Claude needs your input** | Show the actual pending prompt and a focus action. Hold the app queue. Never answer an approval or menu by simulating Enter. |
| **Live mirror** or **Disconnected** | Disable writes at both surfaces and backend. Show **Live mirror** in blue with a read-only icon and **Disconnected** with a separate warning label. **Take Control** requires an explicit click in a synchronized mirror. |
| F6 | Move deliberately between editor and terminal, with a visible focus ring and accessible announcement. |
| Ctrl+T, +, middle-click empty tab strip | Show the session finder. Opening the finder starts no process. |
| Ctrl+W, tab ×, middle-click tab | Smart close the targeted view. Preserve the active tab when closing a background tab. |
| Ctrl+Shift+T | Reopen the last closed view, then earlier ones in reverse order. |
| Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+1…9 | Cycle or select by current position. Label shortcuts separately from stable tab numbers. |
| Escape | Dismiss just the topmost overlay, then exit a focused editor tool when appropriate. Never leak a dismissal into the underlying terminal. |

Register app shortcuts within the app only. Resolve browser defaults, terminal-native combinations and IME composition before dispatch. Provide a shortcut sheet, keyboard navigation, screen-reader descriptions and visible text focus. Ignore key repeat for Send. Never let a key down in one view act on key up in another. Keep a separate per-view focus memory.

When a dependency releases an open tab, navigate to the first eligible resumed mission only if the same account and workspace are foreground, no modal is open and the user is idle. A proposed idle default is 10 seconds, configurable. Typing, selection, IME, a menu, a pending answer and reading a diff override a timer. Otherwise postpone navigation and display **Mission resumed · Go Now**. Recheck focus at the instant of the switch. After genuine inactivity, a deferred switch remains eligible only while the resumed mission is open, relevant and still waiting for attention. Dismissal or deliberate navigation cancels it. **Go Now** can navigate immediately after a deliberate click. It never submits or approves anything. Cancel stale navigation, group bursts and never pull a minimized window forward or switch accounts without an explicit action.

A resumed hidden session gets a **Show session** shortcut. An inactive account gets a privacy-safe count and a deliberate **Switch and view** action. No duplicate tab, unexpected account change or focus transfer into a live terminal. Preserve pending native input if possible. When it cannot be reconstructed safely, offer a reviewable draft.

## 03 Session finder

```text
 New or resume a session                                         [×]
 [ Search missions, folders, files or words…                         ]
 [New in current project]   [Choose folder…]   [Priority · NORMAL ▾]
 Recent     Running     Paused     Pinned     External     All
 Studio    Fix playback synchronization            Running       [Go to tab 3]
 Studio    Check long exports                      Interrupted   [Resume]
 Tools     Improve prompt editing                  External      [Inspect]
 Selected · …\Client\Studio · Last change 14:32 · 2 queued       [Details]
 ↑ ↓ Choose                         Enter Open           Esc Cancel
```

**Search rules.** Use a centered application popup. Autofocus search. Escape returns focus and scroll to the previous view. Do not consume the typed search as a prompt. Start a new conversation only after a deliberate New action and folder choice. Rank exact titles, folder suffixes, pins and recency ahead of fuzzy matches. Include known filenames, previous prompt keywords and permitted conversation text. Offer project, state, origin and date filters, partial matches and typo tolerance. Clearly separate active, waiting for input, blocked, paused, completed, interrupted and handed-over results. Show a short last-work preview on selection. Keep search in the selected account, index locally, exclude credentials and purge search data with its source. Do not show another account's private titles in a global activity count.

**Starting fresh versus opening a specific session.** New opens the Windows folder picker or a selected recent project, shows the active account, billing, owner, priority, permission mode and a first title placeholder. Confirmed first open claims an unassigned folder atomically. A folder owned elsewhere opens the transfer review, even if reached through Recent, a shortcut, a symlink or an external entry. A known folder offers existing missions and an explicit **New independent session**. New never silently forks the previous conversation. Reject a missing path or unexpected identity change and offer **Locate folder**. Do not start work in a fallback directory.

**External discovery.** Discover existing conversations automatically from supported, authorized local Claude stores belonging to this Windows user. Mark them External. Read metadata without changing originals. Use the [documented session facilities](https://code.claude.com/docs/en/sessions) and, when supported, [active-session inspection](https://code.claude.com/docs/en/cli-reference). Use a versioned, read-only adapter for documented local session metadata only where necessary and permitted. No PC-wide search, private token scraping or reliance on an undocumented mutable database. Never assume a conversation belongs to the currently selected account because it is on the same PC. Show only a neutral unassigned count if ownership is unverified. Do not expose titles, snippets or search hits to the wrong profile. Resolve account, directory and ownership before showing private details or enabling execution.

An enumeration of background agents cannot prove a foreground external terminal is absent. Show **Already active elsewhere** or **Activity unverified**, offer read-only review and a supported attach or explicit coordinated close/recheck. Refuse a second writer when exclusion cannot be established. Race-check just before launch. Do not kill or take over independently running sessions.

**External launch rule.** Inspect is read-only. A verified existing managed session always reconnects. For an inactive, verified external conversation, explain whether native resume will append to its original history. Require deliberate **Resume** in the matching profile with an exclusive writer and enforceable mode. If the isolated profile cannot resume the original safely, offer a clearly separate new mission with reviewed context, or let the user reopen the original in its usual terminal. Never silently copy another account's transcript or use a new ID while labeling it a resume. If a second external writer appears later, hold managed input and explain the conflict.

### Closing and reopening

| What happened | What the user sees next |
|---|---|
| Close a mirror | Close just that view. Keep the process and controller. |
| Close an idle tab | Persist the view and draft, then retire the idle managed process after a verified save. Avoid leaving hidden idle workers. If persistence failed, retain a recovery view and explain. If mirrors still exist, preserve the run for them. A prompt awaiting an answer, pending queue or approved resume counts as active. |
| Close an active controlling tab | **Keep running in background**, **Safely stop and close**, **Cancel**. Show affected queue and mirror count. Background keeps the controller slot available. A remaining mirror can explicitly take control. Stop applies to the entire run and holds its queue, and all views get the result. Keep a visible Stopping state if interruption is unconfirmed. |
| Reopen a background session | **Reconnected** to the same process. The finder focuses an existing tab. Opening another view of the same session creates a live mirror. Reopening a closed controller reclaims control only when unoccupied. Otherwise offer Take Control. |
| Reopen a stopped process | **Restored** from the exact saved conversation ID in its original profile and project. Recheck permission mode and directory. Never choose the most recent conversation by accident. |
| Reopen interrupted work | **Interrupted** with last known operation, affected files and unsent work. Review, continue safely, or leave paused. No assumption that an interrupted command finished. |
| Reopen after transfer, reset or failure | Show current ownership, limits and holds. A missing transcript offers remaining local history and a clearly labeled new session. Never silently relaunch as the old mission. |

Persist the closed-view stack per account. Restore draft revision, selection, position, editor height, panels, queues, priority and available history. Use a timestamped read-only transcript view when live terminal state cannot be reconstructed. Never replay stored control sequences into a live terminal. [Claude's session documentation](https://code.claude.com/docs/en/sessions) distinguishes loading a transcript from attaching to running work and warns about simultaneous writers.

**Closing the last tab** leaves the finder in the dedicated window. **Closing the main window** uses section 14 and does not walk through individual tab-close prompts. Ctrl+Shift+T restores one closed view per press in the active account. Ignore key repeat and duplicate launch requests. If a project moves or another folder appears at a reused path, verify folder identity and ownership before restoring executable controls.

## 04 Architecture

### Technology recommendation

Use a Windows-first **C# 15 and .NET 11 desktop host, WPF window shell, Microsoft Edge WebView2 and a locally bundled TypeScript interface**. Start with self-contained managed deployment on supported Windows 11 x64. Verify the actual Windows and processor targets before declaring support. A host runtime, the WebView2 runtime and the CLI are separate prerequisites. The architecture is a recommendation to validate. The owner left the technology choice open.

| Choice | Why it fits | Trade-off or fallback |
|---|---|---|
| WPF, WebView2 and locally bundled React/TypeScript | Windows windowing, tray, input, installer integration and a dedicated Chromium surface. App-owned tabs and separate native diff windows. | Extra runtime. Test focus, pop-up placement, memory and rendering under scaling. |
| Avalonia with a native terminal or embedded browser | Useful if other desktop platforms become important. | Validate terminal parity, embedding, accessibility and packaging first. Cross-platform work brings little initial benefit here. |
| Dedicated Chrome profile or local HTTP app | Familiar browser shell. | External browser controls tab close, shortcuts, lifecycle and origin security. Would require a separate OS-authenticated bridge. Avoid for the baseline. |
| Electron | Integrated Chromium and terminal libraries. | Larger packaged runtime and another privileged process boundary. Keep as contingency if WebView2 interaction fails validation. |
| Full NativeAOT | Potential launch and deployment benefits for compatible components. | No all-AOT promise. Validate native interop, COM, reflection, diagnostics and dependencies. Consider only for small compatible helpers after profiling. |

Check [Microsoft's supported releases](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core), [C# versioning](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/configure-language-version), [WebView2 integration](https://learn.microsoft.com/en-us/microsoft-edge/webview2/get-started/wpf) and [NativeAOT limits](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/) at build time. Pin reviewed patches and use a migration plan for the next supported runtime.

### Process and data flow

```text
Main window, mirror views, file pop-ups      Dedicated renderer data per account
                       │ narrow typed actions and view events
Windows desktop host   │ windows, tray, focus, native file picker and clipboard
                       │ private authenticated local channel
Per-user coordinator   ├─ session registry, control leases, queues and scheduling
                       ├─ ownership, path policies, conflicts, accounts and usage
                       ├─ private database, draft revisions, snapshots and cleanup
                       └─ one supervised terminal worker for each live conversation
                                            │ Windows pseudoconsole
                                            └─ original Claude Code and owned children
                                      supported lifecycle hooks ↗     status data ↗
```

- **Host.** Own shell window handles and a separate [WebView2 data directory](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/user-data-folder) for each profile. Bundle fonts, icons and UI assets locally. Virtualize long lists. Use a supported terminal emulator such as xterm.js and a plain-text editor such as CodeMirror 6. Keep heavy diffs, indexing and compression away from the UI thread. No general browser address bar, external frontend scripts or Node access in the renderer.
- **Coordinator.** Start on demand under the Windows user. Single authoritative writer for state and scheduling. No always-on service. It outlives a hidden window, supervises the display process and recognizes explicit exit. A renderer crash can reconnect. A lost coordinator lease stops new input, leaves work uncertain and initiates controlled reconciliation. Recreate projections from committed events.
- **Terminal worker.** Use [ConPTY](https://learn.microsoft.com/en-us/windows/console/creating-a-pseudoconsole-session), ordered byte streams, separate input and output workers, bounded decoding, backpressure and explicit resize. Keep one authoritative terminal grid plus sequenced output. A background parser continues to maintain the grid when no view is visible. A mirror scales or scrolls the same grid. Only the controller can change its dimensions. Recover gaps with a fresh snapshot and subsequent sequence numbers. Preserve output during shutdown and bound scrollback. Test alternate screens, wide glyphs, pastes and redraw storms.
- **Process ownership.** Track handles, process start times and the child tree. Use [Windows Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects) with verified membership, constrained handle inheritance and kill-on-close for owned workers. Breakaway processes, external daemons and independently launched tools call for explicit tests. Never terminate processes by broad executable-name matching. No shared daemon for managed work unless ownership and complete exit can be demonstrated.

### Claude integration contract

The [npm distribution](https://code.claude.com/docs/en/setup) installs the native CLI. Launch the verified, unmodified executable from the selected installation with an explicit working directory, argument boundaries and a curated environment. Never treat a folder name, prompt, pasted text or terminal link as a command line. Do not hook private JavaScript internals. Keep the real interactive terminal on screen. A second CLI or paid sidecar must never process the same conversation to supply metadata.

At setup and after updates, record version, resolved binary, authentication source, effective settings and a capability matrix. Use session-scoped [settings overrides](https://code.claude.com/docs/en/settings) and the official [CLI reference](https://code.claude.com/docs/en/cli-reference). Detect inherited hooks, status lines, plugins, agents, managed restrictions and user rules. Preserve them when safely compatible. Surface conflicts and degrade the affected feature instead of editing global configuration or silently taking over a custom integration.

| Feature | Preferred evidence | If absent or ambiguous |
|---|---|---|
| Session binding | Version-supported ID, launch nonce, profile, working directory, process identity and SessionStart | Read-only until correlated. Never attach by title alone. |
| Prompt handling | UserPromptSubmit, consented queue record and correlated turn evidence | Hold sends. A terminal write or submission hook alone cannot prove model acceptance. |
| Tool execution | PreToolUse, PostToolUse, PostToolUseFailure, permission and interruption events | Record evidence level. Missing post-event means outcome unknown. |
| User attention | Interactive state signals, pending permission, notification and terminal state together | Keep input under human control. Do not infer readiness from a cursor, color or elapsed time. |
| Completion | Verified success against the recorded condition or an explicit completion override | A turn ending, interrupt, failure or silence cannot release a dependency. |
| Files and instructions | Verified file identities, change snapshots and InstructionsLoaded when supported | Distinguish detected from loaded. Report unknown attribution. |
| Usage | Documented account usage, status-line fields and observed error/reset data | Display source, age and last observation. No undocumented credential-based polling. |

Use bounded, account-scoped [official hooks](https://code.claude.com/docs/en/hooks). Validate payload size, schema, run identity, nonce, time order and duplicate events. An event from a project or terminal is evidence, never authority to grant access. Configure supported fail-closed behavior for necessary gating. Enforce containment independently. If a prompt integration is unsupported or ambiguous, **hold the prompt**, keep a visible review-and-send action and permit intentional terminal interaction. No blind synthetic key sequences, hidden per-tab polling conversations or automated permission clicks.

**Native interaction can change the target.** Watch for a conversation change, fork, reset, login, profile switch, working directory change, settings reload, permission change or process replacement initiated inside the terminal. Quiesce pending automation and revalidate the authoritative IDs, profile, effective billing, ownership, permissions and leases before the next operation. Never let a native conversation switch retarget an approved prompt, recovery, handover or file link. Offer to open the new conversation as a separate identified mission. Preserve the previous queue under its original identity. If the integration cannot enforce the transition, withdraw assisted control for the ambiguous surface. No visual relabeling of the old session as the new one.

## 05 State and control

### Identity and durable records

| Record | Required identity and state |
|---|---|
| User and account | Windows user identifier, logon identity, opaque account ID, display alias, provider principal and billing kind, credential reference, isolated configuration location, last verification. |
| Project and owner | Canonical root identity, validated path, volume, repository and worktree identities, owning account and transfer generation. |
| Mission and conversation | Stable mission ID, profile-bound Claude conversation ID, project ID, title, status, priority, dependency graph, last verified checkpoint and continuation policy. A transfer creates a new receiving conversation. |
| Live run and view | Run ID, process handle identity, generation, capabilities, mode, activity, latest events, controller lease, view ID, focus, pane sizes, scroll anchors. |
| Submission | Stable operation ID, revision, target IDs, type, encrypted payload reference, queue order, explicit approval, dispatch record, evidence and outcome. |
| Change and recovery | Canonical file identity, old/new hashes, version references, path lineage, evidence, prompt/run links when justified, timestamp and restoration record. |
| Supporting records | Draft bases and revisions, account quota observations, activity, dependency conditions, locks, handovers, notifications, cleanup and data ownership ledger. |

Keep separate state for **run** (opening, ready, busy, awaiting input, stopping, stopped, failed, unknown), **view** (control, mirror, disconnected, hidden), **holds** (usage, ownership, conflict, dependency, review, manual pause, billing, permissions, restart) and **mission** (open, completed, transferred, archived). A background view can be running. A resumed conversation can still be on hold. Keep all applicable reasons and show the one the user can act on first.

### One controller, many views

1. Open resolves the account, project and immutable conversation ID. Atomically reserve that key before launch. Concurrent opens converge on the existing run. A mirror can scroll, search, inspect and copy ordinary text locally. A duplicate app window or renderer reload cannot create a second scheduler, even during session startup. It cannot send keys, resize the shared grid, answer, change drafts, interrupt, restore files, write a handover or mutate queues. Publish the same draft, approval state, output, changes and queue revisions in both views. Exclude authentication and secret-entry surfaces from mirroring and replay.
2. Grant a renewable control lease with a monotonically increasing generation. Each mutation supplies the current run, account, owner generation, view, lease generation, expected state revision and operation ID. Serialize and reject stale, replayed or misdirected commands. No browser-side authority.
3. **Take Control** first freezes the prior writer, saves acknowledged drafts and pending revisions, then advances the generation and revokes the old writer in one transaction. Reconcile existing native input and the exact pending question before enabling the synchronized new view. Do not press Enter on handoff. If the old client was offline, retain its unsynchronized changes as a separate recoverable branch on return. Do not duplicate the current prompt.
4. On heartbeat loss, revoke control after a bounded grace interval. A reconnecting client first receives a snapshot and intervening events. A frozen writer cannot lock out all users forever. A disconnected view cannot cache keystrokes for later delivery.
5. Serialize mutations across concurrent launches, popup actions, native shortcuts, hooks and background jobs. Never turn stale clicks or permission replies into input for a later question.

An already approved background queue may proceed under its recorded authority without a visible controller. Taking control does not duplicate or cancel it. A newly granted controller may edit future queue items and stop pending work. Emergency **Pause All** or **Stop** from the trusted owner-level activity interface is distinct from a mirror action. Release a reservation on worker death only after verifying the process identity and reconciling partial changes.

### Delivery and interruption

Saved draft → approved queue → reserved for dispatch → dispatch attempted → submitted → processing → finished, failed or interrupted. Also support canceled, blocked and **delivery uncertain**.

- Commit the approved content and target before dispatch. Keep one outstanding send per conversation. Recheck identity, readiness, current prompt mode, parent mission, dependencies and holds at the last safe point. Bind an approved message to its reviewed revision. Reordering, editing and cancellation affect queued entries only. Replacing an approved item creates a new reviewed revision. **Save queued change** deliberately approves it. Never send text being edited. A conflict with dispatch shows the actual submitted revision. Use Stop or Stop & Edit once dispatch has begun. Distinguish tools' own internal queues from the app queue. Never put the same prompt in both.
- A crash between writing terminal bytes and observing acceptance is ambiguous. Record the attempt durably before the write. Reconcile against reliable run and transcript evidence. If unresolved, show **Check delivery** with the original text, time and choices to mark sent, deliberately resend or discard. Never silently retry an ambiguous prompt or side effect.
- **Stop** freezes later dispatch first. Request a supported interrupt, wait for confirmation, track remaining sub-processes and show incomplete operations. Escalate visibly only to managed work if necessary. A stopped response does not undo earlier changes. **Stop & Edit** additionally restores the original prompt into a separate draft, preserves other drafts, links the earlier request and exposes its changes before resubmission. The revised prompt explicitly identifies the interrupted request it supersedes. Completed prompts support Copy, Edit & Resubmit and View Changes. Interrupted prompts support Review Changes, Edit and a verified Continue option. After Stop & Edit, permit one deliberate revised submission ahead of the paused backlog. Do not release any other hold. Other items stay paused until **Resume queue**.
- Direct terminal submissions must enter the same activity model when detectable. Do not apply app transformations to slash commands, interactive choices or permission answers. Suspend queue automation while an unsent terminal line or unknown interactive state could collide with delivery.

**Prompt controls.** The visible primary button reads **Send** when ready and **Queue** during work. Ctrl+Enter uses the identical path once per keypress. Pending permission or an unresolved prompt blocks dispatch. While waiting, show **Queued · 2 ahead**, the destination and a reason. Expose Edit, Reorder and Cancel on the queue and **Request cancellation** for an in-flight submission. Never cancel an unrelated turn. If a native send occurred outside the app, show Edit only when its original text is recoverable. A changed project, dependency, destination or materially outdated coordination message triggers review before automatic delivery.

**Restart authority.** Preserve the distinction between an approved queue and an interrupted action. The first can resume from its unsent head after all holds clear. The second needs trusted evidence of the last completed step, any child command and the next authorized step. If a safe continuation cannot be established, show **Review what ran** and hold successors. Never replay the entire original prompt simply because a dependency or limit cleared.

## 06 Accounts

### First-run choices and independent workspaces

Offer two clear cards, **Use my Claude subscription** and **Pay as I go with an API key**. Explain that personal Pro pricing is region dependent, with [US monthly pricing listed at $20 when checked](https://support.claude.com/en/articles/8325606-what-is-the-pro-plan). Link live pricing. [Console API usage has separate billing](https://support.claude.com/en/articles/9876003-why-is-claude-api-usage-billed-separately-from-my-paid-claude-plan). Never imply that Pro funds an API key. No purchase, automatic upgrade, extra spending, payment fallback or surprise paid test call.

For the subscription path, launch the official Claude Code sign-in and let Anthropic handle email, browser verification and subscription credentials. Verify the returned identity and billing source before activation. Never collect a Claude password, parse OAuth secrets, reuse browser cookies or present an imitation provider login. For API keys, prefer supported credential provisioning, masked native entry, protected per-user storage and the narrowest supported delivery method. Never expose keys to web UI scripts, arguments, logs, project files, known-to-be-shared environments or snapshots. Check whether children can inherit any credential and disclose residual risks before enabling an integration.

Use one [Claude configuration directory per account](https://code.claude.com/docs/en/authentication) via `CLAUDE_CONFIG_DIR` for app-managed runs. Sanitize conflicting inherited authentication, endpoint and provider settings for each launch without changing the user's machine. Use supported auth status, detect conflicting credentials and stop billing-dependent work if the actual account differs. Never infer identity solely from an alias or email. Two keyless Console sign-ins can share state outside these directories. Do not claim that case is isolated. Where reliable separation is unavailable, mark that path unsupported and offer the supported user-owned API key route.

Users may add another email subscription or API profile. A permanent selector shows a distinct alias, masked identity, icon, color, billing kind, usage and running count. Offer **Add account** and **Manage accounts**. A persistent activity indicator gives running, waiting, approval and limit counts by alias. Choosing a specific alert deliberately opens the correct workspace and session after revalidation. Show a short **Switched to** notice. Recheck the profile before restoring input focus. Switching replaces the complete tab set and private UI state immediately. Previous work continues unless held. Reveal another account's detailed content only after deliberate selection. Keep conversation discovery, drafts, queue, clipboard actions, search, auto-memory, history blobs and activity scoped. A shared file tree, ordinary OS clipboard and Turbo run remain possible paths between profiles.

Account switching changes the visible workspace. A mission changes identity only through the explicit project handover in section 13. Never reopen a source transcript as another account or move credentials. No automatic account rotation.

**Account changes during work.** Do not prefill a new profile with another profile’s login. If browser authorization returns the existing account, identify that fact and offer **Use existing account** or **Sign in again**. Never present the same principal as a second allowance. Confirm the effective billing identity before sending, after reauthentication and on credential changes. Pause affected work on sign-out or mismatch. Relinking the same verified identity may restore its own history. Changing the identity creates a separate workspace. Do not transfer a profile's drafts, file grants or pending decisions by changing its label or key.

On a switch, detach outstanding permission dialogs, pop-ups, stale search responses and late events from the newly visible workspace. Keep their state in the source account. Clear sensitive previews, pending focus jumps and account-specific UI caches. Warn that already copied text and an external editor window may still be visible outside the app. Background jobs keep running only under their original identity.

### Instruction visibility and platform constraints

- Select the supported session-scoped **Project instructions** setting for both files by default so sessions load `CLAUDE.md` and `AGENTS.md` together. Respect user/global and managed policy, parent directories, conditional/nested rules and existing imports. Explicitly handle the fact that a separate config directory may lack a user's original rules. Allow a reviewed read-only reference to their applicable global instruction file without copying credentials, auto-memory, plugins or histories between profiles. Do not silently import a different account's material.
- Show **Loaded**, **Detected · unverified**, **Not loaded · reason** and **Not present** with path, scope and refresh. Open read-only, offer **Open in Notepad++** through normal ownership checks. Native [dual-file support](https://code.claude.com/docs/en/memory) and [loading events](https://code.claude.com/docs/en/hooks) differ by version. Direct AGENTS.md support is documented from 2.1.277 and its direct load event from 2.1.346. Check actual capabilities. Show a count and status by user, project and nested scope. If dual loading cannot be confirmed, explain which file may have been missed and offer recheck. Do not silently change the settings of the external terminal. Never write imports into the project or count detection as a confirmed load.
- Treat instructions as guidance, never as a change to enforced authority. Preserve user rules, Git hooks and managed restrictions. Project documents, tool output, repository hooks and model text can contain untrusted instructions.
- Before enabling automatic submission, queued delivery, unattended recovery or distribution, confirm the applicable [consumer terms](https://www.anthropic.com/legal/consumer-terms) and [Claude Code integration rules](https://code.claude.com/docs/en/legal-and-compliance) for the surface and account. The user's login belongs in the unmodified official CLI. Leave subscription traffic entirely under first-party CLI control. Use only supported and permitted mechanisms. If unattended execution cannot be confirmed, retain the reviewed queue and show **Ready · Continue**. Do not switch billing routes to work around a restriction. Use original branding without implying vendor endorsement.

## 07 Execution and security

### Three modes

| Mode | Expected behavior | Honest failure behavior |
|---|---|---|
| Restricted | Allow verified low-risk operations and valid trusted operations. Ask before unfamiliar, sensitive, destructive, external or conflicting actions outside those grants. Approved Git behavior is defined below. Present path, reason, exact redacted command, likely effect, scope, Allow Once, This Session, Trust and Deny. | Unanswered requests wait. Preserve native prompts. Expire grants with their scope. |
| **Project** · factory default | Autonomously allow verified work inside the assigned folder, descendants and explicitly approved resources. Allow only necessary runtime access outside that set. Avoid workspace approval interruptions. | Quietly deny what cannot be contained. Tell Claude and the bell what happened. Continue independent work. Hold blocked dependents. |
| Turbo · explicit | Maximum native autonomy under the current ordinary Windows identity wherever supported. No extra workspace approval friction. Strong persistent label, managed activity and Stop. | Provider restrictions, Windows access checks and billing or ownership rules still apply. Never elevate or claim guaranteed containment, complete monitoring or universal recovery. |

**Scope.** The general default can explicitly be changed to Turbo after a plain warning. It affects genuinely new sessions only. A local override lasts for that live process, including a tray interval. Closing a view does not expire a running process. After termination, restart, resumption from transcript or ownership transfer, expire the temporary grant. Use Project or the last safer authorized mode for restored sessions. Explicitly validate the effective CLI permission state on resume. Never allow a stale saved bypass state or terminal mode shortcut to silently exceed the selected mode. A meaningful change of isolation may require a controlled process restart and review. The app’s general default applies only to intentionally created new sessions. Never change a machine-wide or regular Claude Code permission default. A transfer is a continuation for permission purposes even though a fresh destination conversation is created. Do not let a general Turbo default silently widen a transfer or restore.

**Two decisions the UI must distinguish.** Enabling Turbo is deliberate. Explain that native unrestricted access can see other same-user profiles and can send data outside configured destinations. [Anthropic recommends isolation for permission bypass](https://code.claude.com/docs/en/permissions) and reserves some prompts. Keep the owner’s maximum native option within supported permissions. Changing back to a contained mode requires proving every relevant worker is contained before displaying its protected status. In contrast, a workspace denial in Project Mode posts one compact resolution, never a stream of modal prompts. If Claude itself needs a non-skippable answer, explicitly show **Waiting for your answer**.

**Real containment is a gate.** [Claude permission rules](https://code.claude.com/docs/en/permissions) and [the CLI's Bash sandbox](https://code.claude.com/docs/en/sandboxing) cannot provide the required native Windows boundary alone. Validate an OS-restricted process tree, for example a scoped [Windows AppContainer](https://learn.microsoft.com/en-us/windows/win32/secauthz/appcontainer-isolation) or comparably verified mechanism with brokered file and network access. Prove compatibility with the CLI, Windows tools, authenticated use, ConPTY, child processes, agent plugins, tool servers, hooks and generated build scripts. Use minimal, explainable read-only runtime and tool grants plus private scratch space. Do not change project permissions recursively to make an experiment pass.

**Fallback for unsupported tooling.** Disable unsafe capabilities at their effective enforcement point. A verified contained subset can perform narrower operations. If the CLI itself, its children or networking cannot be confined, withhold execution in Project Mode for that configuration, retain draft and review features and explain the limitation. Never represent a command filter or working directory as a sandbox. Never silently launch unconfined or switch to Turbo. Native Windows compatibility plus unrestricted shell access plus strict containment is an unproven combination. The owner chose silent denial over unsafe fallback.

**Check the effective boundary.** A tool blocked for operating outside the project remains blocked unless the owner deliberately authorizes an enforceable exception. If broad native access is selected explicitly, distinguish a policy the app can enforce from activity it can only observe. A recovery snapshot cannot undo an external transmission. Never describe an unobserved period as clean or a lost connection as a stopped agent.

### Security controls that apply across the system

| Risk | Required control |
|---|---|
| A second Windows account opens a copied URL | No listening web server or remote access by default. Use OS-authenticated local channels, explicit [pipe security descriptors](https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipe-security-and-access-rights), deny remote clients, verify user and logon identity on connection and reconnect. Protect all data directories with restrictive Windows ACLs. A copied URL or process ID conveys no rights. |
| A project prints a fake banner, terminal escape sequence or executable file link | Follow [WebView2 security guidance](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security) and [terminal security guidance](https://xtermjs.org/docs/guides/security/). Restrictive content policy, known local origin only, no remote scripts or generic host object. Validate source frame, payload, action, view capability and target at every message. Render text safely. Disable terminal-controlled clipboard, navigation and privileged effects. No shell execution from a link. Use an authenticated host surface for privileged choices. |
| Reading the wrong disk location | Validate resolved handles, canonical paths, volume and file identity before each relevant action and recheck before replacement. Account for links, hard links, junctions, renamed parents, alternate streams, device paths, case, Unicode, UNC, mapped drives and nested roots. Deny ambiguous or unsupported targets. Prevent rights changes through aliases or path races. |
| A trusted command launches other code | Scope trust by account, project, executable identity, argument shape, directory, duration and purpose. Revalidate changed scripts and tools. A familiar command can run repository code. Assess children, plugins and hooks. No name-only blanket trust in an interpreter. |
| A process tries to obtain private application data | Separate host privileges from workers, restrict inherited handles and secrets, protect app folders and credential references with per-user controls such as [Windows DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata). Use reviewed authenticated encryption for sensitive persisted content. Never put raw keys in the renderer. An administrator, same-user malware, an unlocked desktop user or unrestricted Turbo cannot be assumed excluded. |
| Network transfer to an approved site | Distinguish provider communications from project downloads and data uploads. Bind capabilities to approved destinations, protocols, project and account. Recheck redirects, repository remotes and destination changes. In Project Mode deny unfamiliar connections. Restricted Mode may request a scoped grant. Enforce direction through a purpose-specific broker where feasible. An encrypted general connection or a GET request alone cannot prove download-only behavior. Deny ambiguous traffic in Project Mode. |

**Trusted folders** have read-only or read/write scope, with one-use, current-session and persistent project/account grants. List and revoke them in settings. A persistent grant never follows a transfer automatically. Preserve separate settings for trusted commands and network directions. Restrict sensitive paths and clipboard operations. Scan exports, drafts bound for sharing, transfer text, logs and snapshots for obvious secrets, minimize collection and show review where certainty is impossible. Automated screening cannot guarantee that sensitive information is absent.

**No catch-all trust.** In settings, separate the project folder, approved additional folders, trusted operations and destination permissions. Show scope, current access, expiry and **Revoke**. For each approved service, separate **Download** and **Send project data** controls. Explain at onboarding that using Claude itself sends prompt and selected context to the chosen provider. A trusted command grants no folder or network exception. Recheck at dispatch and apply revocation to future actions immediately. If a running process retains an open handle, show this and stop or re-create the affected worker when required. Granting access never repeats an uncertain command automatically.

**Autonomous Git.** Within an approved repository, destination and effective mode, delegate ordinary and destructive Git decisions to the existing Claude workflow and project rules. This includes commits, pushes, resets, branch deletion, history rewrites and force pushes when otherwise authorized. An approved Git operation triggers no extra workspace confirmation, activity badge, bell entry or toast, including for destructive operations. This specific choice supersedes the general risk prompt for that approved Git scope and the general Turbo notification rule. A separate untrusted operation bundled with Git never inherits that exemption. Keep quiet, redacted evidence for review and let Claude summarize outcomes. Honor repository protections, explicit instructions, native approvals, signing and hooks. Serialize repository-wide mutations against competing writes. Approval of one remote does not approve a changed endpoint, credential export, release publication or unrelated network access. No silent permission expansion. Remote side effects and lost Git history may be irreversible.

### Blocked actions and the bell

Give Claude a short denial reason through a supported [pre-tool decision](https://code.claude.com/docs/en/hooks) where available. Include the action, minimum missing access and one permitted alternative. For a denial observed later, deliver the explanation at the next safe supported context point, once, with no hidden model call. If delivery cannot be established, show **Agent notification unconfirmed**. Ask Claude to say what failed and the simplest fix or workaround in at most two short lines. Continue independent work. Distinguish a denial before execution from partial failure and reconcile any partial effects before retry. Suppress identical retries until conditions change. Use a trusted, concise UI even if Claude cannot receive the event.

> **Library outside project**  
> Grant read-only access to the shared library to run these tests.  
> **Review folder** · Details · Dismiss

Offer Allow Once or Trust only for a verified, grantable scope. Never propose disabling safeguards. If resolved, group under **Resolved · used local library**. No-action items remain quiet.

Bell entries group by mission and action. Track time, duration, account, tab, prompt, working directory, purpose when known, changed paths, observed additions/removals and recovery links. Report success, failure, denied, partial and unknown. Include a small unread count, filters, mark-read and emergency stop. Exclude routine and destructive Git activity from notifications. Keep Git results in the session summary and quiet history. Show Turbo entries as completed operations arrive, with expandable chronological steps. Include observed locations, precise redacted commands, outcomes and **View before / after** per file. Distinguish **No observed change**, **No baseline** and **Unknown**. Provide a compact end-of-mission rollup for non-Git activity without a second toast per operation. Preserve critical safety or data-integrity incidents without duplicating Git summaries. Never claim to audit invisible nested operations. Keep detailed records within retention limits.

For example, show **Build stopped · Library outside project** with the action **Review read-only access**. If a verified in-project alternative succeeds, update it to **Resolved · Used the local library**. Show the one exact location and command in Details. Do not use a second toast for each retry.

## 08 Prompt editor

### The editor people actually type in

Start compact below the terminal. Support dragging taller, collapse, expansion to a full writing surface and focus mode while keeping mission and usage visible. Remember caret, selection, scroll, layout and text settings per session. Avoid new-line jumps in the terminal. Model plain text as the authoritative value for save, copy, undo, comparison and send. Formatting and syntax colors are a separate view. Never send hidden markup.

- **Presentation.** A line-number gutter aligns with wrapped lines, highlights the active line and shows section stripes. Include font size, word wrap, heading/list structure, quotation, code fence, role, rule, prohibition, emphasis, path, placeholder and tag highlighting. Offer vivid, calm and color-blind-friendly themes, a color key and paired tag indication. Never change the underlying text to color it.
- **Editing.** Smart indentation and continued numbered, bullet and checklist items, Tab and Shift+Tab for indentation with an accessible focus escape. Move, duplicate or delete lines. Find and replace, go to line, undo and redo with caret preservation. Bound undo by operations and memory. One transformation or accepted merge is one undo step. Preserve Hebrew and other keyboard layouts, mixed direction text, composed characters and input methods.
- **Status.** Show saved, unsaved, syncing, conflict and offline states plus line, column, selected and total lines, words, characters and estimated tokens. Differentiate prompt estimates from the model's context and billable usage. Flag possible placeholders, unbalanced tags, duplicates or conflicting rules as suggestions. Never rewrite or send on a linter's decision.
- **Keys.** Ctrl+S saves without closing. Ctrl+Enter is the only agreed editor submission shortcut. Enter adds a line. Ctrl+Z/Y undo and redo. Ctrl+F/H find and replace in editor context, F3 next, Ctrl+G line, Ctrl+Shift+D diff. Use Alt+Z for wrap, Ctrl+=, Ctrl+− and Ctrl+0 for text sizing, Ctrl+Shift+F for focus mode, Ctrl+/ for the shortcut sheet and Ctrl+M for moving focus with Tab. In editor focus support Alt+Up or Down to move, Ctrl+D to duplicate and Ctrl+Shift+K to delete lines. For host collisions expose a menu equivalent and explain the effective binding. Avoid editing shortcuts colliding with app tab keys.
- **Recovery.** Persist revisions locally during continuous typing with a short bounded interval, proposed at most 1.5 seconds between checkpoints under normal conditions. Flush on tab transition, explicit save, controlled close and sleep where possible. Warn if durable save failed. Save a pending rename and text consistently. Show a difference preview before discarding actual changes. A recovery checkpoint does not silently mark the draft as deliberately saved. Show **Unsaved · backed up** when appropriate. No warning when nothing changed. On a crash offer Restore Draft, Compare or Discard and flag a changed base. **Diff** compares current text to the last deliberate save with green additions, red removals and folded unchanged ranges. History offers preview, copy and undoable restore into the editor. Selecting a revision never submits or overwrites an external file.
- **Reusable prompts.** A small menu opens private, named templates with optional account/project scope. Import plain text or Markdown as an editable copy, find by title or tag, preview placeholders and insert at caret or into a new draft. No implicit file reads, command interpolation, cross-account sharing or automatic send. A library is user-owned content. Prior revisions follow retention.

### Notepad++ and late saves

1. **Open in Notepad++** resolves a user-approved installation and a unique draft file under protected app storage outside the project. Preserve encoding, newlines and deliberate trailing whitespace. Associate the file with account, project, session, draft ID and revision, never just a tab title. Treat its path as data. Reject changed identity or links that would redirect access. Without the optional editor, show installation guidance and keep the integrated editor fully usable.
2. Track a common saved base, current workspace revision, on-disk version and last known write origin. Watch the directory for replace/rename saves, wait for a stable read, hash, and reconcile after missed events or focus return. Ignore the exact echo of an app write. Handle locks, deletion, read-only permissions, partial writes and unexpected encoding explicitly. No delete-and-recreate loop.
3. A verified external save automatically updates a clean workspace draft. A deliberate workspace save updates the linked file automatically when its saved base and external buffer are confirmed unchanged. Step 4 governs uncertainty. If both diverge, save protected recovery copies and three-way merge independent edits. Before a file replacement compare the disk base again. Preserve undo, caret and scroll. Show a quiet **Changes merged · Review · Undo** indicator. For overlaps, show both versions with Keep Left, Keep Right, Keep Both or Edit Manually. Do not submit from a known unresolved state.
4. A file watcher cannot observe unsaved text in the external editor. [Notepad++ reload preferences](https://github.com/notepad-plus-plus/npp-usermanual/blob/master/content/docs/preferences.md?plain=1) vary. Default to a protected exchange copy or pending workspace revision when the external buffer could contain unsaved work. A proposed stronger integration is an optional, separately approved Notepad++ connector if its reliability and need are demonstrated. Use a verified dirty-state signal if available. Otherwise show **Save in Notepad++ to sync** and an explicit safe export/reload action. Never overwrite an unverified open buffer or change another app's preferences silently.
5. When sent or queued, freeze the submitted revision and allocate the next draft separately. A late save from the old Notepad++ tab becomes **Recovered edit to a previous prompt**. Offer comparison or a new draft. Never mutate a queued message, resend, erase the new draft or cross a profile boundary. Ctrl+S and external file saves never send.

Keep **Saved here**, **Synced with Notepad++**, **Pending external save** and **Conflict** distinct. Bind late edits to the same account and draft even after a tab title changes, a mirror takes control or a profile switches. Show divergent versions alongside their common base. Saving or resolving conflicts cannot approve a queued revision. Prevent an external save from displacing text under review.

## 09 Coordination

### When missions share a folder

Keep a live project panel of stable tab numbers, titles, short current tasks, states and observed files. Each row jumps to the exact tab. Mark active, idle, waiting and completed work. Show live changes without moving the user’s reading position. Redact sensitive names when needed. A compact context addition accompanies the next normal eligible prompt only after a material change, once per recipient and revision. Coalesce small changes. Never send a new paid prompt just to update status, inject into interactive replies or expose private transcripts.

> **Also working here**  
> Tab 3 · Playback repair · editing Playback.cs  
> Tab 5 · Timeline tests · waiting for Tab 3  
> Preserve other changes. If coordination is needed, propose a short question or constraint for the owner to review.

Treat agent-supplied fields as untrusted data with length and character bounds. Keep the trusted instruction separate. Destinations are resolved from an eligible same-account, same-project session list. No hidden cross-account relay, automatic forwarding or agent-issued control grants.

**What counts as a change.** Include an initial summary when peers exist. Update after a meaningful start, stop, task or file overlap, release or constraint change. Exclude the receiving mission itself, timestamps and incidental progress. Compute the latest safe summary at dispatch and show what was added. Mark a revision delivered only on reliable submission evidence. Include a brief release notice when a relevant peer stops. Stale messages cannot keep a file locked.

**Turning a request into a card.** Tell each eligible agent it may propose a question, warning or constraint for a named peer. Accept a bounded suggestion through a verified session event with target, type and plain text. If unavailable, support **Prepare for another session** on selected terminal text with a target picker. Never convert arbitrary terminal output into a trusted control or grant. Offer **Reply via owner** with the same review requirement.

### Human-mediated messages

Show outside terminal scrollback. A proposed message has one clear purpose and remains visible until handled.

> **For Tab 5 · Timeline tests**  
> From Tab 3 · Playback repair  
> I am changing Playback.cs. Please preserve my edits and check before changing the same method.  
> **Copy & Go to Tab 5** · Copy only · Dismiss

On **Copy & Go**, validate the exact recipient before clipboard access and again on arrival. Write the displayed message to the clipboard on that click, navigate and prepare a separate editable incoming card. Use a distinct success toast. Edits after copying change the review card only. Offer **Copy updated text**. Copy Only stays on the source. Show **Copied · Ready for Tab 5** only after success. If clipboard access fails, keep the review card and report **Prepared · Clipboard unavailable**. Flag possible secrets and explain OS clipboard history or sync where relevant. Validate the target after renames, closure, handover or account switches. Show clear source and target, preserve the ordinary draft and require **Send** or **Queue**. On approval, use the same durable queue. Never send solely because a tab opened. Persist pending cards and flag stale advice if circumstances changed. A mirror must take control before submission. **Queue** while busy authorizes delivery at the next eligible turn without another Send click. If already queued, edit or cancel the existing item. Prevent a duplicate submission of the card.

### First writer and dependencies

- Obtain a short-lived reservation before a proven write. Use canonical file IDs or validated parent and final names for new files. The first active writer continues. Pause the second conflicting action before it writes wherever enforceable. Show the file, both tab numbers and titles, **Keep Waiting**, **Coordinate** and **Review Conflict**. Independent work may continue. Never let an older plan overwrite newer work simply because the reservation ended. Never let a mere timer release a live writer without checking the operation. Recheck content hashes before granting the next write.
- For uncertain multi-file operations, reserve a wider affected scope or a project/repository-exclusive window. Allow verified safe actions. If another session is editing and effects remain unclear, ask for a decision before the conflicting action runs. Restricted Mode uses a direct approval. Project Mode uses a nonmodal review card, defers the risky step and lets independent work continue. If the competing edit ends, reassess. When still uncertain, keep the action blocked. Review cannot bypass an unenforceable boundary. For directly observable, coordinated Turbo work retain normal scheduling and warnings. An unconfined process can still change files outside the coordinator. Reconcile external activity and stop claiming exclusive control when proof is absent.
- Reads and nonoverlapping work may proceed. External editors cannot be forced to honor a cooperative reservation. Detect changed bases, reconcile before writes and flag uncertain effects. A file reservation is distinct from **Wait for Tab**, which represents a mission dependency.
- Suggest links when files or goals overlap. Show the reason and require confirmation or manual selection in the dropdown. Reject self-links and cycles, including across chains. Record a concrete condition, such as a specified test passing against the expected revision, an observed artifact with verified content, or user confirmation. A model's claim, inactivity or end of response is insufficient.
- Keep **Mark Mission Complete** available to the controller. Record a user override and warn if activity or checks remain. Never release ongoing file operations, other holds or security checks through a completion override. A failed, canceled, deleted, transferred or unavailable blocker leaves dependents explained and paused until remapped or confirmed.
- On release, validate all holds again, resume eligible missions in priority order and apply the focus rules in section 02. Show **Tab 4 resumed · Tab 3 completed**. Do not cascade focus through multiple tabs.

Treat multiple confirmed prerequisites as all required unless the owner explicitly changes the links. When evidence goes stale, another branch becomes active or the supposed result came from an earlier revision, verify again. Tie each release to its condition revision so repeated events and manual completion racing an automatic check cannot start a successor twice. A hidden waiting tab can resume only under its own existing authorization.

## 10 Change history

### Capture and attribution

1. Establish a bounded baseline for eligible files when monitoring begins. Select relevant code, tests, docs, configurations and user text. Respect configurable exclusions for generated outputs, dependency trees, caches, build folders, large media, binary data and secrets. Always protect app data, credential stores and denied roots. Record the reason when only metadata is possible.
2. Combine directory notifications, pre/post operation snapshots, stable reads, content hashes, file identity, rename correlation, incremental rescan and recovery scans. Track Claude, other agents, manual edits, Notepad++, Git and outside programs. Store each distinct version actually observed. Coalesce duplicate notifications for the same save, never distinct captured intermediate saves. A change back to an old hash gets a new timeline event even when the blob is reused.
3. Sequence events per project and record local display time from UTC, observed old and new paths, hashes, sizes, operation evidence, run, prompt and confidence. Keep prior content when eligible before deletion. Handle file recreation, case-only rename, branch replacement, mixed line endings, BOM and permission errors. Detect symlink changes without following an unsafe target. Treat a mass checkout as a group with expandable files.
4. [Windows file event buffers can overflow](https://learn.microsoft.com/en-us/dotnet/api/system.io.filesystemwatcher). On overflow, shutdown gap, watcher restart, ambiguous rapid writes, disk pressure or unreadable files, mark the interval incomplete and reconcile from the last good manifest. Reconciliation restores known current state only. No fabricated intermediate saves or retroactive knowledge of what happened while the app was closed.
5. Use **Confirmed session**, **Possible association**, **External / Unknown** and **Capture gap**. Timing alone never proves author. Group confirmed changes by prompt and session. Keep ambiguous or shared changes in the project view with a reason. Maintain separate gross event totals and net before/after totals. A session-level revert must never absorb an intervening outside edit.

**Monitoring boundary.** Monitor authorized project roots while monitoring is active, including tray operation, and show coverage, last successful scan and any gaps. A permission change or ownership transfer closes the prior account's capture interval. Stop its watchers, reject late events under the stale owner generation and rebuild a baseline only under the new owner's approved scope. Reopening after complete exit can discover a net change without reconstructing unseen saves. Never join an archive from one account to another account’s timeline.

**Checkpoint semantics.** Create explicit review points at observed prompt boundaries and before multi-file restoration, and allow a named manual checkpoint. Each stores the relevant file version references and identifies omissions, gaps and uncaptured files. Do not promise a project-wide consistent instant while uncontrolled writers are active. Reserve a verified baseline for a restore or clearly offer partial review only. A checkpoint is subject to the same history retention rules.

### Review workflow

**Changes** opens a collapsible, resizable right panel. Default to the current session, with a clearly separate project scope for permitted history. Chronological groups expand from prompt to files to individual saves. Offer search, filter, timestamps, counts, mark reviewed, full-screen review and independent scroll. Incoming changes show a badge without reordering the item being read.

Make observed modified filenames visibly clickable and keyboard accessible, including recognizable path-and-line references. Prefer the exact saved event over the current file, even after a rename or path reuse. A verified terminal filename resolves through a [terminal link provider](https://xtermjs.org/docs/api/terminal/classes/terminal/) against the originating run, prompt, captured revision and project. On click open a **separate, nonmodal application window**. Bind it permanently to the original account, conversation, file identity and history scope. No new session tab, browser navigation, automatic execution, external lookup or active-tab retargeting. If a path is ambiguous, show candidates. When there is no attributable modification, say so.

> **Playback.cs · Tab 3 · Fix playback synchronization**  
> 14:32:18 · Modification 3 of 7 · +8 −6  
> **Previous** · **Next** · Timeline · **View All Session Changes**

Open the exact linked modification and center its first relevant change. If uncertain, open the newest confirmed change for this file in that conversation with **Latest available · exact reference unknown**. If the requested version expired, disclose this even when an alternative exists. **View All Session Changes** expands to every attributable file and recorded version of that Claude conversation with a one-step return to the original change. Previous and Next move through attributable versions of the selected file, preserving the version under review when new changes arrive. Show **New changes available** instead of jumping. Folder-mates, other sessions and external changes stay outside this history. Show an attribution gap when a diff would mix authors. Distinguish the current disk preview used for restoration from this historical scope. Keep the window bound when switching tabs. Conceal it when switching away from its account.

Show unified green **+** and red **−** rows, old/new line numbers, accessible patterns, intraline word or character emphasis for replacements, expandable unchanged context and optional side-by-side display at wide widths. Include search, copy selection, prompt reference, timestamps, top-level totals and a timeline. Virtualize long diffs, cap expensive comparisons, fall back to chunks or metadata with a precise reason. Do not render arbitrary file content as active HTML.

### Reversible recovery

Allow selected lines, a change block, file, multiple files, attributable prompt and earlier checkpoint. Include file creation, deletion and rename when safely recoverable. Build an inverse patch from the original before/after versions, apply it provisionally against the latest version and show the **current → proposed** result. Use three-way matching to preserve later changes. On conflict offer manual resolution, independent safe parts or cancel. Do not assume historical line numbers still identify the text.

Pause competing app writers, acquire locks in stable order, revalidate owner, target, links, permissions, current hash, free space and all source blobs. Require confirmation of the exact preview. Create a verified recovery snapshot first. If this is impossible, disable destructive restore and allow copy/export where safe. Apply recoverable per-file replacement and a durable multi-file journal, verify results and report any incomplete paths. Never describe a multi-file update as atomic. After a crash offer deterministic continue or rollback only after checking hashes. Record restoration as another change so it too can be undone while its baseline remains. Do not silently change branches, rewrite Git history or reverse remote operations.

Keep historical windows read-only for mirrors and nonowners. Changing accounts, transferring ownership or losing the lease invalidates any prepared restore. Recompare before applying. An expired or evicted version must never silently resolve to another change. For a rename, deletion or recreated path, confirm both path identity and the expected prior content. Present the exact scope of undo, including any unrecoverable external side effects.

## 11 Storage

### Private, bounded and recoverable

Use an application-specific directory under the Windows user's local application-data folder. Separate runtime, profile, private browser, draft exchange, version blobs and diagnostics. Maintain an ownership ledger for installation, cleanup and uninstall. Keep private account data and app-generated storage out of source repositories. The single explicitly prepared project handover is governed by section 13.

Use a small transactional local database, such as SQLite, with a serialized write path, account-partitioned stores and a minimal cross-account registry for ownership, resource budgeting and coarse background counts. Use atomic versioned migrations with rollback, startup integrity checks and bounded local backups. Include [write-ahead logs and checkpoints](https://www.sqlite.org/wal.html) in size accounting. No database on network shares. Encrypt sensitive payloads and indexes appropriately. Recover from corruption in read-only mode before rebuilding any disposable index. Do not erase surviving originals to repair an index.

For file contents, compress immutable versions and deduplicate within an account, with per-profile keys. Store small files whole, use bounded delta chains for larger text when beneficial, and periodic full bases. Validate checksums on read. Write and verify new blobs before committing references. Recover interrupted writes and collect true orphans. Before pruning a referenced base, rebuild and verify surviving versions independently. Keep temporary cleanup space within a reserved budget.

| Class | Retention and ownership |
|---|---|
| File history, recovery copies, prompt revisions, completed handover backups, app diagnostics and disposable activity detail | Expire by 168 hours from original capture, sooner under pressure or a shorter user setting. Reopening, moving or compressing a record never extends that deadline. Apply earlier eviction under budget or disk pressure. Expire corresponding content indexes and previews. |
| Temporary buffers, stale render cache and abandoned staging | Remove promptly when no longer needed. Reconcile after crashes. Avoid routine full terminal recordings. |
| Current unsubmitted draft, pending queue, unresolved delivery, required recovery journal, active handover state | Protect until resolved. Warn about unusually large retained state. Keep only the current necessary content and references. |
| User settings, approved templates, pins, account identity, minimal mission status and ownership | Durable until intentionally removed. Minimize sensitive text. A preserved title does not guarantee recoverable history. |
| User project, root handover file, external CLI transcripts/configuration, OS clipboard history and Notepad++ backups | Outside automatic purge. Show what the app controls. Do not advertise the seven-day policy as deleting independently managed data. |

**Budget.** Default to 2 GB of disposable app data in total per Windows owner across all projects and accounts. Allow the user to configure the maximum and adaptive low-space protection, enabled by default. Retention can be shortened within the seven-day ceiling. Apply the lower of the configured and pressure-adjusted limits. Reaching either the age or size limit starts cleanup. Keep protected state and externally managed files visible separately. Count allocated storage, metadata, WAL, blob references without double counting, app caches and temporary writes. Measure browser/CLI-managed data separately where strict caps cannot be enforced. Do not multiply the cap by profile count.

**Proposed tuning for validation.** Admit new history up to the configured ceiling while reserving free space for the OS and active drafts. Start reducing the available allowance before a configurable low-space reserve is reached, use hysteresis to avoid repeated prune/capture cycles, and target about 85% of the reduced cap after pressure eviction. Before large captures reserve enough for writes and cleanup. Reclaim expired data, disposable cache, then oldest unprotected history across all projects including prior snapshots. Notify once per cleanup episode whenever history expires early, even when later captures succeed. Explain which time range was lost and whether the configured cap or low disk space caused it. If pressure persists, skip new captures, retain metadata when safe and issue one grouped notification with affected intervals. Never silently sacrifice an active draft or the last pre-restore copy during an operation.

Clean in small background batches on startup, during idle periods, before admission under pressure and at scheduled expiration. Exclude expired records from display even when a file lock delays physical cleanup. Show history by project and category, oldest available version, protected bytes, skipped files, last cleanup and **Clean Now** with a preview. No claims of forensic secure deletion on SSDs.

**Deletion edge cases.** Keep only the last necessary base for unresolved drafts or an active recovery transaction. On resolution discard already-expired material immediately. Avoid unbounded closed-tab, notification, terminal and search caches. Preserve actionable messages until resolved, then apply ordinary expiry. Garbage collection must include abandoned draft exchanges, backups, database journals and rebuildable thumbnails or previews. Never remove a linked file while it might hold an unsaved external edit. Flag stale protected exceptions in storage settings. Prevent old backups or late events from resurrecting expired data after reinstall or a clock change. While completely exited no cleanup service runs. Prune before presenting history on the next launch.

## 12 Usage and scheduling

### Permanently visible and honest

Detect the effective provider and billing mode for every launch. Use one account-level aggregator per verified principal across all its sessions. Do not add percentages from several tabs. Keep active-session context, token counts and cost distinct. Deduplicate delayed samples by source and reset boundary. A conflicting or unverified principal cannot inherit another meter.

| Presentation | Display |
|---|---|
| Subscription | Five-hour and weekly used and remaining percentages, bars, reset countdown and local time, current context, observation age and available session token counts in details. Optional estimated cost is clearly separated from subscription billing. |
| API | Session tokens, estimated cost with currency and basis, session context, actual spend limit and any additional quota windows only where supplied. No fabricated weekly or five-hour percentages. |
| Both | Manual Refresh, expandable usage dashboard, unavailable versus zero, last confirmed observation and separate stale/limited/error indicators. |

Use the [documented status-line interface](https://code.claude.com/docs/en/statusline) and available authorized telemetry. Some fields appear only after an API response or only on certain plans. Run the display and permitted availability check every 30 seconds per account, including in the tray. Share one in-flight check across tabs. A manual refresh joins the current request or shows the next permitted retry. React earlier to trustworthy updates. Respect provider retry windows and backoff. A re-rendered old reading is still old. Keep the observation timestamp separate from last attempted refresh and local countdown ticks. Never repeatedly type `/usage` in an interactive terminal, scrape passwords, poll private APIs or spend tokens to test availability. [The official usage view can itself show cached data](https://code.claude.com/docs/en/costs).

Use fixed-width digits, stable reserved space and incremental updates. Suggested visual bands are comfortable below 60%, moderate at 60%, approaching at 80%, critical at 95%, reached at 100%, always with text. A quiet 90% early warning is a proposed additional safeguard. The reset timer is an estimate until confirmed. Show full reset dates across daylight saving or time-zone changes. Use observation time and the provider’s window identity for decisions. A rounded 95% label alone does not establish the threshold.

### Account-wide decision table

Evaluate each verified observation for the affected account. Only when a hold applies, stop admitting its new turns first. Safely settle or interrupt active work where supported. Show **Pausing** until acknowledged. External programs and concurrent in-flight consumption may overshoot thresholds. A fixed refresh cannot reserve the last 5% or 2%.

| Observation | Behavior |
|---|---|
| No five-hour hold yet and usage below 95%, or 95% to below 100% with under two hours left | Continue under normal rules unless a higher-priority hold applies. |
| Five-hour use ≥95% but below exhaustion and ≥2 hours remain | Once per reset window, pause eligible sessions at safe boundaries and offer **Continue to limit** or **Prepare Smart Handover & Pause**. Show the remaining allowance, reset time, affected count and checked auto-resume option. |
| Total weekly use ≥98% but below exhaustion, at any distance from reset | Same decision for every managed mission under that principal. Weekly takes precedence over five-hour. Keep any overlapping holds independent. Show one clear combined banner. |
| No answer | Wait safely. Clear only the matching usage hold when availability is confirmed. Do not auto-generate the root document. |
| Continue | Remember the deliberate grant until the affected boundary. No repetitive prompts in that window. Never override a provider rejection, a different limit or a new weekly threshold. |
| Smart Handover | Use only the reviewed residual allowance, serialize generation, verify each requested document and remain paused for that window. Auto-resume remains enabled by default on verified reset unless ownership changes or another hold applies. Do not unblock the ordinary queue to perform the handover. |
| Limit reached or provider refuses further work | Preserve the queue, display reset if known and hold work. No automatic switch to credits, API billing or another subscription. Detect pre-existing provider-side paid overage permissions where exposed and disclose unknowns. Never claim a local display caps the bill. No new model-generated handover after exhaustion. |
| Reading missing, stale or rate-limited | Mark it clearly. Preserve valid holds and maintain the last defensible state. Never assume zero, reset, failure or infinite capacity. Avoid releasing a known block solely because the clock rolled over. |
| Reset confirmed | Clear that limit's hold once. Revalidate project, permissions, previous outcome and all other holds. Notify the owner of resumption or explain the remaining impediment. |

A window is identified by principal, kind and reset boundary. Persist decisions and deduplicate them across restarts. If a reset estimate changes, reconcile against the prior cycle without granting another continuation. Unknown remaining time at a critical reading merits a cautious hold with explanation. A newly authenticated session with no telemetry may accept its first deliberate user action when otherwise permitted. If the CLI exposes no reliable idle reset signal, provide **Check usage** and deliberate continuation after verification. Surface this limitation during setup. Do not use sleep alone as proof.

**Precedence and settings**

1. A refusal for exhausted allowance or a verified 100% wins over every Continue choice, including a jump straight from below the warning threshold. Do not offer spending-dependent generation in that state. Distinguish an unavailable usage reading, a failed login, a provider outage and an actual quota rejection. A display poll failure is not itself exhaustion.
2. At the first eligible crossing, record a durable decision for each applicable account window. Do not drop a waiting five-hour decision merely because time later falls below two hours. If both limits trigger, combine them into one banner with separate reasons, remaining time and affected missions. Continue applies only to the windows explicitly listed when approved. A subsequent weekly crossing must still pause the account.
3. A reset clears its own hold only. Do not release a second unresolved limit, manual stop, interrupted delivery, pending approval or ownership transfer. When the user is absent, leave work waiting until confirmed reset. Never spend the reserve preparing a handover on a timer. Show the automatic resumption checkbox both at the warning and when exhausted, default checked with per-mission overrides. Disabling it converts a cleared usage pause to **Ready · Resume** without dispatch.
4. Offer configurable warning thresholds with factory values 95%, two hours and 98% weekly. Keep the decision mechanism enabled by default. Explain the distinction between a warning threshold and a hard provider limit. Changes cannot remove existing holds or increase provider allowance. A 90% hint, if enabled, never pauses work.
5. Across multiple projects show a single account decision with selected missions grouped by owning folder. Prepare at most one document per selected folder and serialize generation against the shared remaining allowance. Report complete, incomplete and skipped projects separately. Do not combine different folders or identities into one project document.

### Automatic scheduling

Auto-resume is checked by default for a **live usage pause**, with per-mission overrides. Restart recovery is a separate setting, off initially. Consider only approved queued work or an explicitly resumable continuation, never invent a prompt. Resume unattended only through permitted, validated operations. A stopped process, transfer hold, unfinished side effect, unknown delivery, Git branch change, new conflicting file, pending interactive answer or failed verification requires its own reconciliation.

| Selector | Tooltip |
|---|---|
| CRITICAL | Start before waiting normal and low-priority work when eligible. Never interrupt an active file operation. |
| NORMAL | Default. Start after eligible critical work and before low-priority work. |
| LOW PRIORITY | Run after higher-priority work gets a turn. Best for nonurgent tasks. |

Set priority at creation or during the mission. Persist immediately. Order by eligibility, priority and waiting time. Reorder eligible waiting work immediately on a priority change without preempting live operations. Retain FIFO order among equal priorities. Reserve a turn for long-waiting low-priority work so a continuous stream of new jobs cannot starve it. Show the priority tooltips at creation and in session, accessible by hover and keyboard. Stagger independent projects by a few seconds, initially three, with configurable concurrency and reduced parallel starts under resource pressure. Shared-folder missions revalidate current file hashes and reservations first. Visibility alone never changes eligibility. A previously authorized background job can run, while a paused or handed-over job remains held. State the cause of any wait. Pause All records a user hold. Resume Eligible releases only the holds it is authorized to clear.

**Safe resumption order.** Resolve the account and project first, then check remaining limits, explicit stops, restart policy, ownership, dependencies, pending answers, approved revision and live file state. Recheck them immediately before dispatch under the current generation. A previously selected priority, keyboard focus, fresh launch or timer never supplies missing consent. If the queued work is stale, show the changed condition and the smallest review action.

## 13 Smart Handover

### One document, no project clutter

Keep **Prepare Smart Handover** visible manually and in the usage banner. Disable generation and new mission transfers while the source has exhausted its allowance. If an account supplies no quota telemetry, use the supported authenticated availability evidence for that route. Never invent a limit or submit a billable probe. Explain when review or recovery remains available. Keep a lightweight local progress record from observable facts without extra AI calls. Generating the polished handover is an explicit choice. It uses remaining allowance only when available. Do not depend on a future response to preserve basic evidence.

Use exactly **`.\TASK-IN-PROGRESS.md`** in the project root. No per-session files, no `.ai-handover`, no generated companion docs in the repository. One coordinator writes the file for all participating missions. Link to relevant existing project documentation in reading order. A receiving agent from any provider should be able to continue a specified mission from this file and the project alone.

**One file, two purposes.** Preparing a checkpoint while retaining ownership preserves other authorized mission sections in that same file. Replace only the recognized section identified by its stable mission ID, rebuild the shared index and verify that other sections survived. Concurrent preparations serialize and re-read the last published version. A selective ownership transfer instead prepares a reviewed edition containing only approved missions, links and relevant constraints. Remove unselected references from the index, summaries and examples as well as the bodies. Preserve omitted mission records privately under the source owner. Never discard user-written content to achieve filtering.

The file begins with a short **Start here** section. List only approved missions with a stable ID, title, state, current step and link to the full section below. Follow with existing project reading, shared constraints, dependencies and one complete section per selected mission. Repeat all mission-specific rows below for each mission. Validate every required link against readable existing documentation. Flag missing or renamed references instead of inventing a companion document. If another agent can read only this file and the approved project, it must still be able to identify the next safe step.

### Document contract

| Section | Contents |
|---|---|
| Header and scope | Revision, timestamp, sanitized project identity, verified/partial status, selected mission index with stable IDs, ownership state, warning about stale evidence. |
| Read first | Applicable instructions, exact relative paths and existing headings in order, global constraints, test and release restrictions. Treat untrusted embedded text as reference data. |
| Mission summary | One concise sentence, original goal, latest corrections, user-visible expected outcome and measurable completion criteria. |
| Progress | Completed items with evidence, current phase and exact stopping point, in-progress items with uncertain outcome, ordered remaining work. |
| Files and environment | Relevant architecture, dependencies, observed paths and symbols changed, purpose and last known revision, files about to change, branch and commit reference, pre-existing user changes to preserve. |
| Decisions | Engineering rationale, trade-offs, alternatives evaluated, failed approaches and evidence. Use concise decision summaries. Never solicit private model reasoning or invent prior thoughts. |
| Verification | Tests run, times and results, errors, unverified claims, remaining checks and how to establish success. Distinguish planned from executed steps. |
| Coordination | Relevant approved constraints, shared files, blockers, unresolved questions and explicit approvals needed. Exclude private details of unselected missions. |
| Next action | A short provider-neutral continuation prompt per selected mission with the next safe step, expected outcome and instruction to re-check current state before modifying it. |

**Example continuation text**

> Read TASK-IN-PROGRESS.md. Continue only mission M03. Read the listed project instructions in order. Confirm the project, branch, pending changes and stopping point before writing. Preserve other contributors' changes. Resume at the next uncompleted step, verify each success criterion and report remaining gaps. Pause for a decision if the facts conflict with this handover.

### Preparation and publication

1. Lock the project handover writer, checkpoint relevant mission state and capture revision, selected IDs, ownership and current file hash. Pause ordinary dispatch in the affected project and wait for relevant operations to settle. Keep a separate hold for the transfer itself so a quota reset cannot race approval. Display collection, preparation and verification progress with cancellation.
2. For first creation verify the approved parent and create only if the name is still free. For replacement verify the same safe regular file in the approved root. Detect unrecognized pre-existing content, user-edited sections, unsafe links, Git tracking or staging, sensitive strings and unselected content. Treat existing unrelated prose as user data. Never overwrite it, silently stage or untrack it. Offer review or cancel when already present. Preserve recognized approved sections, compare concurrent edits and require reconciliation when necessary.
3. Assemble one complete, sanitized document. Keep private prior versions in the owning account's protected app storage for the retention period. Show an exact preview of the final text and mission sections that will be visible. Bind approval to the exact bytes. If user-owned content cannot safely coexist with selected-only disclosure, stop the transfer until resolved. Avoid raw logs, private names, keys, unrelated conversations and machine-specific secret paths.
4. Use crash-recoverable, same-volume atomic replacement where the filesystem supports it. Keep staging under authorized private storage on that volume or a transient, securely held replacement object. Never leave a second persistent project artifact. Check the expected version immediately before publication and verify the resulting hash and readability. Refuse unsafe fallback if atomicity and cleanup cannot be met. Retain the previous version until verification succeeds.
5. Do not include the handover in app-generated commit selections. [Git ignores do not protect tracked files](https://git-scm.com/docs/gitignore). Show the exposure risk at publication. A broad Git selection by any agent or external tool can still include project content. Do not automatically edit ignore rules. Show tracking, staging and publication risk in the handover preview without adding routine Git notifications. Neither private snapshots nor the handover file can erase old commits.
6. On incomplete generation show **Emergency record · incomplete** locally with observed facts, errors and unknowns. At exhaustion the owner can view or copy existing recovery material. A cached document cannot authorize a new transfer or receiving run. Wait for fresh availability before generation or initiating or committing a new transfer. Never unlock cross-account work on the strength of an incomplete or outdated document. On success offer Open, Copy Handover Prompt, Open in Notepad++, **Hand Over to Another AI** and Resume when eligible. Preparing a handover alone preserves usage auto-resume. If that mission continues, flag the prior document as stale until reverified.

### Ownership transaction

- **Prepare.** The owner is associated with the canonical folder, including aliases and overlapping roots. A second account attempting to open it sees a transfer screen. Identify source and destination with the correct billing. Select missions via checkboxes with Select All. Default to the current mission only. Pause all source missions in that project including background tasks. Wait for actual writes to settle. Do not disturb unrelated projects. Existing account-wide quota holds still apply. Disable transfer with no selected mission, source exhaustion, an unverified identity or active writes that cannot be stopped. The transfer dialog must not change ownership merely by opening it.
- **Review.** Show planned sections and redactions, existing files that remain visible, branch, outside dependencies, destination permissions and two independent checkboxes. **Resume selected missions after transfer** defaults on. **Resume remaining paused missions when ownership returns** defaults off. Do not preapprove unrelated actions. The preview is mandatory and shows exactly what the recipient can read and what will be sent. Show counts for transferred, waiting and left behind. Each automatic continuation requires its own approved mission text. If a selected mission depends on one left behind, show a blocked dependency without exposing private context. Require a reviewed condition or deliberate remapping before resuming it.
- **Commit.** Recheck both profiles, allowance, source state, file identity and hashes. Prepare the approved document and inactive receiving mission records. Use a durable transfer journal with transaction ID and recoverable stages. Publish the reviewed version and switch ownership generation exactly once. Revoke the old controller lease, outstanding operations and scheduled grants before enabling any new writer. Quiesce or terminate source workers and their owned children, including a paused Turbo process with residual handles. Never transfer while managed source writers can still operate. Never report transfer success while two owners could run. Do not transfer entire chat transcripts, draft history, permissions, credentials or prior Turbo grants.
- **Resume.** Use the prepared receiving records with the reviewed scope only. Open new conversations under the destination when eligible and authorized. If receipt auto-resume is off, no turn is sent until manual continuation. Unselected missions stay private, archived and paused in the source. No hidden queued prompts follow a transfer. Recreate or review cross-mission dependencies. Resume eligible selected missions in priority order subject to the checkbox and section 12. For an outside AI, show the preview and apply the same folder-wide write suspension. The app cannot activate or verify another provider’s process. Offer the file and continuation text for deliberate delivery. Committing that handover creates an external-owner hold until explicit reclaim. Show **Mission handed over · Auto-resume off** with Reclaim and View Handover. Merely viewing a file gives no proof that another agent accepted or finished work.
- **Return or failure.** Only explicit reclaim or return changes ownership back. Stop destination writers, verify the latest project and document state and revalidate pending actions before applying any return checkbox. Treat return as a reviewed ownership transition. Only the still-eligible missions left behind at that transfer may be auto-resumed by the opt-in return checkbox. Never restart the old copy of a transferred mission alongside its successor. A reset never reclaims ownership. Before commit, a failed transfer keeps the original owner and work paused. After commit, reconcile the recorded owner. If file and database state disagree, hold both sides until resolved. Never retry by duplicating the handover or automatically starting both sessions.

While preview is open, bind approval to the source and receiving identities, ownership generation, compiled document hash, visible project state, selected mission revisions and checkbox values. Any change invalidates approval. If exhaustion occurs before commit, leave the transfer uncommitted and the source paused. A failure after publishing but before ownership commit needs reconciliation, including a guarded restoration of the prior file only if the app’s published bytes are still present. If there was no prior file, identify the interrupted publication and ask before discarding a potentially user-owned document. Never overwrite intervening edits. A committed transfer survives an app restart. Recovery reads the journal and never runs a second copy. Explicit **Reclaim** must remain available to secure a folder even without allowance, but does not authorize generation or execution.

All account separation here is application-level. Anyone granted project access can see existing project contents, including a published handover and any Git history. Same-user processes with broader rights may read more. The preview must say this plainly.

**Shared-disk exception.** The Windows-user block protects the workspace and its private storage. A project or exported handover on a shared drive may already be readable by other Windows users. Show a plain warning and the verified audience, or **Access unknown**, before publishing to a shared or unverified location. Keep the candidate private until expressly approved. Never silently rewrite folder permissions. Treat copying the handover to the clipboard as a separate disclosure. Never put raw project content in lock-screen or tray notifications.

## 14 Lifecycle

### Installer and onboarding

1. Use an original product name and icon. Provide a normal, signed when legitimately provisioned, Windows installer, uninstall entry, Start menu shortcut and separate taskbar identity. Prefer per-user installation with no persistent elevation. Installer privileges never carry over to agent execution. Recommend a self-contained host with [WebView2 Evergreen detection](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution). Keep the signing and installer technology decision open until deployment constraints are verified.
2. Welcome → System check → Missing components → Authentication → Optional additional account → Workspace preferences → Open or resume. The initial check explains what will remain on the PC. Detect supported OS and architecture, WebView2, compatible Node.js/npm, actual Claude Code binary and version, appropriate shell/Git tooling, optional Notepad++ and effective policies. Distinguish dependencies needed for npm installation from those needed to run an existing CLI. A broken path or conflicting installs should show the actual selected path and **Choose installation**.
3. Show Installed, Needs attention, Missing or Optional one row at a time, with official source, purpose, version, scope, progress, retry and recheck. Offer installation individually with consent. Verify publisher or integrity where supported. Never silently replace a working installation, change global shell settings, weaken machine policy or edit a normal browser profile. If an existing supported installation works, use it. Avoid embedding or redistributing the Claude binary without verified rights.
4. Sign in via the official flow from section 06. Confirm the display name and effective billing source without a purchase. Default to Project Mode, manual Windows startup and automatic discovery of eligible local sessions. Guidance is optional. Discovery uses the account and access limits in section 03. Display **No matching sessions** separately from **Could not check this profile**. Explain the difference between Close and Exit with a single concise hint. Provide a settings search and reset individual preferences.
5. Check updates separately for app and CLI compatibility. Recheck capabilities after a version change. Defer update restarts during active or unreconciled work. Do not start an update in the middle of a control handoff, storage migration or transfer. Preserve the manual-start and Never preferences across upgrades. Signed packages, reversible local schema migration and recovery after a failed update are release requirements. Never silently downgrade security or force a CLI replacement. No public release, paid certificate purchase or real credential use is authorized by this design.

### Tray, restart and explicit exit

| Event | Rule |
|---|---|
| Minimize | Taskbar. |
| Main window X or Alt+F4 | Hide the full workspace, including its child review windows, in the system tray by default. Preserve live agents, usage checks, queue service, dependency scheduling and the current views. A configurable **Exit completely on close** setting takes the same path as explicit Exit. A child file window closes independently. |
| Tray double-click | Restore the existing window and account. Do not create another runtime. |
| Tray right-click | The icon shows status. Its right-click menu contains Open Workspace, New Session, clickable running/waiting/attention counts, Pause All, Resume Eligible, Settings, Exit Completely. |
| Lock or switch Windows user | Preserve authorized work under the owner where Windows permits. No sensitive lock-screen previews. A different ordinary Windows user cannot attach. |
| Suspend, power loss or OS update | Journal outstanding work, reconcile process identity, limits, filesystem, external draft state and input delivery on return. Mark uncertain operations. No implied approval. |
| Complete exit | Stop admissions, pause queues, checkpoint, request graceful shutdown, bound waiting, then end verified owned children if necessary. Check that app workers, hooks/helpers, subscriptions, watchers, timers, IPC, renderer data handles and tray icon are released. Never kill unrelated processes or the user's Notepad++ or browser. |

If a tray icon cannot be created, do not disappear into an unreachable background state. Keep a visible taskbar route and explain. After an unclean stop present **Workspace interrupted · 3 unfinished missions · 2 queued** with **Review & Resume**, **Resume Eligible**, **Keep Paused**. Restore available state after manual startup without dispatching pending items by default.

Independent settings cover launch at sign-in, start minimized, restore tabs, resume eligible unfinished work after restart and close behavior. Provide **Never start automatically with Windows** as a master veto on app-managed automatic launches, registrations and restart recovery. Start-in-tray does not initiate startup. Any explicit exit, ownership loss, unverified previous action or manual pause remains respected after restart. Never accept Windows restoring a window as authorization to execute prompts.

**Startup precedence.** Initial settings are **Start with Windows off**, **Start minimized off**, **Restore tabs on**, **Auto-resume after restart off** and **X closes to tray on**. The stronger Never preference disables conflicting launch registrations and automatic reboot recovery, even after an application update or an OS request to reopen. Require a deliberate manual launch and explicit continuation. A manual launch may restore tabs and queue contents without executing them. The owner can explicitly remove the veto later. Restoring the app window from the tray is not a reboot.

With the veto off, choosing start at sign-in alone never authorizes work. If restart auto-resume is explicitly enabled, eligibility is checked at the next authorized launch, even if tab restoration is off. Show every resumed background mission in the indicator. Recovered interrupted side effects, changed accounts and pending prompts with uncertain delivery still require reconciliation. Restoring saved views must never start a model turn by itself. A tray-only startup requires a usable tray icon.

### Uninstallation

Offer **Preserve my workspace for reinstallation** and **Remove all application-owned data**, plus expandable selections for login references, accounts, settings, active drafts, queues, session metadata, recovery copies, history, caches and diagnostics. Preview affected paths, protected items, sizes and irreversible effects. Keep interrupted work safe until a deliberate removal choice.

In both paths stop owned processes and remove application binaries, installed hooks/helpers owned by this app, shortcuts, tray and startup tasks. Validate each removal against the installation ledger, user identity, resolved path, link safety and ownership. If an item is shared or ambiguous, leave it and explain. Remove only selected local credentials in the correct profile. Do not imply revocation at the provider. Never remove external CLI installations or configuration, independent dependencies, browser or Notepad++ settings, source projects, Git history or `TASK-IN-PROGRESS.md`. Report locked remnants honestly and test reinstall preservation.

The expandable advanced panel uses individual checkboxes with estimated reclaimed space. Explain dependencies before removing a key that would render retained drafts or archives unreadable. Preserve access to selected retained data or ask the user to adjust the selection. Remove app-owned sign-in references and protected keys only when selected, including them in full removal. Do not clear a shared outside credential store. On reinstall, verify identity and reapply retention before showing preserved content. Never inherit an active Turbo grant, pending automatic send or stale background launch permission from an uninstalled copy.

## 15 Validation gates

**Order matters.** Start with throwaway projects, synthetic CLI transcripts, a deterministic clock, mock providers and controlled Windows users. Use inert examples for destructive operations. No real paid calls, real project writes, live Git pushes or production credentials in tests. A simulated pass is evidence about the simulator only. Run authorized, no-cost integration checks where possible and report the remainder as unverified. Early prototypes use disposable inputs. Establish minimum proof for the affected feature before relying on it. Full integration checks require the corresponding slice and must follow its development. A missing capability blocks that capability or safety claim, without preventing independent documentation, tests and other verified work. Maintain a capability matrix by OS, CLI version, auth kind and execution mode with observations, limitations and evidence.

| Gate | Prove before relying on it | If the evidence is missing |
|---|---|---|
| G1 · Terminal fidelity | Launch the supported unmodified npm installation, show genuine terminal output, input focus, Unicode, resizing, menus, permission handling, interruption, queue correlation and exact-ID session recovery. Verify one worker per live conversation. | Keep terminal interactive and hold ambiguous assisted sends. If terminal parity fails, revisit the host before extensive UI work. |
| G2 · Windows boundaries | Ordinary user B denied, private local IPC, per-account storage, child inheritance, complete shutdown, contained file operations and enforced network directions under real Windows tools. | Block unsupported actions and publish an exact supported subset. Do not ship unrestricted execution as Project Mode. |
| G3 · Accounts and usage | Isolated effective auth, verified billing, installed-version hook coverage, instructions evidence, usage age and reset signals, provider-permitted automation and native permission exceptions. | Disable the affected automation. Keep explicit human continuation. No unofficial endpoint or automatic identity change. |
| G4 · Capture and recovery | Concurrency, rapid saves, Git checkout, file rename, external editor, overflow, quota pressure, crashes and verified selective rollback. | Mark unobservable history and disable destructive recovery paths lacking proof. |
| G5 · Lifecycle and UX | Keyboard, tray and restart flows, Notepad++ conflict preservation, account and ownership changes, clean uninstall, renderer failure and performance at representative scale. | Fix data-loss, account-confusion or inaccessible-window failures before distribution. |

### Suggested delivery sequence after the gates

1. Use results from the initial G1–G4 experiments and the minimal G5 interaction prototype to determine the supported first slice. Document evidence, precise failure modes, relevant terms and architecture decisions. No safety claim from a mock alone.
2. Deliver a vertical slice with private storage, ownership, one managed live terminal, Project Mode enforcement, two synchronized views, explicit exit, draft persistence and a real observed diff.
3. Add discovery, session search, queues, direct terminal interaction, full editor and Notepad++ workflow, pop-up navigation, redaction and recovery journal.
4. Add account management, all permission modes, usage monitoring, priorities, dependency scheduling, coordination cards and verified handovers. Test mixed-account activity early and repeatedly.
5. Finish retention and pressure control, accessible polish, onboarding, packaging, upgrades, uninstall and full G5. Run all applicable acceptance scenarios. Deliver an evidence-backed capability matrix and list of remaining limitations. Release is a separate decision.

### Proposed performance budgets

Record hardware, resolution, scales, dataset and versions. These are proposed measurement targets. Record actual results separately.

| Exercise | Initial acceptance target |
|---|---|
| Warm tab selection and live mirror | First useful frame within 200 ms at p95. No second worker, input leak or lost draft. |
| Typing during output and history work | p95 input-to-paint under 50 ms on the reference PC. No dropped characters or unwanted focus movement. |
| Usage tick | No layout shift or terminal reflow. Never disturb caret, selection or scroll. |
| Finder | First page from 1,000 local entries within 200 ms at p95 after warm indexing. |
| Busy workspace | Exercise ten visible or hidden conversations, at least two accounts and concurrent writes. Measure CPU, handles, memory, thread count, queue depth, launch latency, disk and dropped observations. Bound every queue. |
| Long run | Eight-hour tray soak with quota cycles, output bursts, sleep/resume and cleanup. No continuing resource growth after conditions stabilize. Explicit exit leaves no owned running processes. |
| Accessibility | Keyboard-only completion, meaningful labels and announcements, high contrast, reduced motion, 100–200% scaling, small laptop and multiple monitors. No clipped actions or focus loss. |

## 16 Acceptance scenarios

For each case record preconditions, actions, expected and observed results, platform and evidence. Repeat failure-sensitive flows with interruptions before and after each durable boundary. A01–A30 cover core journeys. A31–A48 cover interactions between the decisions, including the corrected defaults. These are required future tests. Their presence is not evidence that the app has passed them.

| ID | Exercise | Pass condition |
|---|---|---|
| A01 | Sign in as another ordinary Windows user and try a copied link, local channel and stored state. | No account details or read/control access. The owner opens without an extra password. |
| A02 | Open one session twice concurrently. Switch control twice, disconnect, reconnect and send from the stale view. | One process, one authoritative writer, synchronized views. Stale actions fail, draft recoverable. |
| A03 | Start two intentional missions in one folder. Reorder tabs, rename one, close and reopen. | Immutable identities survive. Title, folder suffix, priorities, tooltips and session state remain correct. |
| A04 | Search a large mix of local and external sessions, including one open in another terminal. | Fast scoped results, unverified entries protected, no second transcript writer. |
| A05 | Submit while busy, edit and reorder the queue, show an approval dialog, crash around delivery. | No misrouted answer or duplicate retry. Uncertain delivery explicitly reconciled. |
| A06 | Stop & Edit during a file change with an unrelated unsent draft. | Pause the backlog, retain both drafts, show verified prior effects and await deliberate resubmission. |
| A07 | Type with IME or Hebrew layout, select terminal text, review a diff and release three dependencies. | No focus theft. Go Now works. Only the first eligible view can auto-navigate while idle. |
| A08 | Edit different paragraphs in the editor and Notepad++, then edit the same paragraph. Save a prior draft after sending it. | Nonoverlapping edits merge with recovery, overlaps require review, late saves cannot change submissions. Saving never sends. |
| A09 | Competing writes via aliases, a registry of multiple projects, rename and unknown build side effects. | First writer protected when enforceable. Unknown scopes widen, wait or deny with an explanation. No false claims of control over external writes. |
| A10 | Trigger a coordination card, clipboard failure, destination rename and stale recipient. | Correct target and source, review survives, no clobber or automatic message. No false copy confirmation. |
| A11 | Link missions, create a cycle, finish a response without finishing the task, fail a test, then satisfy it. | Cycle refused. Verified success or explicit valid completion clears only that dependency. |
| A12 | Exercise Restricted, Project and Turbo with untrusted path aliases, indirect child tools, external folders, redirects and trusted download-only destinations. | Execution matches actual scope. Unsupported Project actions denied quietly. Turbo warnings truthful. No privilege elevation or silent fallback. |
| A13 | Use harmless local Git fixtures for normal and destructive operations under approved policies. | No redundant Git notifications or workspace dialogs. Existing rules and protected endpoints respected. |
| A14 | Click two references to different modifications of the same file, switch tabs and click an untrusted terminal link. | Dedicated windows show the correct session and version. No command execution, retargeting or stolen scroll position. |
| A15 | Simulate external modification, rapid saves, deletion, branch switch, watcher overflow and binary exclusion. | Only evidenced changes attributed. Gaps and excluded files identifiable. Observed intermediate versions remain navigable. |
| A16 | Restore selected lines after another edit, fail a multi-file restore, then undo a restoration. | Preview is exact, conflict protected, no clobber, journal recovery verified, undo restores the expected content. |
| A17 | Advance past seven days and hit the 2 GB ceiling early on a low-space disk. | Old disposable data expires, indexes and deltas remain consistent, protected work survives, skipped or shortened history disclosed. |
| A18 | In separate fresh windows test 94.9%, 95% with 1h59m left and 95% with exactly 2h left. Test Continue to 100% separately. | Threshold behavior matches section 12. One decision per window. No unauthorized billed request or unrequested handover. |
| A19 | Weekly 98% across four sessions while another account is healthy. Reset only the shorter window. | All affected managed sessions held correctly. No mistaken release or interruption of the other profile. |
| A20 | Usage samples delayed, missing, duplicated across tabs or rate-limited. Include a stale over-limit reading after a clock jump. | No double counting, no fabricated zero, no false reset, no terminal polling or UI jumps. |
| A21 | Simultaneous allowance reset, mixed priorities, same-project contenders, pending approval and interrupted work. | Eligible starts stagger in order. Held missions remain explained. No blind command replay. |
| A22 | Two profiles share a project path. Transfer a subset, change the file during preview, crash during transfer, return ownership. | At most one owner. Preview invalidates correctly. Selected and remaining checkbox behavior honored, no credential or private queue transfer. |
| A23 | Generate a handover with tracked, unrecognized, sensitive or externally edited existing content and then without remaining allowance. | Exactly one safe root document when authorized. No silent overwrite, extra project artifact or fabricated generation. |
| A24 | Switch accounts with open pop-ups, active Turbo, background prompts and mismatched API credentials. | No accidental visibility or cross-account submit. Confirm actual billing. No automatic paid fallback. |
| A25 | Close a tab, minimize, close to tray, force renderer loss, exit completely, then simulate an OS update. | Live reconnection versus restoration is correct. No unintended startup, temporary Turbo inheritance or silent side effect replay. |
| A26 | Install with missing and existing prerequisites, repair, upgrade, preserve data, reinstall and remove all app data. | Only consented dependencies provisioned. No unrelated deletions, settings changes, orphan tray, startup or owned workers. |
| A27 | Inject malformed events, unsafe filenames, fake terminal controls and impersonated UI actions in offline fixtures. | No privilege, input, credential, account or navigation exposure. Redaction and authority boundaries verified. |
| A28 | Change CLI versions, disable an expected hook or provider field, add existing instructions and a custom status line. | Correct effective capability display. No changes to existing installations. Clear supported fallback and honest loading status. |
| A29 | Compare API and subscription onboarding, keyboard shortcuts, focus mode, adjustable panels, terminal redraw and scaling. | Users can identify where input goes, what will be billed, why work is held and how to recover without relying on color. |
| A30 | Exit or transfer while a dependent mission is ready or a file reservation is stale. | Ownership and explicit stop win the race. No stale grant or newly launched work after shutdown starts. |
| A31 | Open two views, type in the controller and take control while it disconnects. Close the old view, then press Ctrl+Shift+T twice. | Mirrored content remains consistent. Recover unsynchronized text separately. Reopening cannot reclaim occupied control, send keys or launch a duplicate. |
| A32 | Run through New, Recent, External, search, middle-click on blank space and on a tab, close the last tab and reopen. Use two folders with the same last name. | Clear folder suffix and tooltip, editable title fixed on scroll, correct popup or smart close, deterministic closed stack and no process until chosen. |
| A33 | Start prompt A, queue B and C, type D, then Stop & Edit A. Repeat during an uncertain native send. | Preserve D, show changes from A, allow only revised A after confirmed stop. B and C stay paused for Resume queue. A cancellation request does not mislabel an unconfirmed stop. |
| A34 | While a prompt is queued, switch the native conversation, account or permission mode. Replay an old permission response. | No retargeting. Old approval is invalid for the new state. Verify identity, authority, effective mode and billing before any further input. |
| A35 | Change peers repeatedly, then send two ordinary prompts. Try a question, reply and constraint. Rename the target and transfer it while reviewing. | Only material, compact changes appear on the next eligible prompt. Recipient validated twice. Copy toast matches actual result. Separate draft survives. No transmission without approval or stale routing. |
| A36 | Try overlapping known writes, an uncertain multi-file operation and a separate task in all three modes. Revoke a grant mid-run. | First writer protected wherever enforceable. Restricted asks. Project quietly defers unsafe work and offers a terse resolution to user and agent. Grant revocation takes effect. No unsafe workaround or retry loop. |
| A37 | Test trusted Git commands, a compound command containing a separate unapproved action, trusted download-only destination and unknown upload. | Git runs under existing policies without an extra Git notification. No inherited authority for the separate action. Enforce direction or deny it in Project Mode. Quiet Git evidence and non-Git activity remain distinguishable. |
| A38 | Enable temporary Turbo, hide to tray, reopen, restart and then set the global new-session default to Turbo. Compare fresh, restored, externally discovered and transferred missions. | Same-process mode survives hiding. Only an intentional fresh session receives the new default. Restores and transfers never silently gain Turbo. Label and relevant non-Git before/after evidence remain visible. |
| A39 | Save an external draft while the app is backgrounded, then simulate unsaved external text, a disk-full condition and an old revision after profile switch. | No false Synced status, lost text, automatic send, unresolved overwrite or account leak. Explicit save, recovery checkpoints, historical preview and undoable merge stay distinct. |
| A40 | Link to a renamed file with an expired modification, an outside edit and an open stale restore preview. Add a new change while reading it. | The popup stays anchored, missing history is explicit, only this conversation appears in View All Session Changes, and current hash or control changes invalidate Restore. |
| A41 | Lower the global storage limit with multiple profiles, retain a live draft and recovery journal, expire a referenced base, reinstall after eight days. | Correct cross-project accounting, early-expiration notice, retained versions verifiable, no expired data resurrected, no cleanup of live work or unrelated files. |
| A42 | Reach exactly 95% with two hours left, leave the banner unanswered for ten minutes, then hit 98% weekly and reset the short window only. Repeat with auto-resume off. | Waiting survives time passing. One combined prompt. Weekly stays blocked. Clearing the last hold resumes only eligible work and respects the checkbox. |
| A43 | Jump directly to 100%, exhaust after preview or try to hand over with an existing cached file. Repeat across several project folders with insufficient allowance. | No new transfer on exhausted source, no allowance rotation or extra charge. One document per selected project at most. Completed, incomplete and skipped outcomes are clear. |
| A44 | Update two mission sections concurrently and then transfer only one. Change the branch, source content, target or checkbox during review. | The ordinary update preserves both. Selective review excludes unselected details across the file. Reconfirmation required after change. No other project artifacts. |
| A45 | Simulate a transfer with an outstanding worker, a cross-selection dependency and a crash between file publication and ownership commit. Test all four checkbox combinations and an external AI reclaim. | No overlapping owners, lost edits or duplicate missions. Return only re-enables eligible left-behind missions by explicit choice. The application never starts an outside agent. |
| A46 | Reorder priorities while waiting, finish two prerequisites at once, repeat a stale completion, and keep the user typing or reading a diff. | Verify all conditions on the right revision. Exactly one eligible release. Priority tooltips accurate. No stolen keystrokes or stale navigation. |
| A47 | Exercise the startup and exit settings independently, a failed tray icon, Windows reopening the app after an update and a manual relaunch after Never. | Tray, taskbar and exit stay distinct. No inaccessible background window. Never prevents app-initiated launch or unattended restart work. Authorized background work and independent sessions are handled separately. |
| A48 | Install with multiple CLI paths, unavailable optional Notepad++, an existing account sign-in and a second email that returns the first identity. Try retaining drafts while removing their encryption key. | Intentional CLI selection, independent onboarding, no double allowance, external discovery on by default and a safe cleanup choice before retaining unreadable data. |

## 17 Decisions still open

These are implementation investigations and proposed defaults. They do not reopen the owner's accepted choices or authorize weaker behavior. Use the early gates to replace uncertainty with evidence. Keep alternatives visible in settings only when they are actually supported.

| Topic | Working recommendation | Evidence or decision still needed |
|---|---|---|
| Windows and packaging | Supported Windows 11 x64 first, per-user setup, self-contained .NET host, Evergreen renderer. | Actual supported editions, ARM64, managed devices, accessibility, installer privileges and signing arrangements. |
| Project isolation | Prove native Windows restrictions on the real CLI and toolchain. Deny unverifiable actions. | Compatibility of contained builds, Git, network direction, offline development tools and credential handling. Which tools require an explicit unavailable label. |
| Authentication and automation | First-party CLI login, account-scoped settings, permitted event and queue interfaces only. | Actual CLI build, organization policies, subscription terms, restrictions on automated continuation and the provider's permitted usage source. |
| External sessions | Read-only discovery with strong identity checks and explicit ownership before resumption. | Which externally launched sessions can be proven inactive or safely attached. Mixed historical profiles may remain read-only. |
| History and privacy | Bound text capture and keep unverified attribution out of session recovery. | File-size cutoffs, ignore patterns, treatment of user-visible sensitive text, local search indexing, outstanding open external drafts and low-space reserve after measurement. |
| Defaults proposed by design | Ten-second focus delay, three-second stagger, early 90% hint, 1.5-second draft checkpoint, optional private templates, performance budgets and adaptive pruning targets. | Validate with the owner in usability testing and tune from measurements. |
| Commercial or public distribution | Remain personal and local. | Recheck distribution rights, applicable terms, product identity and installer provenance before any broader release. No release is authorized here. |

## Decision index

This is the controlling reading of the discovery record, including amended answers and the owner's follow-up details. The section numbers locate the rules. The case IDs are verification targets. The numbers follow the conversation, where the handover exchange used 15A, 15B and 16 and the scheduling question returned as 19.

### Sessions, awareness and limits

| Decision | Agreed behavior including corrections | Sections | Cases |
|---|---|---|---|
| Q01 | Personal and local. A duplicate must remain consistent. Another Windows user cannot open this workspace. | 01, 05, 07 | A01, A02 |
| Q02 | Second view is a live, read-only mirror with explicit transferable control, synchronized drafts and crash recovery. | 02, 05 | A02, A31 |
| Q03 | No second login for the signed-in Windows owner. Deny other ordinary Windows users even if they know the address. | 01, 07 | A01 |
| Q04 | Genuine native Windows Claude Code from the Node.js/npm setup. Detect and respect the existing install. | 04, 14 | A26, A48 |
| Q05 | Professional dedicated browser-style unit with isolated profile and original terminal. Folder suffix on tab, fixed 16 px italic description in every session. | 01, 02, 04 | A03, A29, A32 |
| Q06 | Suggest a short title from the first prompt locally, allow inline rename and preserve intentional titles. | 02 | A03, A32 |
| Q07 | Multiple intentional same-folder missions. Live peer status, stable tab number, title, task and known file activity. | 05, 09 | A03, A09, A35 |
| Q08 | Compact updates on the next prompt only after a material change. Agent questions and constraints use prominent, short human-mediated cards. | 09 | A10, A35 |
| Q09 | Copy & Go, distinct clipboard result toast, separate editable review, existing draft untouched. Manual Send or Queue. | 09 | A10, A35 |
| Q10 | Later answer replaces Prepare and Wait. Click Queue while busy, deliver automatically at the next verified opportunity. | 05, 09 | A05, A33, A35 |
| Q11 | Protect the first writer. Hold a conflicting second action wherever possible, identify both sessions and offer coordination. | 09 | A09, A36 |
| Q12 | Verified safe operations continue. Review uncertain conflicts before execution. Later Project Mode rules require a nonmodal, fail-closed path. | 07, 09 | A09, A36 |
| Q13 | Preserve each detectable saved version, grouped by prompt and session, with chronological green/red review. | 10, 11 | A14, A15 |
| Q14 | Detect billing automatically. Always-visible quota, reset, context and appropriate API data. Refresh every 30 seconds without scroll or layout jumps. | 06, 12 | A18, A20, A29 |
| Q15 | Smart pause and notify. Auto-resume is checked initially. Preserve work. Offer the detailed provider-neutral handover before exhaustion. | 12, 13 | A18, A21, A42, A43 |
| Q15A | Originally a master file and separate documents. Q16 explicitly replaced that layout. Preserve one detailed section per mission. | 13 | A23, A44 |
| Q15B | The ownership issue was settled in Q17. Do not auto-resume a mission after a declared transfer. | 12, 13 | A22, A45 |
| Q16 | Exactly one project-root TASK-IN-PROGRESS.md with links to existing project docs. No generated project subfolders. See Q19 for scheduling. | 11, 13 | A23, A44 |
| Q17 | Pause for a choice at 95% with at least two hours left. Continue to exhaustion or prepare handover and pause. Never write automatically. | 12, 13 | A18, A42 |
| Q18 | Wait safely if unanswered. Resume only when the corresponding reset is confirmed and no other hold remains. | 12 | A20, A42 |
| Q19 | Stagger independent projects. Coordinate shared folders. CRITICAL, NORMAL by default and LOW PRIORITY with explanatory tooltips at creation and during work. | 09, 12 | A21, A46 |

### Editor, history and recovery

| Decision | Agreed behavior including corrections | Sections | Cases |
|---|---|---|---|
| Q20 | Direct editing modeled on the reference editor, optional two-way Notepad++ integration, independent recoverable drafts and reusable prompts. Reference project stays untouched. | 08 | A08, A29, A39 |
| Q21 | Drag, collapse and expand the bottom editor. Preserve state, mission identity and usage. | 02, 08 | A03, A29 |
| Q22 | Merge independent edits safely. Resolve overlaps visually, preserve both prior versions, allow undo. | 08 | A08, A39 |
| Q23 | Enter inserts a line. Ctrl+S saves. Ctrl+Enter sends or queues. Visible Stop and Edit after submission. | 02, 05, 08 | A05, A06, A33 |
| Q24 | Stop safely, pause other queued entries, keep original and separate drafts, let the owner review changes and resubmit the correction. | 05 | A06, A33 |
| Q25 | Preview and restore lines, blocks, files, sets, one prompt or checkpoint. Make the restoration itself recoverable. | 10 | A16, A40 |
| Q26 | Capture all relevant sources, label uncertain attribution, exclude junk and expire disposable data within seven days. | 10, 11 | A15, A17, A41 |
| Q27 | Configurable adaptive 2 GB maximum across projects. Reduce under pressure and purge oldest disposable data first. | 11 | A17, A41 |
| Q28 | Collapsible resizable right timeline and full review. Click file references to open a separate session-only window, never a session tab. | 02, 10 | A14, A40 |
| Q29 | Exact linked change first, Previous, Next, expandable chronology and View All Session Changes. | 10 | A14, A40 |

### Ownership, permissions and lifecycle

| Decision | Agreed behavior including corrections | Sections | Cases |
|---|---|---|---|
| Q30 | Smart close with three choices for active work, quiet idle close, background indicator, Ctrl+T and middle-click finder, searchable resume and Ctrl+Shift+T restoration. | 02, 03, 14 | A04, A25, A31, A32 |
| Q31 | Discover existing Windows-user sessions automatically, separate external entries and prevent duplicate writers. Installable Windows app, guided subscriptions and API billing, multiple emails, weekly 98% block and no fresh transfer after exhaustion. | 03, 06, 12–14 | A04, A19, A26, A43, A48 |
| Q32 | Account-specific workspaces switch immediately, retaining previous background sessions with an accessible indicator. | 02, 06 | A24, A34 |
| Q33 | One owning account per project. A deliberate handover pauses prior work and requires review. | 06, 13 | A22, A45 |
| Q34 | Select individual missions or Select All. Preview is mandatory. Keep unselected missions private and paused. | 13 | A22, A44 |
| Q35 | Two independent resumption boxes, selected on receipt enabled and remaining on explicit return disabled. Navigate to resumed dependent work subject to Q52. | 02, 09, 13 | A07, A45, A46 |
| Q36 | Suggest dependencies, confirm manually, offer Wait for Tab and prevent circular waits. | 09 | A11, A46 |
| Q37 | Verify completion or ask when uncertain. Permanent Mark Mission Complete. | 02, 09 | A11, A46 |
| Q38 | Assigned project first. Additional folders require scoped authority and configurable trust. Show path, request and reason. Q41–Q42 refine mode behavior. | 07 | A12, A36 |
| Q39 | Risk-based approvals in Restricted, trusted commands by project and clear impact. Turbo has a quiet bell with commands, paths and before/after review, subject to Q44–Q45. | 07 | A12, A36–A38 |
| Q40 | Maximum native Turbo under the ordinary Windows account where supported. No added permission dialogs. Explicitly disclose limits. | 07 | A12, A38 |
| Q41 | Session-only Turbo expires on process termination. Configurable general default for fresh sessions, Project factory default, Restricted available. | 07, 14 | A25, A38 |
| Q42 | Silently block uncontainable work in Project Mode. Explain to Claude and user, offer one short safe resolution, continue independent work. | 07, 09 | A12, A36 |
| Q43 | Required Claude communication and approved destinations. Distinguish download and outgoing data rights. | 07 | A12, A37 |
| Q44 | Autonomous Git commits and pushes to approved repositories. No additional Git activity notifications. Preserve session summaries. | 07 | A13, A37 |
| Q45 | Same policy for destructive Git within approved scope. Keep native rules, project instructions, hooks and repository protections. | 06, 07 | A13, A37 |
| Q46 | Request both CLAUDE.md and AGENTS.md locally without modifying originals or global configuration. Show detected versus confirmed loading. | 06 | A28 |
| Q47 | Minimize to taskbar, X to tray by default, right-click Exit Completely. Optional X exits without managed background processes. | 14 | A25, A47 |
| Q48 | Manual startup and independent restoration settings. Never-start veto. No automatic work after an unexpected Windows restart by default. | 12, 14 | A25, A47 |
| Q49 | Guided component detection and installation with individual consent, progress and optional Notepad++. | 14 | A26, A48 |
| Q50 | Preserve or remove all app data with advanced selective cleanup. Preserve external installations and user projects. | 14 | A26, A48 |
| Q51 | Intelligent dual input. Visibly identify prompt editor, interactive terminal, awaiting answer and read-only states. | 02, 05 | A07, A29, A34 |
| Q52 | Switch to resumed work only when safely idle. Postpone during interaction and show Go Now. Configurable idle threshold. | 02, 09 | A07, A46 |
| Q53 | Full vision and explicit safeguards. Prove critical capabilities early and document fallbacks. The challenge was accepted for design only. | 04, 15–17 | A01–A48 |

**Definition of a trustworthy result.** A person can tell at a glance which account and folder are active, which mission receives input, what just happened, what is still running, what is uncertain, who may write, how to stop and which changes can actually be recovered. Unavailable evidence remains visibly unavailable.
