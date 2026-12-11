# Tools

14 tools. Container tools take `selectionId` from `list_containers` plus container name(s) from that list (or `all`). `list_containers` returns `selectBy`: `"chat"` means the agent shows the numbered list and asks the user; `"form"` (the client supports elicitation) means the server asks the user in a form, the agent must not also ask in chat and passes the container the user named (the form answer wins). Read-only tools (status, logs, event log, API info, apps) may also be called without `selectionId` when the user named the container(s) or asked for all: the names are then checked against the live container list (D53). Restart, stop and the previews always need a `selectionId`, and it works once: list again for the next container. A name that is not in the list, or no longer exists, is rejected. Every result starts with a readable summary; the JSON details are the last block. Container output is marked untrusted and secrets are redacted. Failures are `isError` results with a message and a hint.

| Tool | Parameters | Notes |
|---|---|---|
| `list_containers` | none | Numbered list with name and state, the `selectionId` (valid 10 minutes) and `selectBy`. Always first. |
| `get_container_status` | `selectionId` (optional, D53), `containers[]` or `all` | State, BC version, ports, CPU and memory when running. |
| `get_container_logs` | + `lines` (1-2000, default 100) | Last log lines, at most 64 KB per container. |
| `get_event_log_errors` | + `count` (1-200, default 10) | Newest service tier error events. |
| `get_api_access_info` | `selectionId` (optional, D53), one `container`, `tenant` | Protocol, port, host, endpoints. No credentials are asked or used. |
| `list_apps` | `selectionId` (optional, D53), `containers[]` or `all`, `tenant`, `excludeMicrosoft` (default true) | Id, name, publisher, version, installed, published. |
| `restart_container` | `selectionId` (required), `container` (one) | A stopped container is started. Interrupts BC sessions. |
| `stop_container` | `selectionId`, `container` (one) | An already stopped container is reported as such. |
| `get_job_status` | `jobId` | Per-container results of a job that did not finish within 20 s. Waits up to 20 s for a running job, so no pause between calls is needed. |
| `list_jobs` | none | Jobs of this server run, newest first. |
| `preview_uninstall_apps` | `selectionId`, one `container`, `appIds[]` (1-50 GUIDs), `tenant`, `unpublish` (default false) | Changes nothing. Microsoft apps and apps that others depend on are blocked with the reason. Returns `planId`, `confirmBy`, summary. |
| `uninstall_apps` | `planId` only | Applies the plan; stops at the first failure; app data is never deleted. |
| `preview_install_apps` | `selectionId`, one `container`, `folderPath` (absolute local path), `tenant`, `unpublishOld` (default true) | Changes nothing. Plans install, upgrade or skip per `.app`, in dependency order. Nothing to do: no `planId`. |
| `install_apps` | `planId` only | Applies the plan; stops at the first failure; upgrades cannot be undone. |

## Results

- Multi-container tools return one result per container. If some containers failed, `isError` is false and the JSON has `partialFailure: true` and `failedContainers`; the agent must report those failures. If all failed, `isError` is true.
- Job tools wait up to 20 s and return the finished job (`status`, per-container steps, `partiallySucceeded`); otherwise a `jobId`.
- A plan is single use and valid 10 minutes. Apply fails with "already used", "expired" or "State changed since preview" if the plan is reused, old or the container/files changed.

## Confirmation (`confirmBy`)

The preview result says how the user is asked, exactly once:

- `"form"`: the client supports elicitation. The agent shows the summary and calls the apply tool right away; the server shows a yes/no form. Decline = `cancelled`, nothing changes. If the form cannot be shown the plan switches to chat: the apply returns an error telling the agent to ask in chat, and the next apply call proceeds.
- `"chat"`: the agent asks the user in chat and calls the apply tool only after an explicit yes.
