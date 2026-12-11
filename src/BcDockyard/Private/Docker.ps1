# Docker helpers. Windows PowerShell 5.1 compatible.
# Rule: always call plain "docker" (never with an extension) so the command resolves through PATH like any
# other host command, and every call goes through Invoke-BcDockyardDocker.

function Invoke-BcDockyardDocker {
    <#
    .SYNOPSIS
        Runs docker with stderr captured, a locally scoped 'Continue' preference and an exit code check.
    .DESCRIPTION
        Windows PowerShell 5.1 turns native stderr output into terminating errors when
        $ErrorActionPreference is 'Stop' and stderr is redirected. The caller (runner) may use 'Stop',
        so this function sets 'Continue' for its own scope only, merges stderr with 2>&1 and decides
        success from $LASTEXITCODE alone.
        Returns Stdout, Stderr and Combined (both streams in arrival order) as separate string arrays.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string[]] $Arguments,
        [switch] $AllowFailure
    )

    # Scoped to this function; the caller's preference is untouched.
    $ErrorActionPreference = 'Continue'

    $dockerCommand = Get-Command -Name 'docker' -CommandType Application -ErrorAction SilentlyContinue
    if (-not $dockerCommand) {
        throw "docker was not found on PATH. Install and start Docker Desktop / the Docker engine, then try again."
    }

    $stdout = New-Object System.Collections.Generic.List[string]
    $stderr = New-Object System.Collections.Generic.List[string]
    $combined = New-Object System.Collections.Generic.List[string]

    & docker @Arguments 2>&1 | ForEach-Object {
        if ($_ -is [System.Management.Automation.ErrorRecord]) {
            $line = $_.ToString()
            $stderr.Add($line)
        }
        else {
            $line = "$_"
            $stdout.Add($line)
        }
        $combined.Add($line)
    }
    $exitCode = $LASTEXITCODE
    if ($null -eq $exitCode) { $exitCode = 0 }

    if ($exitCode -ne 0 -and -not $AllowFailure) {
        $detail = ($stderr.ToArray() -join ' ').Trim()
        if (-not $detail) { $detail = ($stdout.ToArray() -join ' ').Trim() }
        if ($detail.Length -gt 500) { $detail = $detail.Substring(0, 500) + '...' }
        throw ("docker {0} failed with exit code {1}: {2}" -f $Arguments[0], $exitCode, $detail)
    }

    [pscustomobject]@{
        ExitCode = $exitCode
        Stdout   = $stdout.ToArray()
        Stderr   = $stderr.ToArray()
        Combined = $combined.ToArray()
    }
}

function Get-BcDockyardDockerStateMap {
    # One read-only 'docker ps -a' call: name -> docker state ('running', 'exited', 'paused', ...).
    # The separator is ';' (not '|'): docker names cannot contain it, and it is not special to cmd.exe,
    # so the same call also works through the .cmd fake docker used in the tests.
    [CmdletBinding()]
    param()

    $result = Invoke-BcDockyardDocker -Arguments @('ps', '-a', '--format', '{{.Names}};{{.State}}')
    $map = @{}
    foreach ($line in $result.Stdout) {
        $parts = "$line".Trim().Split(';')
        if ($parts.Count -eq 2 -and $parts[0]) { $map[$parts[0]] = $parts[1] }
    }
    $map
}

function Get-BcDockyardContainerState {
    # 'running', 'exited', 'paused', ... or $null when the container does not exist.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string] $Name)

    $map = Get-BcDockyardDockerStateMap
    if ($map.ContainsKey($Name)) { return $map[$Name] }
    $null
}
