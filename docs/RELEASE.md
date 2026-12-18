# Official release

Get explicit approval before running `.\build.cmd` from the repository root. For local packaging use [dev_build.cmd](12-build-test-install.md).

`build.cmd` also needs a clean pushed `main`, `gh` signed in, notes under `## [Unreleased]` in `docs/CHANGELOG.md`, and the code-signing certificate named in `ssl-certificate/thumbprint.txt`.

> **Private files and signing keys.** Private local files for this project belong in `..\Projects_Sensitive_Data\Agents_to_Tabs\`, outside the repository. Keep this folder out of Git. Signing keys and credentials managed by the Windows certificate store, a hardware token, or a CI secret store must stay in that store. Never export or copy them into this folder. The shipped app must work without this folder.

## Launch order

`build.cmd` → `node build/official.mjs` → main CI check → `build/Bootstrap.ps1 -Command build` → shared RepoBuild → signed private release → version CI and public checks. Inspect the outer launcher's final result.

## Private CI

Pushes to main queue the Windows offline suite. On the release PC, `build.cmd` checks the clean pushed main commit and starts the installed one-job GitHub Actions runner in `%LOCALAPPDATA%\ATT-CI-2.339.0` when needed. Keep the runner installation there unregistered between jobs. It needs Edge and Python Playwright in addition to the [build prerequisites](12-build-test-install.md#prerequisites). Each registration uses a commit-specific label. Only run trusted main commits. The workflow restores dependencies and runs the offline suite without uploading artifacts. No hosted runner is used. Run `node build/official.mjs --ci-only` to service main without releasing.

The launcher compares two authenticated GitHub response dates before registration. For differences of 3 to 65 minutes, it builds a separate copy of the runner SDK under `%LOCALAPPDATA%\ATT-CI-2.339.0-utc` from verified v2.339.0 source and the original runner.zip. This requires the .NET 8 targeting pack, curl and tar. Only OAuth assertion timestamps use the measured offset. Windows time, timezone, token lifetime and the installed runner stay unchanged. Inconsistent samples or larger offsets stop release. An idle registration can be reused for the same commit or replaced for a new one.

## Signing and publication

Keep the signing key in the current user's Personal certificate store (`Cert:\CurrentUser\My`, with its private key). Put only its SHA-1 thumbprint in the ignored `ssl-certificate/thumbprint.txt`; RepoBuild (`build/app.json` › `sign.thumbprintFiles`) and `build/verify-installer.ps1` read it. The thumbprint is not secret: every signed MSI carries it. On a fresh release PC, import the certificate into that store and write its thumbprint (40 lowercase hex characters, `<thumbprint>`) to that file. The self-signed certificate does not establish public trust. After the signed private release, the launcher checks CI on the version commit and compares the MSI version, signer, timestamp and hash with the private release. Only the MSI and generated download instructions with the checksum go to the public repository. Its tag targets the pinned README commit. The launcher checks the draft digest before publication and downloads anonymously to verify it afterward.

After creating a draft, uploading the MSI or publishing, the launcher retries delayed GitHub reads up to ten times at three-second intervals. It never repeats a write during polling.

## Interrupted publication

If publication is interrupted, keep the signed MSI and rerun `build.cmd` on the same tagged commit. Conflicting assets or changed repository identities stop the process. Run `node build/official.mjs --verify` to check the existing version and local MSI without publishing. The private build log covers the inner builder. Check the final launcher exit code and public verification message for the complete result.
