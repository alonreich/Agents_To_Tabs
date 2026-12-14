# Changelog

What is new in Agents To Tabs, in plain words. Technical detail goes to [changes.md](changes.md).
Versions follow the build time: `vYY.M.DDHH.0` (UTC).

## [Unreleased]

### Fixed
- Undo of a whole prompt now keeps your own edits made between two AI edits, and refuses when an earlier version was never recorded.
- Undo stops and puts files back if one file fails; it never writes outside the project folder.
- One account no longer sees another account's session titles or terminal output.
- A view that is only a mirror cannot stop, complete or change a session; take control first.
- Handing a project to another account needs a signed-in, verified account; extra folder access is removed on transfer.
- Each usage warning is answered on its own, and a weekly warning now says "Weekly".
- Restoring after a restart no longer resumes sessions you paused yourself.
- The same draft can no longer be queued twice.
- The Send button stays visible in small windows, even with a note open.
- Your edited note and the auto-resume checkbox are kept when the screen refreshes.
- Keyboard shortcuts no longer change tabs behind an open dialog.
- Removing the last account goes back to setup instead of failing.

### Added
- Undo for removing a queued message (button or Alt+Z), "Dismiss all" for notifications, "Select all" in transfers.
- "Copy & go" delivers a note to the other tab and puts it on the clipboard.
- Mode menu, Start with Windows checkbox, clearer tray menu (Open, Pause all, Resume all, Exit).
- First version: run several Claude Code sessions in tabs, with queues, usage limit awareness, change history and handover between accounts.
