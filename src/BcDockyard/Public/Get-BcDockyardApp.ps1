function Get-BcDockyardApp {
    <#
    .SYNOPSIS
        Published apps of a container with tenant state, sorted by publisher, name, version.
    .DESCRIPTION
        -tenantSpecificProperties is required: without it IsInstalled is not populated.
        No common parameter (-ErrorAction, ...) is ever passed to BcContainerHelper commands (module rule).
    .OUTPUTS
        One array (possibly empty) of { appId, name, publisher, version, isInstalled, isPublished, syncState }.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name,
        [ValidatePattern('^[A-Za-z0-9_-]{1,64}$')][string] $Tenant = 'default',
        [switch] $ExcludeMicrosoft
    )

    $container = Assert-BcDockyardContainer -Name $Name -RequireRunning
    $n = $container.Name
    $apps = Get-BcDockyardAppList -Name $n -Tenant $Tenant

    $items = New-Object System.Collections.Generic.List[object]
    foreach ($a in $apps) {
        if ($null -eq $a) { continue }
        if ($ExcludeMicrosoft -and "$($a.Publisher)" -eq 'Microsoft') { continue }
        $versionSort = $null
        $parsed = $null
        if ([version]::TryParse("$($a.Version)", [ref] $parsed)) { $versionSort = $parsed } else { $versionSort = [version]'0.0' }
        $items.Add([pscustomobject]@{
                appId       = (Get-BcDockyardAppId -App $a)
                name        = "$($a.Name)"
                publisher   = "$($a.Publisher)"
                version     = "$($a.Version)"
                isInstalled = ConvertTo-BcDockyardBool $a.IsInstalled
                isPublished = Get-BcDockyardAppIsPublished -App $a
                syncState   = "$($a.SyncState)"
                versionSort = $versionSort
            })
    }
    $sorted = @($items | Sort-Object -Property publisher, name, versionSort | ForEach-Object {
            [pscustomobject]@{
                appId       = $_.appId
                name        = $_.name
                publisher   = $_.publisher
                version     = $_.version
                isInstalled = $_.isInstalled
                isPublished = $_.isPublished
                syncState   = $_.syncState
            }
        })
    , $sorted
}
