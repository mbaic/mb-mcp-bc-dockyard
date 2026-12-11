# BcContainerHelper: install, update, revert

bc-dockyard never installs, updates or removes PowerShell modules: that downloads code which then runs with your rights, so it stays your decision. The server uses **Windows PowerShell 5.1** only (D59), so BcContainerHelper has to be installed for it.

bc-dockyard is tested with one version, pinned in `.github/pins.psd1` (currently **6.1.21**). At startup the server logs the loaded version to stderr and warns when it differs. A newer version often works; if calls fail after an update, go back to the tested one.

## Install or switch to a version

In **Windows PowerShell as administrator** (not `pwsh`). The script stops at the first error, so a failed step never reaches the removal step, and it refuses to run without a version:

```powershell
$ErrorActionPreference = 'Stop'
$keep = '6.1.21'   # the tested version; or the newest: (Find-Module BcContainerHelper -Repository PSGallery).Version
if (-not $keep) { throw 'No version given; nothing was changed.' }
Install-Module BcContainerHelper -RequiredVersion $keep -Scope AllUsers -Force
# Remove every other installed version (also copies in your user profile that would shadow the shared one)
Get-InstalledModule BcContainerHelper -AllVersions | Where-Object { "$($_.Version)" -ne $keep } | Uninstall-Module -Force
# What will bc-dockyard load?
(Import-Module BcContainerHelper -PassThru).Version
```

Close other PowerShell windows that use BcContainerHelper first (a loaded version cannot be removed). bc-dockyard needs no restart for this.

If an old version is still listed by `Get-Module BcContainerHelper -ListAvailable`, it was not installed with `Install-Module` (copied by hand, or installed by another tool). Remove that folder yourself in Explorer; bc-dockyard does not offer a script for it, because a recursive delete under `Program Files` has no safe default.

## Permissions

`Check-BcContainerHelperPermissions -Fix` (elevated, once) lets your normal account use Docker. According to the BcContainerHelper documentation it grants:

- Full Control on `C:\ProgramData\BcContainerHelper`.
- Modify on `C:\Windows\System32\drivers\etc\hosts` (only needed for containers created with `-updateHosts`).
- Full Control on the Docker engine pipe.

By default only administrators may use that pipe, and Docker access is effectively administrator access on this machine (a container can mount any host path). The hosts-file grant also lets any process of your account change name resolution for the whole machine. Do this only on a machine you use for development. The documented alternative for Docker is membership of the `docker-users` group (Docker Desktop) or the `group` setting in `daemon.json`; it persists and is easy to revoke.

To revoke: in an elevated prompt run `icacls C:\Windows\System32\drivers\etc\hosts /remove "%USERNAME%"`, and leave the `docker-users` group or undo the pipe permission in your Docker configuration.

## Troubleshooting on Azure VMs and standalone Docker Engine

Found on an Azure Windows 11 VM with a standalone Docker Engine (not Docker Desktop):

- **bc-dockyard exits with code 3 although the client was started normally.** The built-in Administrator account (SID ends in `-500`, also the local admin Azure creates at provisioning) runs elevated by default. Check with `whoami /user` and `[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole("Administrator")`. Either use a standard (non `-500`) local account, or turn on Admin Approval Mode for the built-in Administrator and reboot: in `HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System` set `EnableLUA` = 1, `ConsentPromptBehaviorAdmin` = 5 and `FilterAdministratorToken` = 1 (elevated PowerShell, machine-wide setting: your decision, not bc-dockyard's).
- **`docker ps` says `permission denied` on `npipe:////./pipe/docker_engine` in a normal shell, although `Check-BcContainerHelperPermissions -Fix` was run.** Add `{"group": "Users"}` (or a dedicated local group) to `C:\ProgramData\Docker\config\daemon.json` and run `Restart-Service docker` in an elevated shell. This lets every member of that group use Docker, which equals administrator rights: use a dedicated group where others share the machine.

## Telemetry

bc-dockyard sends no telemetry. BcContainerHelper has its own telemetry settings (`BcContainerHelper.config.json`, `MicrosoftTelemetryConnectionString`); every BcContainerHelper call the server makes follows them.
