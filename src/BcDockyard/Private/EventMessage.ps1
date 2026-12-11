# Event log message formatting (port of Format-EventMessage from the reference script).

function Format-BcDockyardEventMessage {
    # BC server events start with a block of metadata; surface the lines that matter.
    # Returns ONE array of strings (possibly empty): callers assign it directly, never wrap it in @().
    [CmdletBinding()]
    param(
        [AllowEmptyString()][AllowNull()][string] $Message,
        [int] $MaxLength = 400
    )

    $lines = @("$Message" -split '\r?\n' | Where-Object { $_.Trim() })
    $key = @($lines | Where-Object { $_ -match '^\s*(Message|Type|User|Session type|AL CallStack)\s*:' })
    if ($key.Count) { $show = $key } else { $show = @($lines | Select-Object -First 6) }

    $result = New-Object System.Collections.Generic.List[string]
    foreach ($line in $show) {
        $clean = ($line -replace '</?ii>', '').Trim()
        if ($clean.Length -gt $MaxLength) { $clean = $clean.Substring(0, $MaxLength - 3) + '...' }
        $result.Add($clean)
    }
    , $result.ToArray()
}
