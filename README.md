# bc-dockyard

A local [MCP](https://modelcontextprotocol.io) server that lets GitHub Copilot agents inspect and operate **local Business Central Docker containers** through [BcContainerHelper](https://github.com/microsoft/navcontainerhelper), with a fixed set of 14 tools instead of a shell.

> **Status:** pre-release (`0.1.0-preview.1`). Verified on a live BC 29.1 container in VS Code: read-only tools, `restart_container`, the selection form, the audit log. Still open: app install/uninstall, `stop_container`, Copilot CLI and app (`docs/testing-checklist.md`). Personal project and showcase, not a supported product.

## Why

Docker access on Windows is effectively administrator access, and an agent with a terminal improvises docker and BcContainerHelper commands with your full rights. bc-dockyard gives the agent an allowlist of 14 operations and nothing else: no code, scripts or free-form commands, a preview before every app change, a container choice made by the user, and an audit log.

Most useful for: status, logs and service tier errors across containers, and installing apps from a folder in dependency order after one confirmation. Little value for: restart and stop (as quick by hand), and your own AL app (the AL extension publishes it with F5). Out of scope: BC online, remote servers, builds without containers.

## Architecture

![Architecture: Copilot agent to bc-dockyard to Windows PowerShell 5.1 to BcContainerHelper and local BC containers](docs/images/architecture.svg)

- **No AL code, no BC API calls, no credentials.** It works on the Docker containers below Business Central. `get_api_access_info` only reports endpoints.
- **MCP server (C#, .NET 10), stdio only.** Owns selection checks, plans, limits, secret redaction, audit log, jobs.
- **PowerShell child process (Windows PowerShell 5.1).** Fixed operations from a script folder shipped with the server; parameters are validated values, never code.
- **BcContainerHelper and Docker:** installed and updated by you.
- **Agent Skill (optional):** `skills/bc-dockyard/SKILL.md` maps requests to tools.

| Pattern | Tools | Behaviour |
|---|---|---|
| Read-only | `list_containers`, `get_container_status`, `get_container_logs`, `get_event_log_errors`, `get_api_access_info`, `list_apps`, `get_job_status`, `list_jobs` | Change nothing. Names or `all` are checked against live containers. Output is untrusted data. |
| Preview | `preview_install_apps`, `preview_uninstall_apps` | Change nothing. Return a plan: `planId`, per-app actions, blocked items with reasons. |
| Approval, then apply | `install_apps`, `uninstall_apps` | Only the `planId`. Single use, valid 10 minutes, re-checked at apply. One confirmation, in a form or in chat. |
| Direct write | `restart_container`, `stop_container` | One container per call, chosen by the user. Interrupts BC sessions. |

Every change needs a `selectionId` from `list_containers` and is written to the audit log first (no log, no job). Details: `docs/tools.md`, `docs/security.md`, `docs/decisions.md`.

**Not available, not even as stubs:** removing or creating containers, database and backup operations, license changes, arbitrary commands, deleting app data.

## Demo

Real captures: VS Code 1.149 (Copilot harness), BC 29.1 container `bc29`.

**Read-only questions need no list when you name the container.**

![VS Code chat: List my BC containers, answered by list_containers](docs/images/demo-list-containers.png)

![VS Code chat: How do I reach the API of bc29, answered by get_api_access_info](docs/images/demo-api-access-info.png)

**Changes ask you to pick the container once** (a form, or the agent's list in a client without forms), even if you named it. A restart longer than 20 s returns a job that the agent follows with `get_job_status`.

![VS Code chat: the single container selection form for Restart bc29](docs/images/vscode-mcp-bc-dockyard-demo-restart-succeeded-2.png)

![VS Code chat: Restart bc29 finished after job polling](docs/images/vscode-mcp-bc-dockyard-demo-restart-succeeded-4.png)

**Install and uninstall:** preview, one confirmation (form or chat), apply. Not yet captured on a real container.

Try it after install and registration:

1. "Show me my containers."
2. "Show status and the last service tier errors of bcdev."
3. "Restart bcdev." You must be asked to pick the container exactly once.
4. "Install the apps from C:\Apps\MyApp." Read the preview, confirm, check `list_apps`.

## Limits

- **Elevation:** refuses to start elevated (exit code 3). Start VS Code and terminals normally. Azure Windows VMs with the built-in Administrator, or standalone Docker Engine: `docs/bccontainerhelper.md`, "Troubleshooting on Azure VMs and standalone Docker Engine".
- **Docker access is administrator-equivalent.** `Check-BcContainerHelperPermissions -Fix` grants it to your account: development machines only.
- **Container output is untrusted** (prompt injection possible). It is marked, limited and redacted. Pre-approve only read-only and preview tools; never "approve all" for `restart_container`, `stop_container`, `install_apps`, `uninstall_apps`.
- **Upgrades cannot be undone.** App data is never deleted; Microsoft apps are never uninstalled.
- **Constrained Language Mode** (App Control for Business, Smart App Control): bc-dockyard reports it and does not run. No signed binaries yet.
- One user, one Windows machine, one container per change, no telemetry, no settings UI.
- No legal or compliance claims; review `docs/security.md` against your policy.

Next: finish the real-container test, release `v0.1.0`. Deferred: `setup`/`check`/`uninstall` subcommands, code signing, a plugin package.

## Before you start

- Windows with Docker (Windows containers) and a BC container made with BcContainerHelper 6.x, installed in **Windows PowerShell 5.1** (`docs/bccontainerhelper.md`).
- Once, in an **elevated** PowerShell: `Check-BcContainerHelperPermissions -Fix`.
- .NET SDK 10+ and Git for the install below, or the self-contained zip.

## Install

Use a **normal (non-elevated)** PowerShell. Build from source until a release exists; from a release, use its folder as the `--add-source` and skip the first three lines (verify `SHA256SUMS.txt`).

```powershell
git clone https://github.com/mbaic/mb-mcp-bc-dockyard.git C:\src\mb-mcp-bc-dockyard
cd C:\src\mb-mcp-bc-dockyard
dotnet pack src/BcDockyard.Mcp -c Release -o C:\Temp\bc-dockyard-pkg
dotnet tool install -g BcDockyard.Mcp --add-source C:\Temp\bc-dockyard-pkg --prerelease
```

`dotnet pack` fails with `NU1100`: see `docs/testing-checklist.md`, step 1.

<details>
<summary>Without a .NET SDK (self-contained zip)</summary>

Run `Unblock-File` on `bc-dockyard-win-x64.zip`, unzip it (for example to `%LOCALAPPDATA%\Programs\bc-dockyard`) and use `BcDockyard.Mcp.exe` with its full path instead of `bc-dockyard` below. The skill is in the zip as `skills\bc-dockyard`.

</details>

## Agent Skill (recommended)

The tool package carries the skill; copy it into the Copilot skills folder (VS Code, Copilot CLI and app). Run this after every install and update, or the agent keeps the old instructions.

```powershell
$skill = Get-ChildItem "$env:USERPROFILE\.dotnet\tools\.store\bcdockyard.mcp\*\bcdockyard.mcp\*\tools\net10.0\any\skills\bc-dockyard" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
New-Item -ItemType Directory -Force "$env:USERPROFILE\.copilot\skills" | Out-Null
Copy-Item $skill.FullName "$env:USERPROFILE\.copilot\skills" -Recurse -Force
```

Claude Code (optional): copy the same folder to `%USERPROFILE%\.claude\skills`. Copilot CLI: `copilot skill add <folder>`, check with `/skills info bc-dockyard`. VS Code loads the skill on its own for BC container prompts.

## Register once

**Copilot CLI** (also read by the Copilot app): `copilot mcp add bc-dockyard -- bc-dockyard`, check with `copilot mcp list`.

**VS Code only** (no Copilot CLI): VS Code reads `~/.copilot/mcp-config.json` (or `$COPILOT_HOME/mcp-config.json`) directly, no `mcp.json` entry. This creates the file unless one exists (UTF-8 without BOM; Windows PowerShell 5.1 `Set-Content -Encoding UTF8` would add a BOM). Options go into `env` (`docs/configuration.md`).

```powershell
$cfg = "$env:USERPROFILE\.copilot\mcp-config.json"
if (Test-Path $cfg) { Write-Warning "$cfg exists: add the bc-dockyard entry by hand." } else {
  New-Item -ItemType Directory -Force (Split-Path $cfg) | Out-Null
  $json = '{"mcpServers":{"bc-dockyard":{"type":"local","command":"bc-dockyard","args":[],"env":{},"tools":["*"]}}}'
  [IO.File]::WriteAllText($cfg, $json, (New-Object Text.UTF8Encoding $false))
}
```

Confirmed on VS Code 1.149 under *Chat: Open Customizations*, *MCP Servers*, *User*. Do not also add the server to `mcp.json` or `.vscode/mcp.json` (deprecated `servers` format, may list it twice).

![VS Code Customizations, MCP Servers: bc-dockyard listed from ~/.copilot/mcp-config.json](docs/images/vscode-mcp-servers-list.png)

Register globally only: a workspace file comes with the repository and could redefine what runs. Before opening an untrusted repository with an agent, check it for `.vscode/mcp.json` and a workspace-root `.mcp.json` (read when the experimental `chat.mcp.workspaceRootConfig.enabled` is on).

## Verify

```powershell
"Elevated: " + [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole("Administrator")
"Tool:     " + (Get-Command bc-dockyard).Source
"Config:   " + (Test-Path "$env:USERPROFILE\.copilot\mcp-config.json")
"Skill:    " + (Test-Path "$env:USERPROFILE\.copilot\skills\bc-dockyard\SKILL.md")
docker ps --format "{{.Names}}  {{.Status}}"
```

Expected: `Elevated: False`, a path, `True`, `True`, and your container. If `Get-Command` fails right after the first `dotnet tool install`, open a new PowerShell window so `PATH` reloads. Then start (or restart) the client.

## Update and uninstall

- **Update.** Close VS Code and the Copilot CLI first (a running server locks its files). A new commit keeps the version `0.1.0-preview.1` and `dotnet tool update` does not reinstall the same version, so uninstall first. `~/.copilot/mcp-config.json` stays; no re-registration.

  ```powershell
  cd C:\src\mb-mcp-bc-dockyard; git pull
  Remove-Item C:\Temp\bc-dockyard-pkg\*.nupkg -ErrorAction SilentlyContinue
  dotnet pack src/BcDockyard.Mcp -c Release -o C:\Temp\bc-dockyard-pkg
  dotnet tool uninstall -g BcDockyard.Mcp
  dotnet tool install -g BcDockyard.Mcp --add-source C:\Temp\bc-dockyard-pkg --prerelease
  $skill = Get-ChildItem "$env:USERPROFILE\.dotnet\tools\.store\bcdockyard.mcp\*\bcdockyard.mcp\*\tools\net10.0\any\skills\bc-dockyard" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
  Copy-Item $skill.FullName "$env:USERPROFILE\.copilot\skills" -Recurse -Force
  ```

  Then start the client. From a release: `dotnet tool update -g BcDockyard.Mcp --prerelease --add-source <folder with the new nupkg>` (zip: unzip over the old folder).
- **Uninstall.** Close the client, then:

  ```powershell
  dotnet tool uninstall -g BcDockyard.Mcp   # zip install: delete its folder instead
  Remove-Item "$env:USERPROFILE\.copilot\skills\bc-dockyard", "$env:USERPROFILE\.claude\skills\bc-dockyard", "$env:LOCALAPPDATA\bc-dockyard", "$env:TEMP\bc-dockyard" -Recurse -Force -ErrorAction SilentlyContinue
  ```

  Remove the `bc-dockyard` entry from `mcp-config.json` or run `copilot mcp remove bc-dockyard`. Optionally revoke the permissions from `Check-BcContainerHelperPermissions -Fix`.

## Repository

| Path | Content |
|---|---|
| `src/BcDockyard.Mcp/` | C# MCP server |
| `src/BcDockyard/` | PowerShell module and operation scripts |
| `skills/bc-dockyard/` | Agent Skill |
| `tests/` | xUnit (C#) and Pester (Windows PowerShell 5.1) tests |
| `docs/` | requirements, decisions, tools, security, configuration, bccontainerhelper, testing-checklist, release-checklist, `images/` |
| `reference/` | Read-only reference menu script the logic was ported from |
| `.github/` | CI, CodeQL, contract-drift, release workflows |

Development: `dotnet build`, `dotnet test`, Pester under `tests/`; release steps `docs/release-checklist.md`; security reports `SECURITY.md`. The images are real VS Code captures except the architecture diagram.

## License

MIT, see [LICENSE](LICENSE).
