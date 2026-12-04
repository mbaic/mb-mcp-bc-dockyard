function Get-BcDockyardEventLogError {
    <#
    .SYNOPSIS
        Recent Business Central server errors from the container's Application event log, newest first.
    .OUTPUTS
        One array (possibly empty) of { timeUtc, level, lines[] }.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name,
        [ValidateRange(1, 200)][int] $Count = 10
    )

    $container = Assert-BcDockyardContainer -Name $Name -RequireRunning

    # Runs inside the container and returns plain objects so nothing depends on remote event types.
    $raw = Invoke-ScriptInBcContainer -containerName $container.Name -scriptblock {
        Param([int] $max)
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 1, 2 } -MaxEvents 2000 -ErrorAction SilentlyContinue |
            Where-Object { $_.ProviderName -like 'MicrosoftDynamics*' } |
            Select-Object -First $max |
            ForEach-Object { [pscustomobject]@{ Time = $_.TimeCreated; Level = $_.LevelDisplayName; Message = "$($_.Message)" } }
    } -argumentList $Count

    $events = New-Object System.Collections.Generic.List[object]
    foreach ($e in $raw) {
        # Remote calls can also return progress/log strings; only event objects are kept.
        if (-not $e -or $e -is [string]) { continue }
        $events.Add([pscustomobject]@{
                timeUtc = ConvertTo-BcDockyardIsoString $e.Time
                level   = "$($e.Level)"
                lines   = Format-BcDockyardEventMessage -Message $e.Message
                sortKey = $e.Time
            })
    }
    $sorted = @($events | Sort-Object -Property sortKey -Descending | Select-Object -First $Count | ForEach-Object {
            [pscustomobject]@{ timeUtc = $_.timeUtc; level = $_.level; lines = $_.lines }
        })
    , $sorted
}
