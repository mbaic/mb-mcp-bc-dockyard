# Implementation plan: BC Dockyard (`bc-dockyard`) MCP server

## 1. Goal

Build a local **stdio MCP server** that lets GitHub Copilot agents (VS Code, Copilot CLI, Copilot app) inspect and operate **local Business Central Docker containers** through **BcContainerHelper**.

The server reuses the proven logic of `reference/Admin.Containers.AsMenu.ps1` (an interactive menu script) but exposes it as **non-interactive, validated, allowlisted tools**.

### 1.1 Facts this design relies on (already verified, do not re-research)

| Fact | Consequence |
|---|---|
| Copilot CLI and Copilot in VS Code (Copilot harness, the default in current VS Code; the deprecated "Local" harness does not read it) both read `~/.copilot/mcp-config.json` (top-level `mcpServers`, `"type": "stdio"`). The Copilot app is built on Copilot CLI and shows CLI-configured MCP servers automatically. | **Register once through Copilot CLI** (`copilot mcp add`), which writes that file → available in VS Code, CLI and the Copilot app. |
| Official C# SDK `ModelContextProtocol` **2.4.1** is the current stable NuGet release. | Use it, pinned to `2.4.1`. |
| **.NET 11** is GA (2026-11-10, STS, support until 2028-11-14). **.NET 10** is LTS with the same end-of-support date. .NET 8/9 are out of support. | Target **.NET 11 first, .NET 10 as fallback** (multi-targeting). |
| **PowerShell 7.6** is the current LTS (built on .NET 10, GA 2026-03-18). PowerShell 7.7 (on .NET 11) is still in preview (verified 2026-12-04) and is never used. PowerShell 7.4 and 7.5 support ended 2026-11-10. **Windows PowerShell 5.1** ships with Windows. | Run BcContainerHelper in the **newest installed PowerShell 7 (≥ 7.6)**, with automatic fallback to **Windows PowerShell 5.1** (§7.6). |
| With stdio, **stdout is reserved for JSON-RPC**; logs may go to stderr. BcContainerHelper prints heavily via `Write-Host`. | PowerShell must never share the server's stdout → run PowerShell as a **child process**. |
| VS Code docs: *"Neither a tool selection nor a server's `readOnlyHint` annotation is a substitute for the applicable approval policy."* Copilot CLI does not guarantee annotation-based approval. | Annotations are hints only. **Safety comes from the tool set itself**: v1 exposes no destructive operations. |
| Copilot CLI MCP calls may time out on long silent operations (~5 min reported). | Long operations use an **async job pattern** (start → poll). |
| BcContainerHelper supports PowerShell 7 but has known edge cases (e.g. BC 28 PSSession issue #4101, fixed for BC 29; SqlServer/NAVTools assembly conflicts). | Keep the 5.1 fallback, keep module code 5.1-compatible, and record which PowerShell ran each call. |
| BcContainerHelper needs admin rights unless `Check-BcContainerHelperPermissions -Fix` was run once. MCP clients start servers non-elevated. | Detect access errors and return an actionable hint. |
| VS Code caps tools per request (128 total) and tool IDs at 64 characters. | Keep the server to ~14 tools, short snake_case names. |

### 1.2 Non-goals (v1)

- No destructive operations (see §5.3).
- No credentials handling (no BC passwords, no live authenticated API calls).
- No remote/HTTP transport, no cloud sessions (cloud sandboxes cannot reach local Docker).
- No changes to `reference/Admin.Containers.AsMenu.ps1` (read-only reference).

---

## 2. Architecture

```
Copilot client (VS Code / CLI / Copilot app)
        │  stdio JSON-RPC (MCP)
        ▼
BcDockyard.Mcp.exe  (.NET 11, fallback .NET 10; ModelContextProtocol 2.4.1)
  ├─ Tools (14, validated inputs, typed results)
  ├─ JobManager (in-memory async jobs for long operations)
  ├─ Concurrency guard (global limit + per-container lock for state changes)
  └─ PowerShellRunner ── spawns per call ──►  pwsh (newest ≥ 7.6) │ fallback: powershell.exe (5.1)
                                                 └─ ps/Invoke-BcDockyardOperation.ps1
                                                       ├─ reads request JSON from stdin
                                                       ├─ allowlist: operation → function
                                                       ├─ Import-Module ps/BcDockyard
                                                       │     └─ BcContainerHelper cmdlets
                                                       └─ writes result JSON to -ResultPath file
```

Key rules:
1. **Data channel = result file**, never stdout. Child stdout/stderr are captured, kept as a bounded log tail, and forwarded to the server's stderr logger at Debug level.
2. **Explicit allowlist** of operations in the runner. No tool can execute arbitrary PowerShell or arbitrary commands.
3. **Validation twice**: in C# (fast, before spawning) and in PowerShell (`[ValidatePattern]`, existence checks).
4. **Nothing interactive**: no `Read-Host`, no prompts, no `pause`, no `Clear-Host`.

---

## 3. Repository layout

```
/
├── reference/
│   └── Admin.Containers.AsMenu.ps1          # read-only reference; never modify
├── src/
│   ├── BcDockyard/                    # PowerShell module (shipped next to the exe)
│   │   ├── BcDockyard.psd1
│   │   ├── BcDockyard.psm1
│   │   └── Invoke-BcDockyardOperation.ps1      # child-process entry point (runner)
│   └── BcDockyard.Mcp/                      # C# MCP server
│       ├── BcDockyard.Mcp.csproj
│       ├── Program.cs
│       ├── Options/ServerOptions.cs
│       ├── Validation/InputValidator.cs
│       ├── PowerShell/PowerShellHostResolver.cs   # pwsh ≥ 7.6 detection, 5.1 fallback
│       ├── PowerShell/FallbackPolicy.cs           # per-call fallback rules (§7.6)
│       ├── PowerShell/PowerShellRunner.cs
│       ├── PowerShell/PowerShellResult.cs
│       ├── Jobs/JobManager.cs
│       ├── Jobs/JobInfo.cs
│       ├── Concurrency/ContainerLocks.cs
│       └── Tools/
│           ├── ContainerTools.cs            # list/status/logs/start/stop/restart
│           ├── AppTools.cs                  # list_apps, list_companies
│           ├── DiagnosticsTools.cs          # event log, api info
│           ├── BackupTools.cs               # list_backups, backup_database
│           └── JobTools.cs                  # get_job_status, list_jobs
├── tests/
│   ├── BcDockyard.Tests/              # Pester 5
│   │   ├── TestHelpers.ps1
│   │   ├── BcDockyard.Tests.ps1
│   │   ├── Runner.Tests.ps1
│   │   └── BcContainerHelper.Contract.Tests.ps1
│   └── BcDockyard.Mcp.Tests/                # xUnit
│       ├── BcDockyard.Mcp.Tests.csproj
│       ├── InputValidatorTests.cs
│       ├── PowerShellRunnerTests.cs
│       ├── PowerShellHostResolverTests.cs
│       ├── FallbackPolicyTests.cs
│       ├── JobManagerTests.cs
│       ├── ContainerLocksTests.cs
│       ├── McpServerSmokeTests.cs           # starts the real server over stdio
│       └── Fixtures/fake-runner.ps1
├── docs/
│   ├── configuration.md                     # mcp-config.json, env vars, approvals
│   ├── tools.md                             # tool reference (generated or hand-written)
│   ├── testing-checklist.md                 # manual checks on a real machine
│   └── decisions.md                         # verified SDK API notes, design decisions
├── .github/workflows/ci.yml
├── BcDockyard.slnx
├── global.json                              # .NET 11 SDK, rollForward latestFeature
├── Directory.Build.props
├── .editorconfig
├── .gitattributes
└── README.md
```

---

## 4. Conventions

- **PowerShell**: code runs on PowerShell 7.6+ by default but must stay **Windows PowerShell 5.1 compatible** because 5.1 is the fallback: no ternary, no `??`, no `-Parallel`, no 7-only cmdlets/parameters. Files saved **UTF-8 with BOM**, CRLF line endings. Approved verbs, `[CmdletBinding()]` on every function, noun prefix `BcDockyard` for exported functions to avoid collisions with BcContainerHelper.
- **C#**: `TargetFrameworks` = `net11.0;net10.0` (net11.0 is the primary build), C# language version = latest supported by the net11.0 SDK but code must compile for both targets, nullable enabled, `TreatWarningsAsErrors=true`, implicit usings, file-scoped namespaces. No `Console.WriteLine` anywhere (stdout belongs to the SDK).
- **Tool names**: lowercase snake_case, ≤ 30 characters. Server name in config: `bc-dockyard`.
- **Results**: JSON with camelCase properties, ISO 8601 UTC timestamps, no secrets.
- **.gitattributes**: `*.ps1 text eol=crlf`, `*.psm1 text eol=crlf`, `*.psd1 text eol=crlf`, `*.cs text eol=crlf`.
- **Commits**: small, one phase or sub-phase per commit; CI must be green before merging to `main`.

---

## 5. Tools (v1)

### 5.1 Read-only tools

All: `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`. Synchronous (timeout default 120 s).

| Tool | Parameters | Returns | Reference logic |
|---|---|---|---|
| `list_containers` | none | `[{ name, state, bcVersion, country, platform, image }]` sorted by name | `Get-ContainerList`, `Show-ContainerStatus` (`Get-BcContainers -includeLabels`, `docker ps -a --format '{{.Names}}|{{.State}}'`) |
| `get_container_status` | `container` | `{ name, state, bcVersion, country, serverInstance, authentication, apiServicesEnabled, odataServicesEnabled, developerServicesPort, odataPort, ssl, multitenant, cpuPercent, memoryUsage }` (resource fields only when running) | `Get-BcContainerServerConfiguration`, `docker stats --no-stream --format ... <name>` |
| `get_container_logs` | `container`, `lines` (1–2000, default 100) | `{ container, lines, text, truncated }` (text capped at 64 KB) | `Show-ContainerLog` (`docker logs --tail`) |
| `list_apps` | `container`, `tenant` (default from options), `excludeMicrosoft` (bool, default true) | `[{ appId, name, publisher, version, isInstalled, syncState }]` | `Get-ContainerApp` (with `-tenantSpecificProperties` and stale-session retry via `Remove-BcContainerSession`) |
| `list_companies` | `container`, `tenant` | `[{ name, evaluationCompany }]` | `Get-ContainerCompany` |
| `get_event_log_errors` | `container`, `count` (1–200, default 10) | `[{ timeUtc, level, lines[] }]` newest first | `Show-ServiceTierEventLog` option 1 + `Format-EventMessage` |
| `get_api_access_info` | `container`, `tenant` | `{ serverInstance, apiServicesEnabled, odataServicesEnabled, authentication, protocol, port, hostName, hostResolves, containerIp, multitenant, publishedPort, endpoints: { companies, metadata, customApiTemplate, odataV4 }, notes[] }` | `Show-ApiGuide` without prompts, without live test, without credential handling |
| `list_backups` | `container` | `[{ name, path, createdUtc, sizeMb, files[] }]` newest first | `Get-BackupRoot`, `Restore-SelectedDatabase` listing part |
| `get_job_status` | `jobId` | `JobInfo` (§7) | new |
| `list_jobs` | none | `[JobInfo]` (summary, newest first) | new |

### 5.2 State-changing tools (reversible, run as jobs)

All return immediately with `{ jobId, status: "running", container, operation }`; the agent polls `get_job_status`.

| Tool | Parameters | Annotations | Reference logic |
|---|---|---|---|
| `start_container` | `container` | ReadOnly=false, Destructive=false, Idempotent=true | `Start-BcContainer` (no-op result if already running) |
| `stop_container` | `container` | ReadOnly=false, **Destructive=true** (interrupts BC sessions), Idempotent=true | `Stop-SelectedContainer` (no-op if not running) |
| `restart_container` | `container` | ReadOnly=false, **Destructive=true** (interrupts BC sessions), Idempotent=false | `Restart-SelectedContainer` (`Restart-BcContainer`) |
| `backup_database` | `container`, `label` (optional, sanitized to `[A-Za-z0-9._-]`, ≤ 40 chars) | ReadOnly=false, Destructive=false, Idempotent=false | `Invoke-DatabaseBackup` (folder `<hostHelperFolder>\Backups\<container>\<yyyyMMdd-HHmmss>[_label]`, no `-compress`) |

Tool descriptions must state: what it does, that it runs on the local machine, that state-changing tools return a job id to poll, and (for stop/restart) that active BC sessions are interrupted.

### 5.3 Explicitly excluded in v1 (menu-only)

Do **not** implement, register or stub these: remove container, cache flush, uninstall/unpublish apps, install/publish apps from folder, restore database, copy company, delete company, import license, enable API services, permission fix, arbitrary command execution.

Rationale: irreversible or high-impact; client confirmations cannot be relied on (§1.1). A future v2 may add some behind a two-step `preview_* → confirm_*` pattern with a short-lived confirmation token; out of scope now.

A test must assert that none of these tool names exist (§9.2).

---

## 6. PowerShell module (`src/BcDockyard`)

### 6.1 Exported functions

| Function | Notes |
|---|---|
| `Get-BcDockyardContainer` | Returns BC containers with state and labels. |
| `Get-BcDockyardContainerStatus -Name` | |
| `Get-BcDockyardContainerLog -Name -Lines` | Uses `docker logs --tail`; captures stdout+stderr of docker into one string; truncates to 64 KB. |
| `Get-BcDockyardApp -Name -Tenant -ExcludeMicrosoft` | `Get-BcContainerAppInfo -tenantSpecificProperties -tenant`; on exception: `Remove-BcContainerSession`, retry once. |
| `Get-BcDockyardCompany -Name -Tenant` | `Get-CompanyInBcContainer`. |
| `Get-BcDockyardEventLogError -Name -Count` | Runs `Get-WinEvent -FilterHashtable @{LogName='Application';Level=1,2} -MaxEvents 2000` inside the container via `Invoke-ScriptInBcContainer`, filters `ProviderName -like 'MicrosoftDynamics*'`, returns plain objects; formats with the ported `Format-EventMessage`. |
| `Get-BcDockyardApiInfo -Name -Tenant` | Ported from `Show-ApiGuide` data-gathering part only. |
| `Get-BcDockyardBackup -Name` | |
| `Start-BcDockyardContainer -Name` | |
| `Stop-BcDockyardContainer -Name` | |
| `Restart-BcDockyardContainer -Name` | |
| `Backup-BcDockyardDatabase -Name -Label` | Verifies at least one `.bak` exists afterwards; throws otherwise. |

### 6.2 Internal helpers (ported from the reference, not exported)

`Get-BcDockyardContainerState` (single `docker ps -a` call), `Assert-BcDockyardContainer` (name valid + exists in `Get-BcContainers` + optional `-RequireRunning`), `Format-BcDockyardEventMessage` (port of `Format-EventMessage`), `Get-BcDockyardBackupRoot`, `ConvertTo-BcDockyardSafeLabel`, `Get-BcDockyardHint` (maps known error texts to hints, e.g. access denied → "Run `Check-BcContainerHelperPermissions -Fix` once in an elevated PowerShell").

### 6.3 Rules

- Module top: `Set-StrictMode -Off` with a comment (BcContainerHelper objects have optional properties; the reference script hit strict-mode failures when callers enabled strict mode).
- Parameter validation:
  - `-Name`: `[ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')]`
  - `-Tenant`: `[ValidatePattern('^[A-Za-z0-9_-]{1,64}$')]`
  - numeric ranges via `[ValidateRange()]`.
- Every function that targets a container calls `Assert-BcDockyardContainer` first (rejects non-BC containers and unknown names with a clear message).
- Return `[pscustomobject]` with exactly the documented properties. Convert `DateTime` to ISO 8601 strings (`.ToUniversalTime().ToString('o')`) **before** returning, because `ConvertTo-Json` in 5.1 emits `\/Date(...)\/`.
- No `Write-Host` for data. BcContainerHelper's own output is acceptable (it ends up in the captured log tail).
- Errors: `throw` with a message that a human can act on; never swallow.
- `Import-Module BcContainerHelper -DisableNameChecking` inside the module (`RequiredModules` in the psd1 is not used, to keep import errors catchable and messageable).

### 6.4 Runner (`Invoke-BcDockyardOperation.ps1`)

```
param([Parameter(Mandatory)][string] $ResultPath)
```

1. Read the request from stdin: `$request = [Console]::In.ReadToEnd() | ConvertFrom-Json` → `{ operation: string, parameters: object }`.
2. **Allowlist** (hashtable literal): operation name → function name + allowed parameter names. Unknown operation or unknown parameter → error result.
3. `Import-Module (Join-Path $PSScriptRoot 'BcDockyard.psd1') -Force`.
4. Build a splat hashtable from allowed parameters only; invoke the function.
5. Write the result file as UTF-8 (no BOM):
   - success: `{ "ok": true, "data": <result>, "warnings": [] }`
   - failure: `{ "ok": false, "error": { "message": "...", "type": "ExceptionTypeName", "hint": "..." } }`
6. `ConvertTo-Json -Depth 8 -Compress`. Arrays must stay arrays even with 0 or 1 element (wrap with `@()` and use `-InputObject` / `,@(...)` patterns; add tests for 0, 1, n elements).
7. Exit code `0` when a result file was written (including handled failures); non-zero only if the runner itself crashed before writing.
8. `$ProgressPreference='SilentlyContinue'`, `$ErrorActionPreference='Stop'` inside the runner (child process only).

---

## 7. C# server (`src/BcDockyard.Mcp`)

### 7.1 Packages

- `ModelContextProtocol` **2.4.1** (pin exact). Phase 0 must confirm it restores and runs on both `net11.0` and `net10.0`.
- `Microsoft.Extensions.Hosting` (latest stable that supports both targets).
- SDK: build with the **.NET 11 SDK** (`global.json` with `"rollForward": "latestFeature"`); it builds the `net10.0` target too.
- Tests: `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, plain asserts (FluentAssertions 8+ is commercially licensed, so it is not used).

### 7.2 Phase-0 verification (mandatory before coding)

Read the SDK 2.4.1 README and official samples (github.com/modelcontextprotocol/csharp-sdk, Microsoft Learn quickstart "Create a minimal MCP server using C#") and record in `docs/decisions.md` the exact 2.4.1 names for:
- host registration (expected shape: `builder.Services.AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly()`),
- tool attributes (expected: `[McpServerToolType]` on the class, `[McpServerTool]` on methods, `[Description]` on methods/parameters),
- annotation properties on the tool attribute (expected: `ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld`, `Title`),
- structured output support (`UseStructuredContent` or equivalent),
- how thrown exceptions become tool error results (`isError: true`). Contract (decided 2026-12-04, Phase 3 acceptance criterion): every tool failure (validation, PowerShell error, timeout) is returned as a tool result with `isError = true`, a clear message and the hint, never a protocol error and never a server crash. Because the SDK masks non-`McpException` messages and rethrows `McpProtocolException` as a JSON-RPC error, tools return the error result explicitly,
- client API for the smoke test (connecting to a stdio server and calling `tools/list` / `tools/call`).

Also verify and record:
- `ModelContextProtocol` 2.4.1 target frameworks / compatibility with `net11.0` and `net10.0`;
- whether PowerShell 7.7 is GA (PowerShell lifecycle page; result: preview only). Minimum supported PowerShell 7 = **7.6**.

If any name differs, use the verified 2.4.1 API and note the difference. Do not guess.

### 7.3 Program.cs

- `Host.CreateApplicationBuilder(args)`.
- Logging to **stderr only**: console logger with `LogToStandardErrorThreshold = LogLevel.Trace`; default level `Information`, `BCDOCKYARD_LOG_LEVEL` overrides.
- Register `ServerOptions`, `InputValidator`, `PowerShellRunner`, `ContainerLocks`, `JobManager` as singletons.
- Register MCP server with stdio transport and tools from assembly; server info name `bc-dockyard`, version from assembly.

### 7.4 ServerOptions (environment variables)

| Variable | Default | Meaning |
|---|---|---|
| `BCDOCKYARD_POWERSHELL` | `auto` | `auto` → newest PowerShell 7 ≥ 7.6, else Windows PowerShell 5.1, with the per-call fallback rules of §7.6. `pwsh` → PowerShell 7 only (no fallback). `powershell` → Windows PowerShell 5.1 only. Anything else → startup error. |
| `BCDOCKYARD_PWSH_PATH` | (auto-detect) | Optional explicit path to `pwsh.exe`. |
| `BCDOCKYARD_MODULE_PATH` | `<exe dir>\ps` | Folder containing `BcDockyard.psd1` and the runner. |
| `BCDOCKYARD_DEFAULT_TENANT` | `default` | Used when `tenant` is omitted. |
| `BCDOCKYARD_TIMEOUT_SECONDS` | `120` | Synchronous tool timeout. |
| `BCDOCKYARD_JOB_TIMEOUT_SECONDS` | `1800` | Job timeout. |
| `BCDOCKYARD_MAX_PARALLEL` | `2` | Max concurrent PowerShell processes. |
| `BCDOCKYARD_LOG_LEVEL` | `Information` | |

Validate at startup; fail fast with a clear stderr message if the module path or PowerShell executable is missing.

### 7.5 InputValidator

Same regexes as §6.3, plus ranges. Invalid input → tool error result with a precise message (which parameter, allowed format). Never spawn PowerShell for invalid input.

### 7.6 PowerShellRunner

`Task<PowerShellResult> RunAsync(string operation, IReadOnlyDictionary<string, object?> parameters, bool isReadOnly, TimeSpan timeout, CancellationToken ct)`

**Host selection (`PowerShellHostResolver`, run once at startup, result logged to stderr):**
1. Candidates: `BCDOCKYARD_PWSH_PATH` if set; otherwise `pwsh.exe` on `PATH` and `%ProgramFiles%\PowerShell\7\pwsh.exe`. Preview builds (`7-preview`, versions with a pre-release label) are never used. Pick the highest stable version found.
2. Check the version (`pwsh -NoProfile -Command $PSVersionTable.PSVersion.ToString()`); accept only ≥ 7.6.
3. Check BcContainerHelper loads in it (`Import-Module BcContainerHelper -DisableNameChecking`). If not → treat PowerShell 7 as unavailable.
4. Windows PowerShell 5.1 (`%WINDIR%\System32\WindowsPowerShell\v1.0\powershell.exe`) is always the fallback; verify BcContainerHelper loads there too. If neither host can load BcContainerHelper → startup error with a clear message.

**Per-call fallback (mode `auto` only):**
- **Read-only operations:** if PowerShell 7 returns a failure (result `ok:false`, runner crash, or missing result file) → retry **once** in Windows PowerShell 5.1; return the 5.1 result and add a warning `"fell back to Windows PowerShell 5.1: <first error line>"`.
- **State-changing operations: never retried automatically** (a retry could repeat a stop/restart/backup). Return the failure with hint: *"If this is a PowerShell 7 compatibility issue, set BCDOCKYARD_POWERSHELL=powershell and retry."*
- If an operation fell back **3 times in a row**, switch the session default to 5.1 for read-only calls and log a warning (avoids paying for two process starts on every call).
- Every result includes metadata `psHost` (`"pwsh 7.x.y"` / `"powershell 5.1"`) and `fellBack` (bool).

**Process execution:**

- `ProcessStartInfo`: resolved executable, **`ArgumentList`** (never a concatenated `Arguments` string): `-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File <runner> -ResultPath <tempfile>`; `UseShellExecute=false`, `CreateNoWindow=true`, redirect stdin/stdout/stderr, UTF-8 encodings.
- Temp file: `Path.Combine(Path.GetTempPath(), $"bcdockyard-{Guid.NewGuid():N}.json")`; delete in `finally`.
- Write request JSON (`{operation, parameters}`) to stdin, then close stdin.
- Read stdout/stderr asynchronously into a **bounded ring buffer** (last 200 lines, each line ≤ 500 chars); forward lines to `ILogger` at Debug.
- Acquire the global `SemaphoreSlim(BCDOCKYARD_MAX_PARALLEL)` before starting.
- Wait with `timeout` linked to `ct`. On timeout/cancel: `Process.Kill(entireProcessTree: true)`, return failure "timed out after N s" / "cancelled".
- Parse the result file into `PowerShellResult { bool Ok; JsonElement? Data; string? ErrorMessage; string? ErrorType; string? Hint; IReadOnlyList<string> LogTail }`.
- Missing/invalid result file → failure "PowerShell runner failed (exit code X)" + log tail.

### 7.7 ContainerLocks

`ConcurrentDictionary<string, SemaphoreSlim>` (case-insensitive). State-changing operations take the container's lock with `WaitAsync(0)`: if busy, return an error naming the running `jobId`. Read-only tools do not take the lock.

### 7.8 JobManager

- `JobInfo { string JobId; string Operation; string Container; string Status ("running"|"succeeded"|"failed"|"timedOut"|"cancelled"); DateTimeOffset StartedUtc; DateTimeOffset? FinishedUtc; double ElapsedSeconds; JsonElement? Result; string? Error; string? Hint; IReadOnlyList<string> LogTail (last 20 lines) }`.
- `StartJob(operation, container, parameters)`: validates, takes the container lock (released when the job ends), starts `Task.Run` with its own `CancellationTokenSource` (independent of the MCP request) and `BCDOCKYARD_JOB_TIMEOUT_SECONDS`.
- Keep at most 50 jobs; evict finished jobs older than 24 h. Jobs are in memory and lost when the server restarts (document this).
- On server shutdown (`IHostApplicationLifetime.ApplicationStopping`): cancel running jobs, kill child processes.

### 7.9 Tool implementation pattern

Each tool method:
1. Validate input (InputValidator).
2. Read-only: `await runner.RunAsync(...)` → on success return typed result / JSON; on failure throw the SDK's tool-error mechanism with `message + hint`.
3. State-changing: `jobManager.StartJob(...)` → return `{ jobId, status, container, operation, pollWith: "get_job_status" }`.
4. Never include stack traces in results. Include `hint` when available.
5. Cap any text payload at 64 KB with `truncated: true`.

---

## 8. Configuration and distribution (docs/configuration.md)

### 8.1 Build and install

Primary (.NET 11):
```powershell
dotnet publish src/BcDockyard.Mcp -c Release -f net11.0 -r win-x64 --self-contained false -o C:\Tools\bc-dockyard
```
Fallback (.NET 10 runtime only):
```powershell
dotnet publish src/BcDockyard.Mcp -c Release -f net10.0 -r win-x64 --self-contained false -o C:\Tools\bc-dockyard
```
No-runtime option: add `--self-contained true` (larger output, no .NET runtime needed on the machine; recommended when the target runtime is uncertain).

The csproj copies `src/BcDockyard/**` to `ps\` in the output for both targets.

### 8.2 Register once through Copilot CLI (serves VS Code, CLI and the Copilot app)

```powershell
copilot mcp add bc-dockyard -- C:\Tools\bc-dockyard\BcDockyard.Mcp.exe
```

This writes `~/.copilot/mcp-config.json`, which all three clients read. Equivalent file content (use it to add `env` values):

```json
{
  "mcpServers": {
    "bc-dockyard": {
      "type": "stdio",
      "command": "C:\\Tools\\bc-dockyard\\BcDockyard.Mcp.exe",
      "args": [],
      "env": { "BCDOCKYARD_POWERSHELL": "auto" },
      "tools": ["*"]
    }
  }
}
```

Do **not** use `.vscode/mcp.json` (deprecated for Copilot and not read by Copilot CLI). In VS Code the Copilot harness must be active (default in current versions).

### 8.3 Approvals (document, do not rely on)

- Copilot CLI: `--allow-tool='bc-dockyard(list_containers)'` etc. for read-only tools; deny always wins (`--deny-tool`).
- VS Code: per-call approval with session/workspace options; annotations are hints only.
- Copilot app: Settings → Tool permissions (Ask every time / Assisted / Approve all).
- Recommendation in docs: never "approve all" for `stop_container` / `restart_container`.

### 8.4 Prerequisites (document)

Windows with Docker (Windows containers), BcContainerHelper 6.x, **PowerShell 7.6+ recommended** (Windows PowerShell 5.1 is the built-in fallback), **.NET 11 runtime** (or .NET 10 with the fallback build, or a self-contained build), Copilot CLI (for registration), and a one-time `Check-BcContainerHelperPermissions -Fix` (elevated) so the non-elevated server can use Docker and BcContainerHelper.

---

## 9. Testing

### 9.1 Pester (tests/BcDockyard.Tests), Pester ≥ 5.5, run on Windows PowerShell 5.1 **and** PowerShell 7

- Unit tests must **not** require BcContainerHelper or Docker: define stub functions for every BcContainerHelper cmdlet used (`Get-BcContainers`, `Get-BcContainerAppInfo`, `Remove-BcContainerSession`, `Get-CompanyInBcContainer`, `Get-BcContainerServerConfiguration`, `Invoke-ScriptInBcContainer`, `Start-BcContainer`, `Stop-BcContainer`, `Restart-BcContainer`, `Backup-BcContainerDatabases`, `Get-BcContainerIpAddress`) and `docker` (as a function), then `Mock` them.
- Cover:
  - parameter validation rejects bad names/tenants/ranges;
  - `Assert-BcDockyardContainer` rejects unknown and non-BC containers;
  - `Get-BcDockyardApp`: `-tenantSpecificProperties` passed, Microsoft filtered, stale-session retry happens exactly once;
  - `Format-BcDockyardEventMessage`: key lines extracted, `<ii>` stripped, truncation, fallback to first 6 lines (port the reference tests' cases);
  - `ConvertTo-BcDockyardSafeLabel` sanitizing;
  - backup: folder naming, failure when no `.bak` created;
  - API info: http/https, published port parsing (`docker port` output), host resolution fallback to IP;
  - dates serialized as ISO strings;
  - error hints for access-denied texts.
- Runner tests (`Runner.Tests.ps1`): spawn the runner as a child process with a stub module path or mocks: unknown operation → `ok:false`; unknown parameter → `ok:false`; exception → `ok:false` with type and message; success → `ok:true`; arrays with 0/1/n items remain JSON arrays; stdout noise does not affect the result file.
- Contract tests (`BcContainerHelper.Contract.Tests.ps1`, separate CI job with BcContainerHelper installed from PSGallery): parse the module AST, find every BcContainerHelper command invocation, assert the command exists in the installed module and accepts every named parameter used (including aliases). Also assert every command invoked by the module resolves (built-in, BcContainerHelper, module-internal, or `docker`).

### 9.2 xUnit (tests/BcDockyard.Mcp.Tests), Windows runner

- `InputValidatorTests`: valid/invalid names, tenants, ranges, labels.
- `PowerShellRunnerTests` using `Fixtures/fake-runner.ps1` (configured via `BCDOCKYARD_MODULE_PATH` to a fixture folder) that: echoes the request back; writes 1000 lines of noise to stdout/stderr; sleeps (timeout test); exits without writing a result file; writes invalid JSON. Assert: correct parsing, bounded log tail, timeout kills the process tree, cancellation works, temp file deleted.
- `PowerShellHostResolverTests`: version parsing; rejects < 7.6 and previews; picks highest stable; falls back to 5.1 when pwsh is missing or cannot load BcContainerHelper (inject a fake process launcher).
- `FallbackPolicyTests`: read-only failure on pwsh → one retry on 5.1 with warning; state-changing failure → no retry, hint returned; three consecutive fallbacks switch the read-only default; modes `pwsh` and `powershell` never fall back; results carry `psHost` and `fellBack`.
- `ContainerLocksTests`: second state-changing operation on the same container is rejected while the first runs; different containers run in parallel.
- `JobManagerTests`: status transitions (running → succeeded/failed/timedOut/cancelled), eviction policy, independence from the request token.
- `McpServerSmokeTests`: build the server, start it **over stdio with the SDK client**, `initialize`, `tools/list`:
  - exactly the 14 tool names from §5;
  - none of the excluded names from §5.3 (e.g. `remove_container`, `uninstall_apps`, `restore_database`, `delete_company`, `copy_company`, `publish_apps`, `import_license`, `run_command`);
  - annotations as specified (read-only tools `readOnlyHint=true`; stop/restart `destructiveHint=true`);
  - calling a tool with invalid input returns an error result without crashing the server;
  - the server writes nothing but JSON-RPC to stdout (connection stays healthy after a call that produces PowerShell noise; use the fake runner).

### 9.3 Manual checklist (docs/testing-checklist.md)

On a Windows machine with at least one test container:
1. Publish (§8.1), register (§8.2).
2. Copilot CLI: `/mcp` shows `bc-dockyard` connected; ask "list my BC containers"; ask for status, apps, companies, event log errors, API info, backups.
3. VS Code: agent mode tools picker lists `bc-dockyard` tools; repeat 2–3 prompts.
4. Copilot app: Customize → MCP → Installed shows `bc-dockyard`; local session ("This computer"); repeat a prompt.
5. Jobs: start a backup, poll `get_job_status` to `succeeded`; verify the `.bak` exists; `list_backups` shows it.
6. Stop and start a stopped test container; restart a running one; verify clients asked for approval.
7. Concurrency: start two backups on the same container → second is rejected with the first job id.
8. Non-elevated without permission fix → actionable hint returned.
9. Startup log (stderr / client MCP output) shows the selected PowerShell host; results show `psHost`.
10. `BCDOCKYARD_POWERSHELL=powershell` → repeat step 2 on 5.1. If PowerShell 7 is installed, `BCDOCKYARD_POWERSHELL=pwsh` → repeat step 2.
11. Run the .NET 10 fallback build once (§8.1) and repeat step 2.

---

## 10. CI (.github/workflows/ci.yml)

Triggers: `push` to `main` and `feature/**`, `pull_request`, `workflow_dispatch`. `permissions: contents: read`. Concurrency group per ref with cancel-in-progress. All jobs `runs-on: windows-latest`, `actions/checkout@v5`.

| Job | Steps |
|---|---|
| `powershell-static` | Parse all `.ps1/.psm1/.psd1` under `src/` and `tests/` with the PowerShell parser on 5.1 **and** 7; assert UTF-8 BOM; PSScriptAnalyzer on `src/BcDockyard` (errors fail, warnings annotated; exclude `PSAvoidUsingWriteHost` only if used). |
| `pester` (matrix: `powershell` = 5.1, `pwsh` = PowerShell 7.6.x installed explicitly by `.github/actions/setup-pwsh76`; fail the job if `pwsh` < 7.6 or a preview; the same setup applies to every `pwsh` job) | Install Pester ≥ 5.5 (`-SkipPublisherCheck`); run `tests/BcDockyard.Tests` excluding the contract file; JUnit results uploaded. |
| `contract` (matrix: `powershell`, `pwsh`) | Install Pester + BcContainerHelper; run the contract tests in both hosts. |
| `dotnet` (matrix: `net11.0`, `net10.0`) | `actions/setup-dotnet@v5` installing both `11.0.x` and `10.0.x` (multi-line `dotnet-version`); `dotnet restore`, `dotnet build -c Release` (warnings as errors), `dotnet test -c Release -f <tfm>` (includes smoke tests); `dotnet publish -f <tfm>` and verify the `ps\` folder is present in output. |

---

## 11. Implementation phases

Each phase ends with green local tests and green CI.

| Phase | Deliverables | Acceptance criteria |
|---|---|---|
| **0. Setup & verification** | Repo skeleton (§3), `global.json`, `.gitattributes`, `.editorconfig`, `Directory.Build.props` (`TargetFrameworks` net11.0;net10.0), solution, empty projects, CI skeleton; `docs/decisions.md` with verified SDK 2.4.1 API names, net11/net10 compatibility and PowerShell 7.6/7.7 status (§7.2). | CI runs on both target frameworks (empty test suites pass); decisions documented with links. |
| **1. PowerShell module** | `BcDockyard` functions + helpers (§6.1–6.3) ported from the reference. | Pester unit tests green on 5.1 and 7; PSScriptAnalyzer clean of errors; contract tests green. |
| **2. Runner** | `Invoke-BcDockyardOperation.ps1` (§6.4). | Runner tests green; manual run with stdin JSON works. |
| **3. Server core** | Program, options, validator, PowerShellHostResolver, PowerShellRunner (with fallback policy), ContainerLocks, JobManager. | xUnit tests for these green on net11.0 and net10.0. Every tool failure (validation, PowerShell error, timeout) surfaces as a tool result with `isError = true`, message and hint, proven by the stdio smoke test. |
| **4. Read-only tools** | Tools from §5.1. | Smoke test lists them with correct annotations; manual check on a real container (if available). |
| **5. Job tools** | Tools from §5.2 + `get_job_status`, `list_jobs`. | Smoke test asserts the full 14-tool set and excluded names; job tests green. |
| **6. Docs & release** | `README.md` (what, prerequisites, install, register via Copilot CLI, tool list, safety model, PowerShell/.NET fallback behaviour, limitations), `docs/configuration.md`, `docs/tools.md`, `docs/testing-checklist.md`; publish instructions. | Docs match behaviour; checklist executed or explicitly marked pending. |

---

## 12. Definition of done

- 14 tools exactly as specified; no excluded operation reachable by any path.
- No stdout writes outside the SDK; PowerShell runs only as a child process with result-file data channel.
- All inputs validated in C# and PowerShell; only allowlisted operations run.
- Unit, runner, contract, xUnit and smoke tests green in CI on **net11.0 and net10.0**, and on **PowerShell 7.6+ and Windows PowerShell 5.1**.
- Default run uses the newest PowerShell 7 (≥ 7.6) and falls back to 5.1 per §7.6; every result reports `psHost` and `fellBack`.
- Works when the calling environment has strict mode enabled, when BcContainerHelper prints heavily, and when an operation exceeds the client timeout (jobs).
- README and docs complete; registration via `copilot mcp add` documented as the single setup step for VS Code, CLI and the Copilot app; `~/.copilot/mcp-config.json` example verified against the published output layout.
- `reference/Admin.Containers.AsMenu.ps1` unchanged.
