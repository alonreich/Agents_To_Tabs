# Technical Changes Log

Technical changes only, under `## [Unreleased]`. `build.cmd` stamps that section with the release version. User-facing impact goes to [CHANGELOG.md](CHANGELOG.md).

## [Unreleased]

### Build and agent rules
- New shared build system: `dev.cmd`, `dev_build.cmd`, `build.cmd` -> `build/Bootstrap.ps1` -> `build/RepoBuild` (master copy in the Sanitization project), configured by `build/app.json`. Output: one file, `compiled/Agents_To_Tabs.msi`. `build/BuildUi.ps1` runs the TypeScript check and release bundle.
- Version scheme `short` (`YY.M.DDHH.0`, dev `0.YY.N.M`) because MSI versions allow a major/minor of at most 255. `Package.wxs` takes its version from `$(Version)`; `MajorUpgrade AllowDowngrades="yes"` so a dev build can replace a release.
- `AGENTSTOTABS_DATA` set (used by `dev.cmd`): single-instance mutex and activation pipe get a data-root suffix, and the HKCU Run entry is never written, so a dev sandbox runs beside an installed copy.
- `AGENTS.md` with the shared order of work, `CLAUDE.md` points to it; `developer_tools\Find_and_Remove_Comments.cmd` and `Sanitize_Check.cmd`; shared git hooks (leak check).
