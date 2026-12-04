function Stop-BcDockyardContainer {
    <#
    .SYNOPSIS
        Stops a running container. Nothing to do (action 'none') when it is not running.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name
    )

    $container = Assert-BcDockyardContainer -Name $Name
    $previous = $container.State
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    if ($previous -eq 'running') {
        $null = Stop-BcContainer -containerName $container.Name
        $action = 'stopped'
    }
    else {
        $action = 'none'
    }
    $watch.Stop()

    [pscustomobject]@{
        name            = $container.Name
        previousState   = $previous
        state           = Get-BcDockyardContainerState -Name $container.Name
        action          = $action
        durationSeconds = [math]::Round($watch.Elapsed.TotalSeconds, 1)
    }
}
