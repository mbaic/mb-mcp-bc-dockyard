# Security model

Status: complete for v0.1.0 (Phase 7). The requirements (`docs/requirements.md`, section 5) are the source of truth for the controls; this document maps threats to them and lists what is in place.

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

## Threats and controls

| Threat | Controls (requirements section) | Phase |
|---|---|---|
| Agent runs arbitrary commands or scripts | Fixed operation allowlist, no code/path/SQL parameters (5.1) | 2-3 |
| Agent acts on the wrong container | Mandatory `selectionId` + user choice, server-enforced (4) | 3-6 |
| Destructive change without user consent | Preview then apply, single-use, expiring, fingerprint-checked plans; app data never deleted (3) | 6 |
| Prompt injection through logs or app metadata | Data-only results, `untrustedContent` marker, server instructions (5.3) | 3-4 |
| Secret disclosure in results, logs or errors | Redactor on every output, no `docker inspect` env blocks (5.3) | 3 |
| Input abuse (traversal, UNC/device paths, oversized input) | Validation in C# and PowerShell, size limits (5.2) | 1-3 |
| Resource exhaustion / runaway processes | Timeouts, parallelism limits, rate limit, process-tree kill (5.5) | 3 |
| Repudiation of state changes | Audit log of every state-changing call (5.4) | 3 |
| Vulnerable or malicious dependency | Exact pins, NuGet lock files and audit, Dependabot, CodeQL, dependency review (5.7) | 0.5 |
| Tampered build tooling | SHA-pinned actions, pinned and hash-verified downloads, least-privilege workflow permissions (5.7) | 0.5 |
| Leaked credentials in history | gitleaks full-history scan on every push/PR; GitHub secret scanning when available (5.7) | 0.5 |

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
| Container selection: state-changing tools need the `selectionId` snapshot (names must be in it, elicitation, live existence check) and use it once (D60); read-only tools may use names checked against the live list (D53) | `SelectionStore`, `InputValidator`, `ContainerSelectionService` | validator, store and service tests |
| Single-use, 10-minute plans; per-container locks, all-or-nothing | `PlanStore`, `ContainerLocks` | store and lock tests |
| Audit log of state changes (fails closed), 30-day retention | `AuditLog`, `JobManager` | `AuditLogTests`, `JobManagerTests` |
| Rate limit 30 calls per minute | `RateLimiter`, `ToolCallFilter` | limiter test, smoke test |
| Temp folder restricted to the current user, stale files removed | `TempFiles` | `TempFilesTests` (ACL asserted on Windows) |

## Controls in place now (Phase 5, state-changing tools)

