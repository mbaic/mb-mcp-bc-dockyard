# Testing checklist (manual, real container)

The one manual checklist. Automated tests (xUnit, Pester, contract, stdio smoke tests) run in CI; this list covers what only a real Docker + Business Central container can show. **No release tag is created until sections 1 to 5 pass.** Record results in the table at the end and report them back.

Tools covered: all 14 (see `docs/tools.md`). Optional setting: `BCDOCKYARD_DOCKER_PATH` (absolute path of an existing docker.exe; the server refuses to start otherwise). Without it the first docker.exe on `PATH` is used and logged to stderr.

## Prerequisites

- Windows with Docker (Windows containers) and at least one BC container, BcContainerHelper 6.x.
- Windows PowerShell 5.1 (the only supported host). Not elevated.
- The .NET SDK 10 or later (for `dotnet tool install`).
- Copilot CLI (for `copilot mcp add`).
- Once, in an **elevated** PowerShell, so the non-elevated server can use Docker and BcContainerHelper: `Check-BcContainerHelperPermissions -Fix`.

## 1. Get the package

Every CI run of the `dotnet` job uploads the tool package as the artifact **bc-dockyard-tool-package** (kept 30 days). Take the newest successful run on `main`.

With the GitHub CLI:

```powershell
$dir = Join-Path $env:TEMP 'bc-dockyard-pkg'
Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
gh run list -R mbaic/mb-mcp-bc-dockyard --branch main --workflow CI --status success --limit 1 --json databaseId --jq '.[0].databaseId' | ForEach-Object { gh run download $_ -R mbaic/mb-mcp-bc-dockyard -n bc-dockyard-tool-package -D $dir }
Get-ChildItem $dir
```

On a fresh Windows machine with a new .NET 10 SDK, `dotnet pack` can fail with `NU1100` because no `nuget.org` source is configured. Add it once: `dotnet nuget add source https://api.nuget.org/v3/index.json -n nuget.org`.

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

This writes `~/.copilot/mcp-config.json`. **Check and note the `type` value it wrote** (`copilot mcp get bc-dockyard`; the docs say `local`, D41). To set options, edit the entry (see `docs/configuration.md`):

```json
{
  "mcpServers": {
    "bc-dockyard": {
      "type": "local",
      "command": "bc-dockyard",
      "args": [],
      "env": {},
      "tools": ["*"]
    }
  }
}
```

Restart VS Code or the Copilot CLI session afterwards. In VS Code the Copilot harness must be active.

### 3b. Install the Agent Skill

```powershell
Copy-Item skills\bc-dockyard "$env:USERPROFILE\.copilot\skills\bc-dockyard" -Recurse -Force   # from a repository checkout, or the skills\bc-dockyard folder of the zip
```

Restart the Copilot CLI session, then `/skills info bc-dockyard` must show it. Note in the results table whether each client (CLI, VS Code, Copilot app) picked up the skill from `~/.copilot/skills` and whether an agent loads it for "restart bcdev" without being told. For Claude Code the folder is `%USERPROFILE%\.claude\skills\bc-dockyard`.

## 4. Read-only test prompts

