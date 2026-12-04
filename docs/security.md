# Security model

Status: skeleton (Phase 0.5). It is completed in Phase 3 and Phase 7 as the controls in plan section 13 are implemented. The plan (`IMPLEMENTATION_PLAN.md`, section 13) is the source of truth for the controls; this document maps threats to them.

## Standards followed

Versions and links are recorded in `docs/decisions.md` (D12). In short: the MCP specification version supported by the pinned SDK, MCP Security Best Practices, OWASP Top 10 for LLM Applications, OWASP ASVS (input/output rules) and OpenSSF supply-chain practices.

## Assets

| Asset | Why it matters |
|---|---|
| Local Business Central containers and their apps/data | Changed by restart, stop, uninstall and install. |
| Secrets in container logs, environment, event messages | Must never leave the machine through tool results. |
| The developer's Windows account | The server runs with the user's rights and never elevates. |
| The repository and its release artifacts | Supply-chain integrity. |

## Trust boundaries

```
Agent (LLM, untrusted input/output) <-> MCP client <-> bc-dockyard server (stdio)
bc-dockyard server <-> PowerShell child process (allowlisted operations) <-> Docker / BcContainerHelper / BC container
```

Everything that comes back from a container (logs, event messages, app names, file contents) is untrusted data and is returned as data, never as instructions.

## Threats and planned controls

| Threat | Controls (plan section) | Phase |
|---|---|---|
| Agent runs arbitrary commands or scripts | Fixed operation allowlist, no code/path/SQL parameters (6.4, 13.1) | 2-3 |
| Agent acts on the wrong container | Mandatory `selectionId` + user choice, server-enforced (5.6) | 3-6 |
| Destructive change without user consent | Preview then apply, single-use, expiring, fingerprint-checked plans; app data never deleted (5.4) | 6 |
| Prompt injection through logs or app metadata | Data-only results, `untrustedContent` marker, server instructions (13.3) | 3-4 |
| Secret disclosure in results, logs or errors | Redactor on every output, no `docker inspect` env blocks (13.3) | 3 |
| Input abuse (traversal, UNC/device paths, oversized input) | Validation in C# and PowerShell, size limits (13.2) | 1-3 |
| Resource exhaustion / runaway processes | Timeouts, parallelism limits, rate limit, process-tree kill (13.5) | 3 |
| Repudiation of state changes | Audit log of every state-changing call (13.4) | 3 |
| Vulnerable or malicious dependency | Exact pins, NuGet lock files and audit, Dependabot, CodeQL, dependency review (13.7) | 0.5 |
| Tampered build tooling | SHA-pinned actions, pinned and hash-verified downloads, least-privilege workflow permissions (13.7) | 0.5 |
| Leaked credentials in history | gitleaks full-history scan on every push/PR; GitHub secret scanning when available (13.7) | 0.5 |

## Controls in place now (Phase 3, server core)

| Control | Where | Tests |
|---|---|---|
| No stdout writes except the SDK; logs to stderr only | `ServerComposition`, source rule | `SourceRulesTests`, stdio smoke test reads every stdout line as JSON-RPC |
| Error contract: every failure is `isError` with message and hint, no stack traces | `ToolResults`, `ToolCallFilter` | smoke tests (failure, crash, bad JSON, timeout, unknown tool) |
| Allowlist and `ArgumentList` only, request on stdin, result in a per-user temp file | `PowerShellProcessExecutor` | `PowerShellProcessExecutorTests`, `SourceRulesTests` |
| Process tree killed on timeout, cancel and shutdown; bounded log tail (200 lines of 500 chars) | executor, `JobManager` | executor and job tests |
| Redaction of results, errors, hints, log lines (linear-time regexes) | `Redactor` | `RedactorTests`, smoke test |
| Size caps (64 KB text, 1 MB result) with `truncated` | `ToolResults` | `ToolResultsTests`, smoke test |
| Untrusted-content marker on container data | `ToolResults.WithMetadata` | smoke test with an injection fixture |
| Mandatory container selection (`selectionId`, `userChoice` guard, elicitation) | `SelectionStore`, `InputValidator`, `ContainerSelectionService` | validator, store and service tests |
| Single-use, 10-minute plans; per-container locks, all-or-nothing | `PlanStore`, `ContainerLocks` | store and lock tests |
| Audit log of state changes (fails closed), 30-day retention | `AuditLog`, `JobManager` | `AuditLogTests`, `JobManagerTests` |
| Rate limit 30 calls per minute | `RateLimiter`, `ToolCallFilter` | limiter test, smoke test |
| Temp folder restricted to the current user, stale files removed | `TempFiles` | `TempFilesTests` (ACL asserted on Windows) |

Not yet covered (later phases): path validation of `folderPath` beyond the PowerShell side (phase 6), the other 13 tools.

## Controls in place now (Phase 5, state-changing tools)

- `restart_container` and `stop_container` require server-enforced selection (snapshot plus the user's verbatim choice, or elicitation); an unknown container is rejected early by a direct `docker ps` (no shell, ArgumentList) and again by the module.
- All-or-nothing container locks prevent overlapping jobs; at most the configured number of jobs run at once; rate limit applies to every call.
- Every job writes audit entries at start and finish; the job does not start if the audit log cannot be written (fails closed).
- Job timeout and server shutdown cancel the job and kill the child process tree; shutdown waits for the kills before exiting.

## Controls in place now (Phase 0.5)

- All GitHub Actions are pinned to full commit SHAs (version in a comment); Dependabot keeps them current.
- Workflows default to `permissions: contents: read`; `security-events: write` only in the CodeQL job.
- PowerShell Gallery modules (Pester, PSScriptAnalyzer, BcContainerHelper) are pinned to exact versions in `.github/pins.psd1`. A weekly report-only workflow runs the contract tests against the latest BcContainerHelper to detect drift.
- The PowerShell 7.6.x installer is verified against the SHA-256 file of the official release; gitleaks is pinned to a version and SHA-256.
- NuGet packages: exact versions, `packages.lock.json` restored in locked mode, NuGet audit (`high`, all dependencies) with warnings as errors.
- gitleaks scans the full git history on every push and pull request and fails on findings (always on).
- CodeQL (C# and Actions) and dependency review run automatically when the repository is public or the repository variable `ENABLE_GHAS` is `true`. While the repository is private without GitHub Advanced Security they are skipped.

## Repository settings (owner action, cannot be set from code)

| Setting | Value |
|---|---|
| Branch protection for `main` | No pull request required (single-owner workflow); require status checks `secret-scan`, `powershell-static`, `pester`, `contract`, `dotnet` (all legs); no force pushes; no deletions |
| Secret scanning and push protection | On (needs GitHub Advanced Security while private; free when public) |
| Private vulnerability reporting | On |
| Dependency graph and Dependabot alerts/security updates | On |
| Actions permissions | Allow GitHub-owned actions only; default workflow token read-only |
| Repository variable `ENABLE_GHAS` | `true` only if Advanced Security is licensed for the private repository |

## Operational notes

- Refresh pinned values deliberately (`.github/pins.psd1`): check the release notes, update version and hash together.
- Lock files are generated on Windows by the `Generate lock files` workflow and committed; Dependabot updates them afterwards.
