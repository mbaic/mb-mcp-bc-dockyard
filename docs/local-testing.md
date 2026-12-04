# Testing a build on your machine

How to install a CI-built `bc-dockyard` package locally, register it with Copilot and try the tools. Status: the read-only tools (Phase 4) and `restart_container`, `stop_container`, `get_job_status`, `list_jobs` (Phase 5) exist, the app tools arrive with Phase 6. Optional: `BCDOCKYARD_DOCKER_PATH` (absolute path to docker.exe) if docker is not on `PATH`; without docker the early container check is skipped.

## Prerequisites

- Windows with Docker (Windows containers) and at least one BC container, BcContainerHelper 6.x.
- PowerShell 7.6 or later (recommended) or Windows PowerShell 5.1.
- The .NET SDK 10 or 11 (for `dotnet tool install`).
- Copilot CLI (for `copilot mcp add`).
- Once, in an **elevated** PowerShell, so the non-elevated server can use Docker and BcContainerHelper: `Check-BcContainerHelperPermissions -Fix`.

## 1. Get the package

Every CI run of the `dotnet (net11.0)` job uploads the tool package as the artifact **bc-dockyard-tool-package** (kept 30 days). Take the newest successful run on `main`.

With the GitHub CLI:

```powershell
$dir = Join-Path $env:TEMP 'bc-dockyard-pkg'
Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
gh run list -R mbaic/mb-mcp-bc-dockyard --branch main --workflow CI --status success --limit 1 --json databaseId --jq '.[0].databaseId' | ForEach-Object { gh run download $_ -R mbaic/mb-mcp-bc-dockyard -n bc-dockyard-tool-package -D $dir }
Get-ChildItem $dir
```

Or in the browser: repository, Actions, the CI run, Artifacts, download and unzip `bc-dockyard-tool-package` into a folder (for example `C:\Temp\bc-dockyard-pkg`). The folder must contain `BcDockyard.Mcp.0.1.0-preview.1.nupkg`.

## 2. Install

The version is a preview, so name it or pass `--prerelease`:

```powershell
dotnet tool install -g BcDockyard.Mcp --add-source $dir --prerelease
Get-Command bc-dockyard   # should resolve; the server has no CLI, it only speaks MCP over stdio
```

Update to a newer download: `dotnet tool update -g BcDockyard.Mcp --add-source $dir --prerelease`. Remove: `dotnet tool uninstall -g BcDockyard.Mcp`.

If `bc-dockyard` is not found, restart the terminal (the tool folder `%USERPROFILE%\.dotnet\tools` is added to `PATH` on first use) or use the absolute path `%USERPROFILE%\.dotnet\tools\bc-dockyard.exe`.

## 3. Register once (VS Code, Copilot CLI and the Copilot app share it)

```powershell
copilot mcp add bc-dockyard -- bc-dockyard
```

This writes `~/.copilot/mcp-config.json`. To set options, edit the entry (see plan section 8.2):

```json
{
  "mcpServers": {
    "bc-dockyard": {
      "type": "stdio",
      "command": "bc-dockyard",
      "args": [],
      "env": { "BCDOCKYARD_POWERSHELL": "auto" },
      "tools": ["*"]
    }
  }
}
```

Restart VS Code or the Copilot CLI session afterwards. In VS Code the Copilot harness must be active.

## 4. Read-only test prompts

The first tool call after start waits a few seconds: the server checks PowerShell and loads BcContainerHelper once. Server logs go to stderr (the client's MCP output); set `BCDOCKYARD_LOG_LEVEL=Debug` for more.

Copilot CLI: `/mcp` should show `bc-dockyard` connected. Then, one prompt at a time:

1. "List my BC containers." Expect `list_containers`, a numbered list, `psHost` showing the PowerShell used.
2. "Show the status of bcdev" (use one of your container names). The agent must still call `list_containers`, show the numbered list and ask which container(s) to use. Answer for example "2". Expect state, BC version, ports and, for a running container, CPU and memory. **Note which prompt style your client showed**: a selection form from the server (elicitation) or the agent asking in chat. This is the per-client result that `docs/decisions.md` waits for (VS Code, Copilot CLI, Copilot app).
3. Answer "2 and 3" to a multi-container question: expect one result per container.
4. "Show the apps of bcdev" and "Show event log errors of bcdev" (answer with the number).
5. "How do I reach the API of bcdev?" Expect protocol, port, host and endpoint URLs; no credentials are asked or used.
6. "Logs of all containers" or "last 50 log lines of 1 and 2". Expect one text block per container, with secrets masked.
7. Selection rule: say "get status of bcdev" with a container name you typed yourself. The agent must still list and ask. If it passes a wrong number in the answer, the call fails with an error that names the mismatch.
8. Fallback: set `BCDOCKYARD_POWERSHELL=powershell` in the config, restart, repeat prompt 2 (Windows PowerShell 5.1). With PowerShell 7 installed, also try `pwsh`.

What to report back: which prompts failed, the exact error text, the `psHost` value, and for prompt 2 which selection style appeared in each client.

## Troubleshooting

| Symptom | Likely cause |
|---|---|
| Error "No usable PowerShell host" | BcContainerHelper does not load in PowerShell 7.6+ or 5.1. Run `Import-Module BcContainerHelper` in both and fix what it reports. |
| Access denied or Docker errors | Run `Check-BcContainerHelperPermissions -Fix` once, elevated. |
| `bc-dockyard` not found | Restart the client or use the absolute shim path (step 2). |
| Rate limit error | More than 30 tool calls in a minute; wait or set `BCDOCKYARD_RATE_LIMIT_PER_MINUTE`. |
| Selection error | Call `list_containers` again: the list is valid for 10 minutes. |