The first tool call after start waits a few seconds: the server checks PowerShell and loads BcContainerHelper once. Server logs go to stderr (the client's MCP output); set `BCDOCKYARD_LOG_LEVEL=Debug` for more.

Copilot CLI: `/mcp` should show `bc-dockyard` connected. Then, one prompt at a time:

1. "List my BC containers." Expect `list_containers` and a numbered list as the first lines of the result (a readable summary first, JSON details after).
2. "Show the status of bcdev" (use one of your container names). Naming the container is enough for a read-only tool (D53): the agent may skip the list. If it shows the numbered list anyway, choose by number or name. Expect state, BC version, ports and, for a running container, CPU and memory. **Note which prompt style your client showed**: a selection form from the server (elicitation) or the agent asking in chat. This is the per-client result that `docs/decisions.md` waits for (VS Code, Copilot CLI, Copilot app).
3. Choose two containers: expect one result line per container at the top and details below. Make one fail (stop it, then ask for its CPU) to see `partialFailure`.
4. "Show the apps of bcdev" and "Show event log errors of bcdev" (choose by number).
5. "How do I reach the API of bcdev?" Expect protocol, port, host and endpoint URLs; no credentials are asked or used.
6. "Logs of all containers" or "last 50 log lines of 1 and 2". Expect one text block per container, with secrets masked.
7. Selection rule: say "get status of bcdev" with a container name you typed yourself. The agent must still list and ask. A container name that is not in the list it was shown is rejected with an error.
8. Elevation: start your client from an elevated shell once; the server must refuse to start with a clear message on stderr.

## 5. State-changing and app tool prompts (use a throw-away container)

These change the container. Use a disposable container and a small test app (a folder with one or two `.app` files you can lose).

1. "Restart bcdev" (choose by number or name). The call waits up to 20 s: a fast restart returns "Restart: succeeded" at once; a slower one returns a `jobId`, then ask "what is the job status?" (`get_job_status`) until `succeeded`. Note how many calls and questions this took.
2. "Stop bcdev", then again "Stop bcdev": the second job reports `action: none`. "Restart bcdev" starts it again.
3. "Preview installing the apps in C:\Apps\MyApp into bcdev" (choose by number or name). Expect a plan summary with `planId` and `confirmBy`, no change yet. Check that the agent shows the summary first.
4. Confirm **once** (D40). Note `confirmBy` in the preview result. With `form` the agent must call `install_apps` (with the `planId` only) right after showing the summary, and you get one yes/no form; the agent must not also ask in chat. With `chat` the agent asks you and applies only after your yes. Count the confirmations you were asked: it must be exactly one. Poll the job if it did not finish in 20 s; check `perApp`.
5. Run the same install preview again: every app is now skipped, so you get "Nothing to install" and no `planId`.
6. "Preview uninstalling <app id from list_apps> from bcdev". Pick an app that another installed app depends on: expect a blocked plan that names the dependents. Pick a leaf app: expect a plan, apply it, then `list_apps` (`isInstalled` false, `isPublished` still true unless you asked to unpublish).
7. Apply the same `planId` twice (ask the agent to repeat): the second call must fail with "already used". Wait 10 minutes and apply an old plan: "expired". Change the container between preview and apply (install an app by hand): "State changed since preview".

8. Decline test (`form` clients): preview an uninstall of a leaf app, apply, answer **No** in the form: expect `cancelled`, nothing changed, and a new preview is needed. In a `chat` client, answer "no" to the agent: it must not call the apply tool.
9. Audit log: `%LOCALAPPDATA%\bc-dockyard\audit\` contains start and finish entries for each restart, stop, install and uninstall, with the `planId`, and no secrets.

Report back the property names if `list_apps` shows wrong `isPublished` or dependency results: they are read in one file (`src/BcDockyard/Private/AppInfo.ps1`).

## Results to record

| Item | Result |
|---|---|
| `type` written by `copilot mcp add` | not tested via the CLI; `"type": "local"` written by hand to `~/.copilot/mcp-config.json` works in VS Code |
| VS Code lists and calls the server after only `copilot mcp add` (no `mcp.json` entry): *Chat: Open Customizations*, *MCP Servers*, one tool call (README, N7) | **PASS** (VS Code 1.149, 2026-12-10: listed under *User*, read-only and write tools worked) |
| Selection form shown (elicitation) or agent asked in chat: Copilot CLI | |
| same: VS Code (Copilot harness) | Before D63: both the agent's chat question and the form (double prompt, label `1 1. bc29`). Re-test after D63: one form, label `bc29`. |
| same: Copilot app | |
| `confirmBy` seen / confirmations asked (must be one): CLI, VS Code, app | |
| `isPublished`, `Dependencies[].AppId` correct in `list_apps` and the uninstall plan | `isInstalled`/`isPublished` PASS on BC 29.1 (103 installed, 38 published only). `Dependencies[].AppId` and the uninstall plan pending. |
| Restart/stop finished within the 20 s wait (calls and questions needed) | `restart_container` bc29: 78 s, so a `jobId` and `get_job_status` polling, result succeeded; audit lines `started` + `succeeded`. `stop_container` pending. |
| Skill loaded from `~/.copilot/skills`: CLI, VS Code, app (and Claude Code from `~/.claude/skills`) | VS Code PASS (loaded on its own). CLI, app, Claude Code pending. |
| Failed prompts with the exact error text | Exit code 3 on an Azure VM with the `-500` Administrator, then `permission denied` on the Docker pipe: both fixed, see `docs/bccontainerhelper.md`. |

## Troubleshooting

| Symptom | Likely cause |
|---|---|
| Error "No usable PowerShell host" | BcContainerHelper does not load in Windows PowerShell 5.1. Run `Import-Module BcContainerHelper` there and fix what it reports. |
| Access denied or Docker errors | Run `Check-BcContainerHelperPermissions -Fix` once, elevated. |
| `bc-dockyard` not found | Restart the client or use the absolute shim path (step 2). |
| Rate limit error | More than 30 tool calls in a minute; wait a minute. |
| Selection error | Call `list_containers` again: the list is valid for 10 minutes. |
| Apply says "State changed since preview" | The container or the `.app` files changed after the preview; preview again. |

## Checks added by D63 (real container)

- `Restart bc29` in VS Code: exactly one prompt (the form), option label `bc29`, no chat question first. Recapture the screenshot.
- After `dotnet tool install` of the new package, the skill exists at `%USERPROFILE%\.dotnet\tools\.store\bcdockyard.mcp\<version>\bcdockyard.mcp\<version>\tools\net10.0\any\skills\bc-dockyard\SKILL.md` and the README copy commands work.
- Copilot CLI (if it lacks elicitation): `list_containers` says `selectBy` and the agent asks in chat once.

## Checks added by D61 (real container)

- Put two builds of one app (for example 1.0.0.1 and 1.0.0.2) in a folder and preview the install: one upgrade to 1.0.0.2, 1.0.0.1 under skipped.
- Right after restarting the container, time `preview_install_apps` on the largest workspace folder (stderr at `BCDOCKYARD_LOG_LEVEL=Debug`) and record it in D61. Check the client's own tool-call timeout (Copilot CLI per-server `--timeout`, D41): it must be above 600 s, else the user gets no plan.
- Uninstall the test app, then preview "uninstall and unpublish" of the main app: expect a blocked plan. This also confirms `Dependencies[].AppId` is filled for published, not installed apps.

## Checks added by D62 (real container)

- Interrupted apply: start `install_apps` with a data upgrade that takes minutes, restart the MCP server while it runs. Expect the job to be `interrupted` (audit line `interrupted`), not `cancelled`. Then `docker exec <container> powershell "Get-Process"` and look for the BC script process, and check `list_apps` a minute later. Record in D62 whether the in-container work survives; if it always does, consider the deferred detach / lock hand-over.
- Stale reinstall: install an app, `uninstall_apps` without unpublish, rebuild with the same version and run `preview_install_apps`: expect a blocked plan that names the published version. Then `preview_uninstall_apps` with `unpublish = true` for the app (confirms an uninstalled-but-published app can be selected), apply it and preview the install again: expect a normal install.
- Slots: start two jobs on two containers (for example a restart and an install), then call `list_containers`: expect the list within 5 s.
