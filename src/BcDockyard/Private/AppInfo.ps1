# The ONLY place that reads these BcContainerHelper app-info properties: AppId, IsPublished and Dependencies[].AppId.
# If a real container shows a different property name, fix it here and nowhere else.

function Get-BcDockyardAppId {
    # The app id of a Get-BcContainerAppInfo object as a string (callers lower-case it where they compare).
    [CmdletBinding()]
    param($App)

    "$($App.AppId)"
}

function Get-BcDockyardAppIsPublished {
    [CmdletBinding()]
    param($App)

    ConvertTo-BcDockyardBool $App.IsPublished
}

function Get-BcDockyardAppDependencyId {
    # Lower-case app ids an app depends on (BcContainerHelper's own code reads Dependencies[].AppId).
    [CmdletBinding()]
    param($App)

    $ids = New-Object System.Collections.Generic.List[string]
    foreach ($d in $App.Dependencies) {
        if ($null -eq $d) { continue }
        $id = "$($d.AppId)"
        if (-not $id) { $id = "$($d.Id)" }
        if ($id) { $ids.Add($id.ToLowerInvariant()) }
    }
    , $ids.ToArray()
}
