function Get-BcDockyardContainerLog {
    <#
    .SYNOPSIS
        Last lines of a container's docker log (stdout and stderr in one string, capped at 64 KB).
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name,
        [ValidateRange(1, 2000)][int] $Lines = 100
    )

    $container = Assert-BcDockyardContainer -Name $Name
    # docker writes the container's stderr to its own stderr, so both streams are merged in arrival order.
    $result = Invoke-BcDockyardDocker -Arguments @('logs', '--tail', "$Lines", $container.Name)
    $text = $result.Combined -join "`n"
    $limited = Limit-BcDockyardText -Text $text -MaxChars $script:BcDockyardMaxLogChars

    $lineCount = 0
    if ($limited.Text) { $lineCount = @($limited.Text -split '\r?\n').Count }
    [pscustomobject]@{
        container = $container.Name
        lines     = $lineCount
        text      = $limited.Text
        truncated = $limited.Truncated
    }
}
