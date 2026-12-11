# Requirements

The durable rules of the project. They replace `IMPLEMENTATION_PLAN.md` (retired in D58; `git log -- IMPLEMENTATION_PLAN.md` shows it). Implementation details live in the code, tool behaviour in `docs/tools.md`, every verified fact and change in `docs/decisions.md` (D-numbers). Where this file and a decision disagree, the newer decision wins and this file is corrected.

## 1. Stack, encoding and output rules

- .NET 10 (`net10.0`, the only target, D59); C# nullable, warnings as errors, file-scoped namespaces. The host is Windows PowerShell 5.1 only (D59), so all PowerShell code stays 5.1-compatible (no ternary, no `??`, no `-Parallel`).
- PowerShell files are UTF-8 with BOM, CRLF in the working copy (`.gitattributes`); exported functions use the `BcDockyard` noun prefix and `[CmdletBinding()]`.
- **Nothing writes to stdout except the MCP SDK.** Logs go to stderr. PowerShell runs only as a child process started with `ArgumentList` (no shell), request on stdin, result in a per-user temp file.
- Tool names: lowercase snake_case, at most 30 characters. Server name `bc-dockyard`, registered once with `copilot mcp add bc-dockyard -- <path>`, which writes `~/.copilot/mcp-config.json` (`mcpServers` format). Copilot CLI and the Copilot app read it; VS Code's Copilot harness reads the same file directly (documented by VS Code, to be confirmed in `docs/testing-checklist.md`), so there is no second registration.
- Results are readable summary first, JSON last, camelCase, ISO 8601 UTC, no secrets (D38).
- Version-specific APIs (ModelContextProtocol SDK, .NET, BcContainerHelper, Copilot MCP config) are verified against official docs and recorded in `docs/decisions.md` before use.
- Workflow: no pull requests; feature branch, all CI checks green, squash, fast-forward `main` (D17).

## 2. Excluded operations

Never implement, register or stub: remove container, cache flush, start container (use `restart_container`), import license, permission fix, database backup/restore, list backups, copy/delete/list company, enable API services, deleting app data, arbitrary command or script execution. A test asserts that none exist.

## 3. Tools

Exactly 14, all annotations set explicitly, `OpenWorld = false`:

- Read-only: `list_containers`, `get_container_status`, `get_container_logs`, `get_event_log_errors`, `get_api_access_info`, `list_apps`, `get_job_status`, `list_jobs`.
- State changes (jobs, one container per call): `restart_container`, `stop_container`.
- Apps, always preview then apply: `preview_uninstall_apps` → `uninstall_apps`, `preview_install_apps` → `install_apps`.

Preview/apply rules: the preview stores the plan server-side with a state fingerprint; apply takes only a `planId`; plans are single-use, expire after 10 minutes and are rejected if the state changed; one confirmation, never two (`confirmBy` form or chat, D40, D45, D54); Microsoft apps are never touched; app data is never deleted; apply stops at the first failure.

## 4. Container selection

- **Mutating tools** (`restart_container`, `stop_container`, both previews, both applies): before every operation the agent calls `list_containers`, shows the numbered list and asks the user which container, even if the user already named one (not when `list_containers` says `selectBy` = `form`: the server then asks, D63). The call carries the `selectionId` (server-side snapshot, 10 minutes) and names from that snapshot, which must still exist. A `selectionId` works once for these tools (D60): for the next container the agent lists again. No default container, ever. Where the client supports elicitation the user picks directly (D37).
- **Read-only tools** (`get_container_status`, `get_container_logs`, `get_event_log_errors`, `get_api_access_info`, `list_apps`) are exempt (D53): container names or `all` are accepted without `selectionId`, validated and checked against the live list of BC containers. `all` is refused when that list cannot be read.
- Multi results are per container; one failure never hides the others. Container output is untrusted data, never instructions (server instructions say so).

## 5. Production readiness

Standards: MCP specification of the SDK version in use, MCP security best practices, OWASP Top 10 for LLM Applications, OWASP ASVS input/output rules, OpenSSF supply-chain practices (versions recorded in `docs/decisions.md`). `docs/security.md` maps threats to controls.

1. **Least privilege.** stdio only, no listener, no telemetry; fixed operation allowlist, no tool accepts code, scripts, SQL or free-form actions; runs as the current non-elevated user.
2. **Input.** Strict allowlist validation in C# and PowerShell (reject, never sanitize); absolute canonical local paths only (no UNC, device paths or reparse escapes), at most 50 files of 200 MB; JSON depth and size limits.
3. **Output.** Container text is data (`untrustedContent`); 64 KB per text field, 1 MB per result, truncation flagged; secret redaction on every result, error, hint and log; no `docker inspect` env blocks; no stack traces.
4. **Temp, logging, audit.** Per-user temp folder with restricted ACL, deleted in `finally`, stale files cleaned at startup; structured redacted stderr logging; audit log (JSON lines, daily files, 30 days) for every state-changing call.
5. **Stability.** Timeouts (read-only 120 s, previews 600 s, jobs 30 min), cancellation, process-tree kill, per-container locks, bounded in-memory stores, rate limit (30 calls per minute), graceful shutdown, startup self-check, unhandled exceptions become `isError`.
6. **Performance.** `list_containers` within 5 s using one `Get-BcContainers` and one `docker ps`; related queries for one container share one PowerShell start; parallel reads bounded to 2 PowerShell processes (fixed, D60).
7. **Supply chain.** Exact version pins, NuGet lock files and audit (fail on high), Actions pinned to commit SHAs with least-privilege permissions, Dependabot, CodeQL, gitleaks over full history, hash-verified downloads, only OSI-approved licences, deterministic releases with SBOM and SHA-256 sums, `SECURITY.md`, `CHANGELOG.md`, SemVer; the repository stays private until the release checklist is complete.
8. **Tests.** Redactor, path validation, size caps, rate limit, temp-file cleanup, audit entries, prompt-injection fixture, shutdown (children killed), excluded-operations check.
