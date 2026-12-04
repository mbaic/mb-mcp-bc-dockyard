# Changelog

All notable changes are documented here. The project follows [Semantic Versioning](https://semver.org/) and the format of [Keep a Changelog](https://keepachangelog.com/).

## [Unreleased]

### Added
- Phase 0: repository skeleton, build configuration (net11.0 and net10.0), CI skeleton, verified decisions (`docs/decisions.md`).
- Phase 0.5: hardening baseline: SHA-pinned GitHub Actions, pinned PowerShell Gallery modules, NuGet lock files with audit, Dependabot, gitleaks full-history scan, CodeQL and dependency review (enabled automatically when the repository is public or `ENABLE_GHAS` is set), weekly BcContainerHelper drift report, `SECURITY.md`, `docs/security.md`, `docs/release-checklist.md`.
- Phase 1a: PowerShell module read-only and container-state functions (`Get-BcDockyardContainer`, `-ContainerStatus`, `-ContainerLog`, `-EventLogError`, `-ApiInfo`, `-App`, `Restart-`/`Stop-BcDockyardContainer`), docker and validation helpers, Pester unit tests with a real fake `docker.cmd`, contract tests that compare the test stubs with the real BcContainerHelper.
- Phase 1b: `Get-BcDockyardUninstallPlan`, `Invoke-BcDockyardUninstall`, `Get-BcDockyardInstallPlan`, `Invoke-BcDockyardInstall` with fingerprint-checked plans (app data is never deleted), folder validation, the reference's install decision table and tests for all of it.
- Phase 2: allowlisted PowerShell runner (`Invoke-BcDockyardOperation.ps1`) with JSON stdin/result-file contract and child-process tests; plans are re-validated (operation, container, tenant, GUIDs, no Microsoft apps, paths inside the previewed folder, no reparse points, size limits) before the fingerprint check.
- Phase 3: C# server core: options, input validator, selection and plan stores, container locks, async job manager (an apply result with `ok = false` becomes a failed job, `partiallySucceeded` when some work was done), PowerShell host resolver with 5.1 fallback policy, child-process runner, redactor, audit log, rate limit, temp-file hygiene, elicitation prompter, stdio MCP host with the error-contract filter, and `list_containers`; xUnit and stdio smoke tests.
- Phase 4: read-only tools `get_container_status`, `get_container_logs`, `get_event_log_errors`, `get_api_access_info`, `list_apps` with server-enforced container selection (elicitation or `userChoice`), per-container results and stdio smoke tests including an elicitation client.
- Phase 5: `restart_container`, `stop_container`, `get_job_status`, `list_jobs` (async jobs, sequential multi-container runs, audit entries, timeout and shutdown kill child processes); early container check via `docker ps` from C# instead of an extra PowerShell start (`BCDOCKYARD_DOCKER_PATH`).
- CI uploads the packed net11.0 tool package as an artifact; `docs/local-testing.md` describes local installation and the read-only test prompts.
- Packaging as a .NET tool and NuGet MCP server package (`bc-dockyard` command, `.mcp/server.json`), verified in CI.
