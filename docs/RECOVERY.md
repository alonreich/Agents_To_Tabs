# Recovery runbook

Find the [active data root](05-storage-and-security.md) before recovery. It contains `data\agentstotabs.db` (SQLite WAL), `blobs`, `keys`, isolated `profiles\<account>\claude` and `diagnostics\app.log`.

| Situation | What the app does | What you do |
|---|---|---|
| Windows stopped or the app crashed | Default pickup reopens tabs and continues eligible work once launched. Never start automatically blocks sign-in launch. | Open manually if needed. Check [pickup rules](02-coordinator.md#restart-recovery) and review unknown sends. |
| User exit or pickup disabled | Waiting work pauses by default. Automatic queue resume skips this pause without recreating turns. | Review interrupted work and choose **Resume interrupted**. Other holds remain. |
| Database check fails | Read-only recovery protects the original. Up to five backups may exist under `data/backups`. | Follow [Database recovery](#database-recovery). |
| PC went to sleep mid-session | Claude Code resumes with the PC. Sends in progress are not marked unknown just because of the sleep, the tab keeps control, and a turn that failed because the connection dropped continues by itself (up to 3 times an hour). | Nothing. |
| Hook cannot reach the host | With a configured pipe and `AGENTSTOTABS_FAILCLOSED=1`, unreachable PreToolUse denies the tool (exit 2). Without pipe configuration the hook exits 0 silently. | Restart the app and launch the session through it. Check the [hook environment](03-terminal-and-launch.md) before relying on protection. |
| Handover publish failed | Ownership unchanged; staging file removed; previous file backed up under `handover-backups`. | Prepare again. |
| Restore went wrong | Every restore stores a recovery copy first and is itself a recorded change. | Open the restore entry in Changes and undo it. |
| Notepad++ and editor both changed a draft | Non-overlapping edits merge; overlaps open a *Two versions* dialog. Nothing is sent. | Combine and keep. |
| Process will not stop | The worker interrupts, closes stdin, waits and if necessary terminates the owned job including children. | Choose **More… › Advanced › Stop Claude process**. Existing changes remain. |
| Data folder cannot be made private | Startup stops before anything is saved and explains why. | Choose another folder that only your Windows account can use, or exit. The choice is kept in `%LOCALAPPDATA%\AgentsToTabs.location`. |
| App already open in another Windows session of your account | The second copy refuses the same data folder (`instance.lock`). | Close it in the other session first. |
| Stop not confirmed by Claude | After 6 seconds the tab says **Still stopping**; nothing more is sent. | **Wait**, or if the conversation shows Claude is idle choose **Claude has stopped**. **Force stop** ends only this tab's Claude Code process; changes already made stay reviewable and the conversation can be resumed. |
| Delivery unknown, including a different prompt during dispatch | The queue waits without resending. | Check the conversation and any resulting work. **It was sent** records an unknown result. **Send again** risks duplication. **Discard** drops the item. |
| Queued work did not start | The app retries twice (after 2 and 4 minutes), then pauses the tab with a notice. | Fix the cause in the notice, then choose **Retry**. |
| "Claude Code is running in another window" | The app cannot prove the conversation is closed elsewhere. | Close it there and choose **Recheck**, or **I closed it**. A new write to the conversation cancels that confirmation. |
| Complete asks "Complete while work remains?" | The tab is busy or still has queued prompts; completing it releases waiting tabs. | **Keep it open**, or **Complete anyway** after checking the result. |
| A received tab "waits for work that stayed with the previous owner" | Its blocker was not transferred. | Remove that wait when it is no longer needed. |
| Stop & Edit left the queue paused | The tab shows the stopped request and how many prompts wait. | Send the correction (it goes first), then **Resume remaining queue**; or **Cancel correction** to keep its text as a recovered draft. |
| Empty or old subscription meters | Saved readings expire independently. | In [Settings › Accounts](UI-SETTINGS.md#accounts), choose **Refresh usage** for that account. No message is needed. |
| Usage unavailable | A failed reading alone does not establish that the login expired. | Choose **Retry** and check the result for that account. |
| Signed out or sign-in rejected | The banner identifies the affected profile, including background accounts. | Choose **Sign in again** for that profile. For ExistingLogin, confirm the installed CLI sign-in and choose **Check sign-in** afterwards. For an isolated subscription, follow the [in-app sign-in steps](UI-SETTINGS.md#accounts). Successful verification clears the authentication block without **Recheck**. |
| Provider refused · paused (spend cap or billing) | Work across the affected account waits. | Resolve the issue with the provider. Select that account and choose **Recheck**. A new refusal pauses work again. |
| API key rejected | Replacing a key alone leaves the provider hold in place. | In [Settings › Accounts](UI-SETTINGS.md#accounts), choose **Replace key**. New sessions use the new key. Running sessions keep the old one until stopped. Select the affected account and choose **Recheck**. |
| "Provider asked to wait" | Rate limit or network problem. | Nothing. Work resumes at the time shown; repeated refusals wait longer each time. |
| "Signed-in identity changed" | A profile is now signed in as someone else; its sessions are paused so nothing is billed to the wrong account. | Sign back in as before (resumes by itself), or confirm the new sign-in in Settings › Accounts. |
| Remove account is greyed out | The account still runs sessions, has prompts with unknown delivery, owns projects, or is in a transfer. | Resolve running work and unknown sends first. [Release](07-usage-scheduling.md#account-removal) clears ownership and grants, archives sessions and cancels queued prompts. Review the impact or [transfer work](08-handover-ownership.md#transfer-preparetransfer--committransfer) before removing the account. |
| Handover says "Edited by hand: choose which version to keep" | TASK-IN-PROGRESS.md was changed inside a section in a way the app cannot merge, or no saved copy of the last version exists. | Pick **Keep mine** or **Use the new version** for each section, check the preview, then save. Cancel leaves the file untouched. |
| Handover says "damaged section markers" | A marker line was copied, deleted or edited. | Fix or remove the named marker line in TASK-IN-PROGRESS.md, then prepare again. |
| "Review the updated handover" | Something changed after the preview (a session, files, branch, the receiver's sign-in) or the preview is older than 15 minutes. Nothing was written. | Look at the new preview and approve again. |
| Transfer after restart | Already moved ownership means committed. “Transfer did not happen” means aborted and transfer holds released. | Check the owner. For an aborted transfer, prepare again if needed. |
| Transfer interrupted | A new or unrecognized handover file with unchanged ownership requires review. | Compare TASK-IN-PROGRESS.md and the private backup if available. Use **Reclaim** from the source account. Generic hold clearing is blocked. Resolve separate restore reviews independently. Use a fresh [transfer preview](08-handover-ownership.md) to try again. |
| Send to tab says the recipient is archived or moved | The note could not be delivered. It stays on the card with your edits. | Copy it, send it to another tab, or dismiss it. |
| "Restore was interrupted" | The app closed in the middle of a multi-file undo. Sessions in that project wait. | Choose **Finish restore** or **Undo the partial restore**. Files someone else changed in between are left as they are and named. |
| History shows "not recorded" | Changes in that period could not be saved (storage limit or watcher overflow). | Nothing to fix; raise the budget in Settings › Storage if it happens often. |
| Editor says "Not saved · your text is still here" | The app could not store the draft. | Keep this view open with its text and attachments. Press inline **Retry**. See [draft history and send keys](09-drafts-editor.md). Do not close the tab until it says Saved or Autosaved. |
| "Two versions of this draft" | The draft changed here and in Notepad++ on the same lines. | Choose per part or keep one version. Both originals stay in the draft's History. Text with <<<<<<< markers cannot be sent. |
| Storage limit reached | New file versions are not saved (gaps in history); drafts, queues and sign-ins are kept. | Settings › Storage: *Clean up now* or raise the budget. |
| Notepad++ exchange file deleted | The draft keeps its text and shows *detached*. | Open in Notepad++ again. |
| "Claude Code's last update did not finish" or Windows says *Unsupported 16-Bit Application* for `claude.exe` | npm 12 skipped Claude Code's install step, so `claude.exe` is a small placeholder. The app no longer starts it. | Choose **Repair Claude Code** in the banner, Settings › Updates and tools or setup. The app runs the package's own install step, or reinstalls with `--allow-scripts=@anthropic-ai/claude-code`. |
| An update says it failed, or Update is greyed out | Updates run one at a time; the window stays open on failure. | Read the update window, close it, then try again. |
| Claude Code not ready at setup | *Start working* stays locked and says whether Claude Code is missing, too old or not verified. | Install or choose Claude Code, then **Retry**. |
| Account setup failed | Creation errors keep the masked key until dismissal or success. A switch error leaves the account saved. | Retry creation only if it failed. Otherwise use **Retry switch**. |
| Remove the app completely | Uninstall keeps local data. | Confirm the active root before exiting. After uninstall, remove only that verified folder if you intend to lose all drafts, history and isolated profiles. |

## Database recovery

1. Exit completely, including the tray. Preserve the entire active root, including keys, blobs, the database and any `-wal` and `-shm` files together.
2. Work on a separate copy of a backup. Check SQLite `PRAGMA integrity_check` returns `ok` and `PRAGMA user_version` is supported by [this build](05-storage-and-security.md). Stop if no usable backup exists.
3. Set aside the current database and both sidecars as a unit. Install the validated standalone copy as `agentstotabs.db` without old sidecars. Changes after the backup may be absent.
4. Reopen and check accounts, drafts and history. If checks fail, exit completely and restore the preserved set together. Never mix files from different snapshots.
