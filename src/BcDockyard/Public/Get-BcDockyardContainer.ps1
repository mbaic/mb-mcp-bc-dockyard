function Get-BcDockyardContainer {
    <#
    .SYNOPSIS
        Business Central containers with docker state and image labels, sorted by name.
    .OUTPUTS
        One array (possibly empty) of { name, state, status, bcVersion, country, platform, image }.
    #>
    [CmdletBinding()]
    param()

    Initialize-BcDockyardEnvironment
    $states = Get-BcDockyardDockerStateMap

    $items = New-Object System.Collections.Generic.List[object]
    # -includeLabels returns one object per BC container; label values become properties.
    foreach ($c in @(Get-BcContainers -includeLabels)) {
        if (-not $c -or -not $c.name) { continue }
        $name = "$($c.name)"
        $state = $null
        if ($states.ContainsKey($name)) { $state = $states[$name] }
        $items.Add([pscustomobject]@{
                name      = $name
                state     = $state
                status    = "$($c.status)"
                bcVersion = "$($c.version)"
                country   = "$($c.country)"
                platform  = "$($c.platform)"
                image     = "$($c.image)"
            })
    }
    $sorted = @($items | Sort-Object -Property name)
    , $sorted
}
