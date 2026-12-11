# Shared helpers. Windows PowerShell 5.1 compatible.

# Result text cap for log output (characters of the returned text).
$script:BcDockyardMaxLogChars = 65536

function ConvertTo-BcDockyardIsoString {
    # ConvertTo-Json in Windows PowerShell 5.1 emits "\/Date(...)\/" for DateTime, so dates are
    # converted to ISO 8601 UTC strings before they leave the module.
    [CmdletBinding()]
    param($Value)

    if ($null -eq $Value) { return $null }
    if ($Value -is [datetime]) { return $Value.ToUniversalTime().ToString('o') }
    if ($Value -is [datetimeoffset]) { return $Value.UtcDateTime.ToString('o') }
    "$Value"
}

function ConvertTo-BcDockyardBool {
    # BcContainerHelper returns booleans as real booleans or as the strings 'true' / 'false'.
    [CmdletBinding()]
    param($Value)

    if ($null -eq $Value) { return $false }
    if ($Value -is [bool]) { return $Value }
    "$Value" -eq 'true'
}

function ConvertTo-BcDockyardInt {
    # Integer or $null (empty, missing or not numeric).
    [CmdletBinding()]
    param($Value)

    $parsed = 0
    if ($null -ne $Value -and [int]::TryParse("$Value", [ref] $parsed)) { return $parsed }
    $null
}

function Limit-BcDockyardText {
    # Keeps the tail of the text (the newest log lines) when it exceeds MaxChars.
    [CmdletBinding()]
    param(
        [AllowEmptyString()][string] $Text = '',
        [ValidateRange(1, 10000000)][int] $MaxChars = 65536
    )

    if ($Text.Length -le $MaxChars) {
        return [pscustomobject]@{ Text = $Text; Truncated = $false }
    }
    [pscustomobject]@{ Text = $Text.Substring($Text.Length - $MaxChars); Truncated = $true }
}

function Get-BcDockyardHint {
    # Maps known error texts to an actionable hint. $null when nothing matches.
    [CmdletBinding()]
    param([AllowEmptyString()][string] $Message = '')

    if (-not $Message) { return $null }
    if ($Message -match 'access (is )?denied|unauthorized') {
        return 'Ask the user to run `Check-BcContainerHelperPermissions -Fix` themselves in an elevated PowerShell. It changes Windows permissions; never run it or start an elevated process yourself.'
    }
    if ($Message -match 'docker was not found|error during connect|cannot connect to the docker|docker daemon|pipe/docker_engine|dockerDesktopLinuxEngine') {
        return 'Start Docker Desktop (or the Docker engine) and make sure it uses Windows containers.'
    }
    if ($Message -match 'is not recognized|session.*(closed|broken|invalid)|runspace') {
        return 'The cached container session may be stale. Try the operation again.'
    }
    if ($Message -match 'no such container|does not exist') {
        return 'Call list_containers again and choose one of the listed containers.'
    }
    $null
}

function Initialize-BcDockyardEnvironment {
    # Loads BcContainerHelper on first use (inside the module so import errors are catchable and
    # can be turned into a message). Nothing to do when its commands are already available.
    [CmdletBinding()]
    param()

    if (Get-Command -Name 'Get-BcContainers' -ErrorAction SilentlyContinue) { return }
    try {
        Import-Module -Name BcContainerHelper -DisableNameChecking -ErrorAction Stop
    }
    catch {
        throw ("BcContainerHelper could not be loaded: {0}. The user must install it (see the bc-dockyard README); do not install modules yourself." -f $_.Exception.Message)
    }
}

function Assert-BcDockyardContainer {
    <#
    .SYNOPSIS
        Rejects invalid names, unknown containers and containers that are not Business Central containers.
    .OUTPUTS
        { Name; State } with the container's canonical name (as docker spells it) and docker state.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name,
        [switch] $RequireRunning
    )

    Initialize-BcDockyardEnvironment

    # Get-BcContainers emits names to the pipeline: nothing, one string or many.
    $canonical = $null
    foreach ($candidate in @(Get-BcContainers)) {
        if ($candidate -and "$candidate" -eq $Name) { $canonical = "$candidate"; break }
    }
    if (-not $canonical) {
        throw ("Container '{0}' does not exist or is not a Business Central container. Call list_containers and choose one of the listed containers." -f $Name)
    }

    $state = Get-BcDockyardContainerState -Name $canonical
    if ($RequireRunning -and $state -ne 'running') {
        throw ("Container '{0}' is {1}; this operation needs it running. Use restart_container to start it first." -f $canonical, $state)
    }
    [pscustomobject]@{ Name = $canonical; State = $state }
}

function Invoke-BcDockyardWithSessionRetry {
    # BcContainerHelper caches a PowerShell session per container. After a restart outside this module
    # the cached session is stale and queries fail with errors such as "Get-NavAppInfo is not
    # recognized". Reset the session and retry exactly once.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string] $Name,
        [Parameter(Mandatory)][scriptblock] $Query
    )

    try {
        & $Query
    }
    catch {
        Remove-BcContainerSession -containerName $Name
        & $Query
    }
}

function Test-BcDockyardHostResolves {
    # Wrapper around DNS so tests can mock it.
    [CmdletBinding()]
    param([Parameter(Mandatory)][string] $HostName)

    try { return [bool]([System.Net.Dns]::GetHostAddresses($HostName)) }
    catch { Write-Verbose "'$HostName' does not resolve: $($_.Exception.Message)"; return $false }
}
