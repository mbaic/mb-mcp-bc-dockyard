# Decisions and verified facts

Verified on 2026-12-04 (Phase 0). Sources are official docs, NuGet package metadata and the SDK repository at tag `v2.4.1`.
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

## .NET

- .NET 11 is GA (released November 2026), STS, supported until November 2028. .NET 10 is LTS, also until November 2028. Source: [Releases and support for .NET](https://learn.microsoft.com/dotnet/core/releases-and-support), [What's new in .NET 11](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/overview).
- Since .NET 10 the SDK creates `.slnx` by default; D5 uses it.

## PowerShell

Source: [PowerShell support lifecycle](https://learn.microsoft.com/powershell/scripting/install/powershell-support-lifecycle).

- 7.6 is the current LTS (7.6.6 at verification time), released 2026-03-18, supported until 2028-11-14, built on .NET 10.
- **7.7 is not GA**: only `7.7-preview.3` exists. It is never used (previews are excluded by the host resolver).
- 7.5 and 7.4 end support on 2026-11-10 (already past); minimum is 7.6.
- Windows PowerShell 5.1 is part of Windows and stays the fallback.

## Not yet verified (later phases)

- BcContainerHelper cmdlet parameters: covered by the contract tests in Phase 1.
- Copilot CLI `mcp add` output and `~/.copilot/mcp-config.json` layout: verified in Phase 6 against the published output.
