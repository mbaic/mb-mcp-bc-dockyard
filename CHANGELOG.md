# Changelog

All notable changes are documented here. The project follows [Semantic Versioning](https://semver.org/) and the format of [Keep a Changelog](https://keepachangelog.com/).

## [Unreleased]

### Fixed (independent review, D62)
- A restart, stop, install or uninstall that is stopped by the job time limit or a server shutdown is reported as `interrupted` (job, step and audit log) with "outcome unknown, it may still be running in the container", and the hint no longer says to try again. Before it said `cancelled` or `timedOut`.
- `preview_install_apps` blocks an app when its version (or a higher one) is already published but not installed: BcContainerHelper would have installed the old package instead of the file. Unpublish it first or raise the version.
- Running jobs no longer block `list_containers`, status, logs, apps and previews: jobs and interactive calls have separate PowerShell slots.

### Fixed (production bug findings, D61)
- A folder with several builds of one app (the normal AL output folder) now plans only the newest build; older builds and identical copies are listed as skipped, and two different files with the same app id and version are refused. Before, the plan could install a stale build or unpublish one version twice.
- Dependency-sort warnings now show in the plan summary and the confirmation form.
- `preview_install_apps` and `preview_uninstall_apps` get 600 s instead of 120 s. The time-out hint no longer names a removed setting, and the test that guards hint names now ignores comments.
- Uninstall-and-unpublish plans are blocked while any published app outside the selection depends on a selected app, installed or not (BC refuses to unpublish it).

### Fixed (follow-up review, D60)
- No environment variable can skip the elevation refusal or replace the PowerShell executable in a shipped build: the test-only overrides are compiled in only with `BcDockyardTestHooks=true`, and the package check fails when the DLL contains one.
- The PowerShell child no longer inherits PowerShell 7's module folders, so BcContainerHelper loads from Windows PowerShell 5.1's locations however the client was started.
- Server instructions: restart and stop take one container. A `selectionId` now works once for restart, stop and the previews.
- A failure while taking container lock files no longer leaves the container "busy" until restart. Locks always live in `%LOCALAPPDATA%\bc-dockyard\locks`.
- A running install's stage folder is protected by a lock file, so another server instance's start-up cleanup never deletes it.
- README: `copilot mcp add` is the only registration (VS Code reads `~/.copilot/mcp-config.json`); `--prerelease` in the install command; where the skill comes from; warning about workspace `.mcp.json`. Stale PowerShell 7 and multi-container wording removed.

### Removed settings
- `BCDOCKYARD_DATA_PATH`, `BCDOCKYARD_MAX_PARALLEL`, `BCDOCKYARD_TIMEOUT_SECONDS` and `BCDOCKYARD_MODULE_PATH` are fixed values now. Registrations that still set them keep starting; the values are ignored.

- Single supported stack (D59): .NET 10 and Windows PowerShell 5.1 only; PowerShell 7 selection, `BCDOCKYARD_POWERSHELL`/`BCDOCKYARD_PWSH_PATH`, read-only fallback and `psHost`/`fellBack` removed.
- `restart_container` and `stop_container` take exactly one container.
- `get_api_access_info` no longer returns a companies endpoint.
- The server refuses to run elevated; per-container locks work across server processes; stale temp stages are cleaned up; Full Language mode is checked at startup.

### Security
- Install apply publishes verified private copies of the `.app` files (closes the gap between the hash check and the publish); the preview refuses a file that changes while it is read.
- Redaction covers SAS signatures, credentials in URLs and prefixed tokens; fewer false positives (`Compass`, `Bypass`, `passed`).
- Child processes start in the install folder, not the inherited working directory; relative `PATH` entries are ignored when looking for pwsh.
- The audit start record of an apply job lists what the plan changes.

### Changed
- Any PowerShell 7 is used (newest first), not only 7.6 or later; older 7.x get a note on stderr (D56).
- Read-only tools accept container names (or `all`) without a `selectionId`; names are checked against the live container list. Restart, stop, previews and applies still require the list and the user's choice (D53).
- The apply confirmation switches from form to chat only when the client cannot show forms, and the switch is audited; other form errors fail closed (D54).
- The release workflow runs the complete CI suite first; CI pins PowerShell 7.6.10 by hash and Microsoft signature; the SBOM tool installs only from its verified package (D55).
- `get_job_status` waits up to 20 s for a running job (long poll).
- A cancelled apply call (form still open) releases its plan instead of leaving it marked as used.
- Agent Skill rewritten after review (third-person description, `compatibility`, when not to use it, no polling loops, no re-asking after a declined form, no external doc links).

### Added
- How to update BcContainerHelper to the latest version and remove all old versions (README and skill); deliberately no tool for it (D57).
- MIT licence.
- Phase 0: repository skeleton, build configuration (net11.0 and net10.0), CI skeleton, verified decisions (`docs/decisions.md`).
- Phase 0.5: hardening baseline: SHA-pinned GitHub Actions, pinned PowerShell Gallery modules, NuGet lock files with audit, Dependabot, gitleaks full-history scan, CodeQL and dependency review (enabled automatically when the repository is public or `ENABLE_GHAS` is set), weekly BcContainerHelper drift report, `SECURITY.md`, `docs/security.md`, `docs/release-checklist.md`.
- Phase 1a: PowerShell module read-only and container-state functions (`Get-BcDockyardContainer`, `-ContainerStatus`, `-ContainerLog`, `-EventLogError`, `-ApiInfo`, `-App`, `Restart-`/`Stop-BcDockyardContainer`), docker and validation helpers, Pester unit tests with a real fake `docker.cmd`, contract tests that compare the test stubs with the real BcContainerHelper.
- Phase 1b: `Get-BcDockyardUninstallPlan`, `Invoke-BcDockyardUninstall`, `Get-BcDockyardInstallPlan`, `Invoke-BcDockyardInstall` with fingerprint-checked plans (app data is never deleted), folder validation, the reference's install decision table and tests for all of it.
- Phase 2: allowlisted PowerShell runner (`Invoke-BcDockyardOperation.ps1`) with JSON stdin/result-file contract and child-process tests; plans are re-validated (operation, container, tenant, GUIDs, no Microsoft apps, paths inside the previewed folder, no reparse points, size limits) before the fingerprint check.
- Phase 3: C# server core: options, input validator, selection and plan stores, container locks, async job manager (an apply result with `ok = false` becomes a failed job, `partiallySucceeded` when some work was done), PowerShell host resolver with 5.1 fallback policy, child-process runner, redactor, audit log, rate limit, temp-file hygiene, elicitation prompter, stdio MCP host with the error-contract filter, and `list_containers`; xUnit and stdio smoke tests.
- Phase 4: read-only tools `get_container_status`, `get_container_logs`, `get_event_log_errors`, `get_api_access_info`, `list_apps` with server-enforced container selection (elicitation or snapshot), per-container results and stdio smoke tests including an elicitation client.
- Phase 5: `restart_container`, `stop_container`, `get_job_status`, `list_jobs` (async jobs, sequential multi-container runs, audit entries, timeout and shutdown kill child processes); early container check via `docker ps` from C# instead of an extra PowerShell start (`BCDOCKYARD_DOCKER_PATH`).
- Simplicity pass: `userChoice` removed from all tools (selection = snapshot + names + picker where supported); every result starts with a short readable summary and has the JSON details second; restart, stop and the apply tools wait up to 20 s (fixed 20 s) and return the finished job; tool descriptions halved; `BCDOCKYARD_DEFAULT_TENANT` and `BCDOCKYARD_RATE_LIMIT_PER_MINUTE` removed.
- Phase 6: `preview_uninstall_apps`, `uninstall_apps`, `preview_install_apps`, `install_apps` with the preview → apply pattern (server-side plans, fingerprint re-check, apply by `planId` only, optional yes/no confirmation by elicitation); the full set of 14 tools.
- Docker is resolved once at startup to an absolute path (`BCDOCKYARD_DOCKER_PATH` must be an existing absolute path, else the first docker on `PATH`) and logged to stderr.
- Multi-container read-only results start with a `summary` line and carry `partialFailure` / `failedContainers` when some containers failed.
- PowerShell: `AppId`, `IsPublished` and `Dependencies[].AppId` are read in one helper file (`Private/AppInfo.ps1`).
- CI uploads the packed net11.0 tool package as an artifact; `docs/testing-checklist.md` describes local installation and the test prompts.
- Packaging as a .NET tool and NuGet MCP server package (`bc-dockyard` command, `.mcp/server.json`), verified in CI.
- Previews return `confirmBy` (`form` or `chat`): exactly one confirmation, by form where the client supports it, else in chat (D40). The job wait is a fixed 20 s (`BCDOCKYARD_JOB_WAIT_SECONDS` removed).
- Phase 7: README, `docs/configuration.md`, `docs/tools.md`, single `docs/testing-checklist.md` (replaces `docs/local-testing.md`), completed `docs/security.md` and release checklist; tag-triggered release workflow (nupkg, zip, CycloneDX SBOM, SHA-256 checksums; GitHub release only).
- Agent Skill `skills/bc-dockyard` (tool map, list-and-ask flow, preview-then-apply, jobs, troubleshooting) with a test that checks it against the server; shipped in the release zip (D43).
- If the confirmation form cannot be shown, the plan switches to chat confirmation and the next apply proceeds (D45). Release workflow has a manual dry run.
