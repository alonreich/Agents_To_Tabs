# Recovery runbook

**Data location:** `%LOCALAPPDATA%\AgentsToTabs` (`data\agentstotabs.db` SQLite WAL, `blobs\`, `keys\`, `profiles\<account>\claude` isolated Claude profiles, `diagnostics\app.log`). Override with `AGENTSTOTABS_DATA`.

| Situation | What the app does | What you do |
|---|---|---|
| Windows restarted, updated, lost power, or the app crashed | With *Pick up after Windows restarts* on (default) the app opens by itself at sign-in, reopens the tabs and continues each session that was working with a short "continue" message; waiting messages are sent as usual. A notice says so. Messages whose delivery is unknown still wait for you. | Nothing, unless a *delivery unknown* item needs a decision. |
| You exited the app yourself (or pick-up is off) | Stays closed after a reboot unless Start with Windows is on. On next start nothing is sent automatically. In-flight sends become **delivery unknown**; running turns become **interrupted**; queues get a restart hold. A banner summarizes. | Review, then *Resume interrupted* (clears only restart holds; sessions you paused stay paused) or *Keep paused*. *Resume all* (tray) also lifts your own pauses. Resolve each *delivery unknown* item: *It was sent*, *Send again* or *Discard*. |
| Database integrity check fails | Opens in read-only recovery mode so nothing is overwritten. Automatic backups (5 kept) are in `data\backups`. | Close the app, copy `data\` aside, replace `agentstotabs.db` with the newest backup, restart. |
| PC went to sleep mid-session | Claude Code resumes with the PC. Sends in progress are not marked unknown just because of the sleep, the tab keeps control, and a turn that failed because the connection dropped continues by itself (up to 3 times an hour). | Nothing. |
| Hook unreachable (app closed while Claude runs elsewhere) | In Project/Restricted mode tool use is denied (fail-closed). | Start Agents To Tabs again. |
| Handover publish failed | Ownership unchanged; staging file removed; previous file backed up under `handover-backups`. | Prepare again. |
| Transfer interrupted after publication | Both sides held for review; a *Transfer interrupted* notice offers Reclaim. | Reclaim or re-run the transfer. |
| Restore went wrong | Every restore stores a recovery copy first and is itself a recorded change. | Open the restore entry in Changes and undo it. |
| Notepad++ and editor both changed a draft | Non-overlapping edits merge; overlaps open a *Two versions* dialog. Nothing is sent. | Combine and keep. |
| Process won't stop | Stop escalates: Esc → Ctrl+C ×2 → close pseudoconsole → terminate the job (the worker and all its children, never by name). | *More… › Stop Claude process*. |
| Data folder cannot be made private | Startup stops before anything is saved and explains why. | Choose another folder that only your Windows account can use, or exit. The choice is kept in `%LOCALAPPDATA%\AgentsToTabs.location`. |
| App already open in another Windows session of your account | The second copy refuses the same data folder (`instance.lock`). | Close it in the other session first. |
| Stop not confirmed by Claude | After 6 seconds the tab says **Still stopping**; nothing more is sent. | **Wait**, or if the terminal shows Claude idle with an empty prompt choose **Claude has stopped**. **Force stop** ends only this tab's Claude Code process; changes already made stay reviewable and the conversation can be resumed. |
| Prompt pasted but not sent | Claude asked a question or the session changed between paste and Enter; Enter was not pressed. The item shows "delivery unknown". | Look at the terminal input line, then choose **It was sent**, **Send again** or **Discard**. |
| Queued work did not start | The app retries twice (after 2 and 4 minutes), then pauses the tab with a notice. | Fix the cause in the notice, then choose **Retry**. |
| "Claude Code is running in another window" | The app cannot prove the conversation is closed elsewhere. | Close it there and choose **Recheck**, or **I closed it**. A new write to the conversation cancels that confirmation. |
| Complete asks "Complete while work remains?" | The tab is busy or still has queued prompts; completing it releases waiting tabs. | **Keep it open**, or **Complete anyway** after checking the result. |
| A received tab "waits for work that stayed with the previous owner" | Its blocker was not transferred. | Remove that wait when it is no longer needed. |
| Stop & Edit left the queue paused | The tab shows the stopped request and how many prompts wait. | Send the correction (it goes first), then **Resume remaining queue**; or **Cancel correction** to keep its text as a recovered draft. |
| A different prompt reached Claude while a send was pending | The pending message becomes **delivery unknown** and the queue is held. | Check the terminal and choose *It was sent* or *Send again*. |
| "Provider refused requests · paused" | The provider refused this account for spend limit, billing or sign-in. Work for every project of the account waits; nothing is lost. | Fix it at the provider (raise the limit, pay, or sign in again in Settings › Accounts › Sign in…), then press **Recheck**. |
| "Provider asked to wait" | Rate limit or network problem. | Nothing. Work resumes at the time shown; repeated refusals wait longer each time. |
| "Signed-in identity changed" | A profile is now signed in as someone else; its sessions are paused so nothing is billed to the wrong account. | Sign back in as before (resumes by itself), or confirm the new sign-in in Settings › Accounts. |
| Remove account is greyed out | The account still runs sessions, has prompts with unknown delivery, owns projects, or is in a transfer. | Follow the list in the dialog: stop, resolve, **Release** or **Transfer…** each project, then remove. |
| Handover says "Edited by hand: choose which version to keep" | TASK-IN-PROGRESS.md was changed inside a section in a way the app cannot merge, or no saved copy of the last version exists. | Pick **Keep mine** or **Use the new version** for each section, check the preview, then save. Cancel leaves the file untouched. |
| Handover says "damaged section markers" | A marker line was copied, deleted or edited. | Fix or remove the named marker line in TASK-IN-PROGRESS.md, then prepare again. |
| "Review the updated handover" | Something changed after the preview (a session, files, branch, the receiver's sign-in) or the preview is older than 15 minutes. Nothing was written. | Look at the new preview and approve again. |
| "Transfer did not happen" after a restart | The app closed before the handover file was saved. | Nothing to fix. Prepare the transfer again if you still want it. |
| "Transfer interrupted" after a restart | The handover file was saved (or changed by someone else) but ownership did not change. Sessions are held for review. | Check TASK-IN-PROGRESS.md (a backup of the old version is in the app's private storage), clear the review hold to keep working, or prepare the transfer again. |
| Copy & Go says the recipient is archived or moved | The note could not be delivered. It stays on the card with your edits. | Copy it, send it to another tab, or dismiss it. |
| "Restore was interrupted" | The app closed in the middle of a multi-file undo. Sessions in that project wait. | Choose **Finish restore** or **Undo the partial restore**. Files someone else changed in between are left as they are and named. |
| History shows "not recorded" | Changes in that period could not be saved (storage limit or watcher overflow). | Nothing to fix; raise the budget in Settings › Storage if it happens often. |
| Editor says "Not saved · your text is still here" | The app could not store the draft. | Press **Retry**. Do not close the tab until it says Saved or Autosaved. |
| "Two versions of this draft" | The draft changed here and in Notepad++ on the same lines. | Choose per part or keep one version. Both originals stay in the draft's History. Text with <<<<<<< markers cannot be sent. |
| Storage limit reached | New file versions are not saved (gaps in history); drafts, queues and sign-ins are kept. | Settings › Storage: *Clean up now* or raise the budget. |
| Notepad++ exchange file deleted | The draft keeps its text and shows *detached*. | Open in Notepad++ again. |
| Claude Code not ready at setup | *Start working* stays locked and says whether Claude Code is missing, too old or not verified. | Install or choose Claude Code, then **Retry**. |
| Remove the app completely | Uninstall keeps data. | Delete `%LOCALAPPDATA%\AgentsToTabs` manually after uninstall if you want it gone (removes encrypted drafts, history, isolated profiles). |
