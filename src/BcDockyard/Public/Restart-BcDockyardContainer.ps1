function Restart-BcDockyardContainer {
    <#
    .SYNOPSIS
        Restarts a container (also starts a stopped one, like the reference menu) and waits until it is ready.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name
    )

    $container = Assert-BcDockyardContainer -Name $Name
    $previous = $container.State
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $null = Restart-BcContainer -containerName $container.Name
    $watch.Stop()

    if ($previous -eq 'running') { $action = 'restarted' } else { $action = 'started' }
    [pscustomobject]@{
        name            = $container.Name
        previousState   = $previous
        state           = Get-BcDockyardContainerState -Name $container.Name
        action          = $action
        durationSeconds = [math]::Round($watch.Elapsed.TotalSeconds, 1)
    }
}
