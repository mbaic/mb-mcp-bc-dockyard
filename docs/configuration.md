# Configuration

All settings are optional environment variables, set in the `env` block of the server entry in `~/.copilot/mcp-config.json` (see the README; VS Code's Copilot harness reads the same file). An invalid value stops the server at startup with a message on stderr.

| Variable | Default | Meaning |
|---|---|---|
| `BCDOCKYARD_DOCKER_PATH` | first `docker.exe` on an absolute `PATH` entry | Absolute path of an existing `docker.exe`. Resolved once at startup, logged to stderr, and the only docker the server process itself starts (the early "does the container exist" check). Inside the PowerShell child, the module and BcContainerHelper call `docker` through `PATH`, as BcContainerHelper requires. If none is found the early check is skipped; the module still checks. |
| `BCDOCKYARD_JOB_TIMEOUT_SECONDS` | `1800` | Timeout of a job (restart, stop, install, uninstall); the job and its child processes are killed afterwards. |
| `BCDOCKYARD_LOG_LEVEL` | `Information` | `Trace`, `Debug`, `Information`, `Warning`, `Error`. Logs go to stderr only (the client's MCP output). |

Fixed on purpose (no setting; D60): the module folder (`ps\` next to the server), the data folder `%LOCALAPPDATA%\bc-dockyard` (audit log kept 30 days, and the container locks that every server instance must share), a 120 s timeout for read-only calls and 600 s for previews, at most 2 PowerShell processes at once, the host is Windows PowerShell 5.1 (`powershell.exe` from System32, Full Language mode only), one .NET target (net10.0), the server refuses to run elevated, tenant `default` unless a tool call names one, 30 tool calls per minute, a 20 s wait for job tools, 10-minute selection and plan lifetimes, result size caps (64 KB text, 1 MB result).

## Files the server uses

- Container locks: `%LOCALAPPDATA%\bc-dockyard\locks\` (one file per container; serializes jobs across server processes).
- Audit log: `%LOCALAPPDATA%\bc-dockyard\audit\` (one JSON line per state change; no secrets).
- Temporary request/result files for the PowerShell child: a per-user folder under the temp directory, restricted to your account and cleaned up.
- Client configuration: `~/.copilot/mcp-config.json` (written by `copilot mcp add`).
