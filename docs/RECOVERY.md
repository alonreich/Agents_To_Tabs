# Recovery runbook

**Data location:** `%LOCALAPPDATA%\AgentsToTabs` (`data\agentstotabs.db` SQLite WAL, `blobs\`, `keys\`, `profiles\<account>\claude` isolated Claude profiles, `diagnostics\app.log`). Override with `AGENTSTOTABS_DATA`.

| Situation | What the app does | What you do |
|---|---|---|
| App or PC crashed | On next start nothing is sent automatically. In-flight sends become **delivery unknown**; running turns become **interrupted**; queues get a restart hold. A banner summarizes. | Review, then *Resume interrupted* (clears only restart holds; sessions you paused stay paused) or *Keep paused*. *Resume all* (tray) also lifts your own pauses. Resolve each *delivery unknown* item: *It was sent*, *Send again* or *Discard*. |
| Database integrity check fails | Opens in read-only recovery mode so nothing is overwritten. Automatic backups (5 kept) are in `data\backups`. | Close the app, copy `data\` aside, replace `agentstotabs.db` with the newest backup, restart. |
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
| Stop & Edit left the queue paused | The tab shows the stopped request and how many prompts wait. | Send the correction (it goes first), then **Resume remaining queue**; or **Cancel correction** to keep its text as a recovered draft. |
| A different prompt reached Claude while a send was pending | The pending message becomes **delivery unknown** and the queue is held. | Check the terminal and choose *It was sent* or *Send again*. |
| Storage limit reached | New file versions are not saved (gaps in history); drafts, queues and sign-ins are kept. | Settings › History: *Clean up now* or raise the budget. |
| Notepad++ exchange file deleted | The draft keeps its text and shows *detached*. | Open in Notepad++ again. |
| Claude Code not ready at setup | *Start working* stays locked and says whether Claude Code is missing, too old or not verified. | Install or choose Claude Code, then **Retry**. |
| Remove the app completely | Uninstall keeps data. | Delete `%LOCALAPPDATA%\AgentsToTabs` manually after uninstall if you want it gone (removes encrypted drafts, history, isolated profiles). |