- `restart_container` and `stop_container` require server-enforced selection (names from the list snapshot, or the user's own pick through elicitation); an unknown container is rejected early by a direct `docker ps` (no shell, ArgumentList) and again by the module.
- All-or-nothing container locks prevent overlapping jobs; at most the configured number of jobs run at once; rate limit applies to every call.
- Every job writes audit entries at start and finish; the job does not start if the audit log cannot be written (fails closed).
- Job timeout and server shutdown cancel the job and kill the child process tree; shutdown waits for the kills before exiting.

## Controls in place now (D60, follow-up review)

- No environment variable or setting in a shipped build can skip the elevation refusal or replace the PowerShell executable. The test-only variables (`BCDOCKYARD_TESTONLY_*`) are compiled in only when the build sets `BcDockyardTestHooks=true` (CI and local test runs); `Test-ToolPackage.ps1` fails the pack and release when the packed DLL contains such a name.
- The PowerShell child never inherits PowerShell 7's module folders in `PSModulePath`, so the BcContainerHelper that loads is the one installed for Windows PowerShell 5.1, however the client was started.
- A `selectionId` is consumed by the first state-changing call that uses it (restart, stop, both previews): one list and one choice per change, enforced by the server, with or without forms.
- The container lock folder is always `%LOCALAPPDATA%\bc-dockyard\locks`; the module folder, the data folder, the read-only timeout and the parallelism have no setting. A failure while taking the lock files gives back every lock already taken. An install holds an exclusive lock file in its stage folder, and the start-up cleanup of any server instance skips a stage whose lock is held.

## Controls in place now (Phase 6, app tools)

- The agent can never inject an action list: apply tools take only a `planId` (schema asserted in a test); the plan is built by the module from the container's current state, stored server-side, single use, valid 10 minutes, at most 20 plans.
- The module recomputes the state fingerprint before changing anything and re-validates the plan (operation, container, tenant, GUIDs, Microsoft publisher, counts, absolute canonical paths); a changed container or changed `.app` file is rejected.
- Microsoft apps cannot be uninstalled or unpublished; app data is never deleted; the job stops at the first failure.
- `folderPath` is validated in C# (absolute local drive path, no UNC, no dot segments) and again in the module.
- The server process starts docker (early existence check) only from the absolute path resolved once at startup; relative `PATH` entries are ignored for docker; PowerShell is always System32's `powershell.exe`. The server refuses to run elevated and the child must be in Full Language mode. Inside the PowerShell child, the module and BcContainerHelper run `docker` through `PATH` (BcContainerHelper offers no way to pin it): the pinned path is not a control there.
- Every child process starts in the server's install folder, never in the inherited working directory (often the open workspace), against binary and DLL planting.
- One confirmation, never two (D40): the preview says `confirmBy`. `form`: the server asks yes/no by elicitation at apply time, and, if the promised form cannot be shown, switches the plan to chat confirmation (the next apply call proceeds). `chat`: the agent must obtain an explicit yes, which is a convention (a hint to the model), not a server-enforced control; the preview-then-apply split, single-use plans and the client's own tool approval (never "approve all" for the four state-changing tools) are the enforced parts.

## Controls added by the code review (2026-12-05)

- Install apply copies every `.app` file to a private stage folder, hashes the copies and publishes the copies: the bytes that were verified are the bytes that are published, even if a build rewrites the folder meanwhile. The stage folder is removed afterwards. The preview hashes each file before and after reading its manifest and refuses a file that changed in between.
- Redaction also masks SAS signatures (`sig=`) in URLs, credentials in URLs (`scheme://user:password@host`) and well-known prefixed tokens (GitHub, Slack, `sk-`, AWS key ids); the bare word `pass` no longer triggers masking (`Compass`, `Bypass`, `passed`).
- The audit start record of an apply job carries the plan's summary lines (what will change); plans themselves are in memory only.
- `get_job_status` waits up to 20 s for a running job (long poll), so agents do not spin against the rate limit.

## Controls in place now (Phase 7, release)

- Releases are built by a tag-triggered workflow with `contents: write` only in the release job, run the complete CI suite on the same commit first (reusable `ci.yml`, D55), refuse to run if the tag, csproj and `.mcp/server.json` versions differ, and publish to GitHub only (no registry credentials exist).
- Each release carries a CycloneDX SBOM and SHA-256 checksums of the nupkg and the zip. The SBOM tool is pinned and hash-verified before use, and installed from that verified package only (no nuget.org fallback, D55). Binaries are unsigned in v1.
- The agent-facing text (tool descriptions, server instructions) is capped and tested; tool schemas are asserted (apply tools accept only `planId`).

## Residual risks and limits

- The server runs with the user's rights and can do what the allowlisted operations do to every local container the user can reach. The selection check proves the names came from a list shown in the conversation, not that a human chose them; only an elicitation form is a human answer (D37). It is a guard against guessed or stale names and an agent-discipline step, which is why read-only tools no longer require it (D53).
- `confirmBy: "chat"` relies on the agent honouring the instruction to ask. Keep the apply tools on "ask every time" in the client.
- A `form` plan switches to `chat` only when the client says it cannot show forms (not advertised, or `MethodNotFound`); the switch is written to the audit log (`confirmationDowngraded`). Any other form error fails closed: nothing runs and the next apply shows the form again (D54). After a switch, the client's per-call tool approval is the only enforced gate.
- `.app` files are published with `-skipVerification` (as the reference script does for unsigned development apps): app signatures are never checked.
- Redaction is pattern-based and best effort; container logs are untrusted and can contain data the patterns do not know.
- Audit logs are local files of the same user, not tamper-proof.
- BcContainerHelper and PowerShell run in the user's context; their own supply chain is pinned in CI (`.github/pins.psd1`) but is whatever the user has installed locally at run time.

## Controls in place now (Phase 0.5)

- All GitHub Actions are pinned to full commit SHAs (version in a comment); Dependabot keeps them current.
- Workflows default to `permissions: contents: read`; `security-events: write` only in the CodeQL job.
- PowerShell Gallery modules (Pester, PSScriptAnalyzer, BcContainerHelper) are pinned to exact versions in `.github/pins.psd1`. A weekly report-only workflow runs the contract tests against the latest BcContainerHelper to detect drift.
- CI uses the Windows PowerShell 5.1 of the runner image; no PowerShell 7 is installed. gitleaks is pinned to a version and SHA-256.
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
