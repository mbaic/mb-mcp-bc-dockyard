# Decisions and verified facts

Verified on 2026-12-04 (Phase 0 and Phase 0.5). Sources are official docs, NuGet package metadata and the SDK repository at tag `v2.4.1`.
Phase 0 verification was done from a cloud sandbox without a .NET SDK. Anything about compiling or running on `net11.0`/`net10.0` is proven only by CI.

## Decisions

| # | Decision | Why |
|---|---|---|
| D1 | `ModelContextProtocol` **2.4.1**, pinned exactly. | 2.4.1 is the latest stable patch (NuGet lists 2.4.0 and 2.4.1). The plan's intent is "latest stable, pinned". |
| D2 | Minimum PowerShell 7 is **7.6** (LTS). 7.7 preview is never used. 7.4 and 7.5 are out of support since 2026-11-10. | See "PowerShell" below. |
| D3 | CI on Windows runners is the Phase 0 gate; no local run. | Sandbox has no .NET SDK. Manual checks happen later on the owner's machine. |
| D4 | Every tool sets `ReadOnly`, `Destructive`, `Idempotent` and `OpenWorld` explicitly (`OpenWorld = false` everywhere). A test asserts all four per tool. | SDK defaults are `Destructive = true`, `OpenWorld = true`, `ReadOnly = false`, `Idempotent = false`. `SdkAssumptionsTests` guards these defaults. |
| D5 | Solution file is `BcDockyard.slnx`. | Owner decision. The plan and CI use `.slnx`. |
| D6 | CI installs the latest stable PowerShell 7.6.x explicitly (`.github/actions/setup-pwsh76`) for all `pwsh` jobs and fails if `pwsh` < 7.6 or a preview. Windows PowerShell 5.1 is the other matrix leg. | The runner's bundled `pwsh` version is not guaranteed to be 7.6+. |
| D7 | **Error contract:** every tool failure (validation, PowerShell error, timeout) is returned as a tool result with `isError = true`, a clear message and the hint. Never a protocol error, never a server crash. Phase 3 acceptance criterion, proven by the stdio smoke test. | See "Error handling" below. Tools return the error result explicitly. |
| D8 | Tests use plain xunit asserts, not FluentAssertions. | FluentAssertions 8+ is commercially licensed. |
| D9 | `Microsoft.Extensions.Hosting` **10.0.15**, `xunit` 2.9.3, `xunit.runner.visualstudio` 3.1.5, `Microsoft.NET.Test.Sdk` 18.12.0. | Latest stable lines that support both `net10.0` and `net11.0`. The SDK itself depends on `Microsoft.Extensions.*` 10.0.14. |
| D10 | **Plan v2 (2026-12-04) is the scope:** 14 tools for menu items [1] [2] [3] [4] [E] [A] [7] [8] [9]; uninstall/install only via preview → apply with single-use, 10-minute, fingerprint-checked plans; app data never deleted; mandatory server-enforced container selection (`selectionId` + user choice); multi-container support for status, logs, event log, apps, restart, stop; §13 production-readiness controls. | Owner decision. Supersedes the Phase 0 plan (13 read-only/job tools, no destructive operations). Phase 0 code and CI are unaffected. |
| D11 | CodeQL, dependency review and GitHub secret scanning workflows are gated with `github.event.repository.private == false \|\| vars.ENABLE_GHAS == 'true'`. While the repo is private they are skipped. A free gitleaks full-history scan runs on every push/PR instead (always on). | These GitHub features need GitHub Advanced Security for private repositories. NuGet audit covers dependency vulnerabilities while private. |
| D12 | Standards followed (plan §13): MCP specification versions supported by SDK 2.4.1 (see below), [MCP security best practices](https://modelcontextprotocol.io/docs/tutorials/security/security_best_practices), [OWASP Top 10 for LLM Applications](https://owasp.org/www-project-top-10-for-large-language-model-applications/), [OWASP ASVS](https://owasp.org/www-project-application-security-verification-standard/), [OpenSSF Scorecard practices](https://scorecard.dev/). | Plan §13 asks for versions and links to be recorded. Exact controls are mapped in `docs/security.md`. |
| D13 | CI pins: every GitHub Action to a full commit SHA (version in a comment); Pester 6.2.0, PSScriptAnalyzer 1.25.0 and BcContainerHelper 6.1.21 to exact versions; gitleaks 8.30.1 with the SHA-256 from the release's official checksums file (values in `.github/pins.psd1`). The PowerShell 7.6.x installer is verified against the SHA-256 in the official release's `hashes.sha256`. A weekly report-only workflow runs the contract tests against the latest BcContainerHelper. | Owner decision (supply chain). Pester 6.2.0 satisfies the plan's "Pester ≥ 5.5" and is what CI already ran in Phase 0 on both PowerShell hosts. |
| D14 | NuGet lock files (`RestorePackagesWithLockFile`) generated on Windows by `generate-lockfiles.yml` (read-only; log + artifact), committed by hand, then CI uses `dotnet restore --locked-mode`. `RuntimeIdentifiers=win-x64` on the server project keeps `dotnet publish -r win-x64 --no-restore` consistent with the lock file. NuGet audit: `NuGetAuditMode=all`, `NuGetAuditLevel=high`, warnings as errors. | Owner decision. Dependabot keeps lock files updated. |
| D15 | CodeQL and dependency review live in their own workflow files with per-job least-privilege permissions (`security-events: write` only in the CodeQL job). | They need a schedule trigger and elevated permissions that must not widen `ci.yml`. |
| D16 | **Distribution as a .NET tool + NuGet `McpServer` package** (plan §8): `PackAsTool`, `ToolCommandName=bc-dockyard`, `PackageType=DotnetTool;McpServer`, `.mcp/server.json` and README in the package, `ps\` module folder inside `tools/<tfm>/any/`. Standard install `dotnet tool install -g BcDockyard.Mcp` (lands in `%USERPROFILE%\.dotnet\tools`, on `PATH`), register with `copilot mcp add bc-dockyard -- bc-dockyard`. Fallback without .NET SDK: self-contained release zip in `%LOCALAPPDATA%\Programs\bc-dockyard`. Data, logs and audit stay in `%LOCALAPPDATA%\bc-dockyard`. No fixed install folder is used anywhere in the plan or docs. | Owner decision. See "Packaging" below for the verified facts and open points. |
| D17 | **No pull requests** from Phase 1 on. Work on a branch, wait for green CI, squash to one commit, fast-forward `main`. `main` protection = required CI status checks, no force pushes, no deletions. CI also triggers on `claude/**` branches. | Owner decision (2026-12-04). Plan §4, §10, §13.7, `docs/security.md` and the release checklist updated. |
| D18 | Collection-returning module functions return **one array** (`, $array`) and callers never wrap function calls in `@(...)`. Plan §6.4 step 6 amended. | Owner rule: `@(f)` of a function that returns `,@()` yields a one-element array holding an empty array. Tests cover 0, 1 and n results. |
| D19 | Module code never passes a common parameter (`-ErrorAction`, ...) to any BcContainerHelper command, and every docker call goes through `Invoke-BcDockyardDocker` (plain `docker`, local `'Continue'`, `$LASTEXITCODE`). The docker separator is `;` (not `\|`). | Owner rules. `;` is not special to `cmd.exe`, so the same calls work through the `docker.cmd` fake used in the tests. |

## ModelContextProtocol 2.4.1 API (verified names)

Sources: package XML docs and nuspec from NuGet ([ModelContextProtocol 2.4.1](https://www.nuget.org/packages/ModelContextProtocol/2.4.1), [Core 2.4.1](https://www.nuget.org/packages/ModelContextProtocol.Core/2.4.1)), [getting-started.md](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.4.1/docs/concepts/getting-started.md), [tools.md](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.4.1/docs/concepts/tools/tools.md), [release notes v2.4.1](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v2.4.1). (The release notes page was not reachable from the sandbox; the version was chosen from NuGet and the tag contents.)

- **Hosting:** `Host.CreateApplicationBuilder(args)`, `builder.Services.AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly()`. Logging to stderr: `consoleLogOptions.LogToStandardErrorThreshold = LogLevel.Trace`. Matches the plan.
- **Tool attributes:** `[McpServerToolType]` on the class, `[McpServerTool]` on methods, `[Description]` for text. Matches the plan.
- **Annotations on `McpServerToolAttribute`:** `ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld`, `Title`, plus `Name`, `UseStructuredContent`, `OutputSchemaType`. Defaults: `ReadOnly=false`, `Destructive=true`, `Idempotent=false`, `OpenWorld=true`.
- **Structured output:** `UseStructuredContent = true` on the attribute populates `Tool.OutputSchema` and `CallToolResult.StructuredContent`.
- **Error handling** ([tools.md "Error handling"](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.4.1/docs/concepts/tools/tools.md)):
  - A thrown exception becomes `CallToolResult { IsError = true }`.
  - `McpProtocolException` is re-thrown as a JSON-RPC error (not a tool result). `OperationCanceledException` is re-thrown when cancellation was requested.
  - For other exceptions, the message is included only if the exception derives from `McpException`; otherwise the client gets a generic "An error occurred invoking '<tool>'."
  - Consequence (D7): do not rely on thrown exceptions for actionable errors. Return `CallToolResult { IsError = true, Content = [TextContentBlock(message + hint)] }` explicitly, and never throw `McpProtocolException` from tools.
- **Client for smoke tests:** `new StdioClientTransport(new StdioClientTransportOptions { Command = ..., Arguments = ..., EnvironmentVariables = ... })`, `await McpClient.CreateAsync(transport)`, `client.ListToolsAsync()`, `client.CallToolAsync(name, IReadOnlyDictionary<string, object?>)`; check `result.IsError`. `EnvironmentVariables` entries are applied on top of the inherited environment.
- **Target frameworks (NuGet nuspec):** `ModelContextProtocol` and `.Core` ship `net8.0`, `net9.0`, `net10.0` and `netstandard2.0` assets. There is **no `net11.0` asset**; a `net11.0` project consumes the `net10.0` asset. The SDK's own CI tests `net10.0`, `net9.0` and `net8.0`. Compatibility with `net11.0` is therefore proven by our own CI (restore, build, test on both TFMs).

## SDK facts relevant to plan v2 (checked in the v2.4.1 tag; per-client behaviour is verified in Phase 3)

- **MCP protocol versions supported:** `2024-11-05`, `2025-03-26`, `2025-06-18`, `2025-11-25` and `2026-07-28` (`McpProtocolVersions` in the SDK source). The `2026-07-28` revision removes the `initialize` handshake; the smoke tests must work against whichever version the client negotiates.
- **Server instructions:** `McpServerOptions.ServerInstructions` (string) carries the `instructions` text of plan §5.6.6.
- **Elicitation:** `McpServer.ElicitAsync(ElicitRequestParams)` (also a generic overload). It throws `InvalidOperationException` when the client does not advertise elicitation, so tools check the client capability first and fall back to `userChoice`. Form mode supports string/number/boolean and enum schemas: `UntitledSingleSelectEnumSchema`, `TitledSingleSelectEnumSchema`, `UntitledMultiSelectEnumSchema`, `TitledMultiSelectEnumSchema`. Whether VS Code, Copilot CLI and the Copilot app advertise it is **not yet verified** (Phase 3 acceptance).

## Packaging (verified 2026-12-04)

Sources: [MCP servers in NuGet packages](https://learn.microsoft.com/nuget/concepts/nuget-mcp), [Create a minimal MCP server using C# and publish to NuGet](https://learn.microsoft.com/dotnet/ai/quickstarts/build-mcp-server), [Set a NuGet package type](https://learn.microsoft.com/nuget/create-packages/set-package-type), [dotnet tool install](https://learn.microsoft.com/dotnet/core/tools/dotnet-tool-install), [How to manage .NET tools](https://learn.microsoft.com/dotnet/core/tools/global-tools), and the `Microsoft.McpServer.ProjectTemplates` 1.2.1 package (template csproj).

- `McpServer` is a known NuGet package type for MCP servers. It is **always accompanied by `DotnetTool`**, because a local MCP server is distributed as a .NET tool. The template csproj sets `PackAsTool=true` and `PackageType=McpServer`; this project sets `DotnetTool;McpServer` explicitly and CI asserts both types in the packed nuspec.
- The package carries `.mcp/server.json` (packed to `/.mcp/`; schema from the MCP Registry project; NuGet.org reads the first `packages` entry with `registryType` `nuget`) and a README (`PackageReadmeFile`).
- Microsoft's own client flow for NuGet MCP servers is `dnx <package>@<version> --yes` (ships with the .NET SDK 10+). The owner's decision for this project is the installed tool (`dotnet tool install -g`) with a stable command name; `dnx` remains possible later without package changes.
- Global tools install to `%USERPROFILE%\.dotnet\tools`, which the SDK adds to the user's `PATH` on first use; access is per user. Clients started before the `PATH` update, or that do not inherit it, need a restart or the absolute shim path (documented in plan §8.2).
- Runtime options for MCP server packages: framework-dependent, self-contained, or native AOT. Microsoft recommends self-contained when the runtime is uncertain; this project ships a **framework-dependent, RID-agnostic tool package** (`net11.0;net10.0`; the SDK picks a target framework on install, `--framework` can force one) and a **self-contained zip** for machines without the SDK. Native AOT is not used (PowerShell child process, reflection-based tool discovery).
- `RuntimeIdentifiers` (win-x64) is set only when not packing (`_IsPacking`), because with a RID list `dotnet pack` creates RID-specific tool packages (pointer package plus per-RID packages).
- **Open points** (decide or verify later): package id availability and publishing target (NuGet.org or a private feed) at release time; which target framework `dotnet tool install` selects on a machine with only the .NET 10 SDK (manual checklist step 12); whether Dependabot can keep the lock file's RID section current on its Linux runners.

## .NET

- .NET 11 is GA (released November 2026), STS, supported until November 2028. .NET 10 is LTS, also until November 2028. Source: [Releases and support for .NET](https://learn.microsoft.com/dotnet/core/releases-and-support), [What's new in .NET 11](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/overview).
- Since .NET 10 the SDK creates `.slnx` by default; D5 uses it.

## PowerShell

Source: [PowerShell support lifecycle](https://learn.microsoft.com/powershell/scripting/install/powershell-support-lifecycle).

- 7.6 is the current LTS (7.6.6 at verification time), released 2026-03-18, supported until 2028-11-14, built on .NET 10.
- **7.7 is not GA**: only `7.7-preview.3` exists. It is never used (previews are excluded by the host resolver).
- 7.5 and 7.4 end support on 2026-11-10 (already past); minimum is 7.6.
- Windows PowerShell 5.1 is part of Windows and stays the fallback.

## BcContainerHelper (Phase 1a, verified 2026-12-04)

Sources: BcContainerHelper source on GitHub (`microsoft/navcontainerhelper`, `main`: `AppHandling/Get-NavContainerAppInfo.ps1`, `ContainerInfo/Get-NavContainers.ps1`, `ContainerInfo/Get-NavContainerServerConfiguration.ps1`, `ContainerInfo/Get-NavContainerIpAddress.ps1`, `ContainerHandling/Restart-NavContainer.ps1`, `Stop-NavContainer.ps1`, `Remove-NavContainerSession.ps1`, `Invoke-ScriptInNavContainer.ps1`; the `Bc*` names are the function names, the `Nav*` names are aliases) and [Get-NAVAppInfo](https://learn.microsoft.com/powershell/module/microsoft.businesscentral.apps.management/get-navappinfo). The sandbox cannot download the PowerShell Gallery package, so **the pinned 6.1.21 is checked by the contract tests in CI**, not here; `main` may differ slightly from 6.1.21.

- `Get-BcContainerAppInfo -containerName -tenant -tenantSpecificProperties -sort -publishedOnly -installedOnly -symbolsOnly -appFilePath -useNewFormat`. It runs `Get-NAVAppInfo` in the container. With `-tenantSpecificProperties` the output has `IsInstalled`, `SyncState`, `ExtensionDataVersion`, `NeedsUpgrade` and `IsPublished` (Learn example output shows "Is Installed", "Sync State", "Is Published"); without it `IsInstalled` is not populated. The module reads `AppId`, `Name`, `Publisher`, `Version`, `IsInstalled`, `IsPublished`, `SyncState`. `AppId` is what BcContainerHelper itself uses for these objects; confirm on a real container (manual checklist).
- `Get-BcContainers [-includeLabels]` returns names; with `-includeLabels` it returns one object per container with lower-case properties `name, id, image, createdat, runningfor, size, status` plus every image label as a property (`version`, `country`, `platform`, ... as the reference script uses them). Containers are those with the docker label `nav`.
- `Get-BcContainerServerConfiguration -ContainerName` returns `ContainerName` plus every server `appSettings` key as a property (`ServerInstance`, `ApiServicesEnabled`, `ODataServicesEnabled`, `ODataServicesPort`, `ODataServicesSSLEnabled`, `DeveloperServicesPort`, `ClientServicesCredentialType`, `Multitenant`); values are strings.
- `Restart-BcContainer -containerName -renewBindings -timeout` (default 1800 s) also starts a stopped container; `Stop-BcContainer -containerName`; `Remove-BcContainerSession -containerName -killPsSessionProcess`; `Get-BcContainerIpAddress -containerName -networkName`.
- **Common parameters (measured by the contract job on BcContainerHelper 6.1.21, Windows PowerShell 5.1 and PowerShell 7.6, identical on both):** `Get-BcContainers` and `Get-BcContainerServerConfiguration` are plain functions (`CmdletBinding=False`) and do **not** accept `-ErrorAction`. `Get-BcContainerAppInfo`, `Invoke-ScriptInBcContainer`, `Get-BcContainerIpAddress`, `Restart-BcContainer`, `Stop-BcContainer` and `Remove-BcContainerSession` report `CmdletBinding=True` and do accept `-ErrorAction`. `Get-BcContainerAppInfo` and `Invoke-ScriptInBcContainer` have no `[CmdletBinding()]` in the source, but their `[Parameter]` attributes make PowerShell treat them as advanced functions. The module's rule is stricter than needed on purpose and is not relaxed: **no common parameter on any BcContainerHelper command**, enforced by a static unit test and by the contract tests.

## Not yet verified (later phases)

- BcContainerHelper cmdlet parameters of the pinned version: stubs and usage are checked by the contract tests in CI (Phase 1a).
- BcContainerHelper commands for uninstall/install (Phase 1b).
- Copilot CLI `mcp add` output and `~/.copilot/mcp-config.json` layout: verified in Phase 6 against the published output.
