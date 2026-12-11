function Get-BcDockyardUninstallPlan {
    <#
    .SYNOPSIS
        Builds the ordered uninstall/unpublish plan for selected apps. Never changes anything.
    .DESCRIPTION
        Blocked (no apply possible): unknown app ids, Microsoft apps, and apps that installed apps outside the
        selection depend on (the dependents are listed; there is no automatic expansion). Uninstall is
        blocked by installed dependents only; with -Unpublish every published dependent blocks, installed or not. Order: dependents first.
        App data is always kept. The fingerprint covers the selected apps and everything that depends on them.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name,
        [ValidatePattern('^[A-Za-z0-9_-]{1,64}$')][string] $Tenant = 'default',
        [Parameter(Mandatory)][ValidateCount(1, 50)][ValidatePattern('^[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$')][string[]] $AppId,
        [switch] $Unpublish
    )

    $container = Assert-BcDockyardContainer -Name $Name -RequireRunning
    $n = $container.Name

    $wanted = New-Object System.Collections.Generic.List[string]
    foreach ($id in $AppId) {
        $lower = $id.ToLowerInvariant()
        if (-not $wanted.Contains($lower)) { $wanted.Add($lower) }
    }
    $wantedIds = $wanted.ToArray()

    # DependenciesLast = dependents first, which is the order uninstall/unpublish must run in.
    $all = Get-BcDockyardAppList -Name $n -Tenant $Tenant -Sort DependenciesLast
    $scope = Get-BcDockyardUninstallScope -Apps $all -AppId $wantedIds

    $selected = New-Object System.Collections.Generic.List[object]
    foreach ($a in $all) {
        if ($wantedIds -contains (Get-BcDockyardAppId -App $a).ToLowerInvariant()) { $selected.Add($a) }
    }

    $blocked = New-Object System.Collections.Generic.List[string]
    $warnings = New-Object System.Collections.Generic.List[string]
    $foundIds = @($selected | ForEach-Object { (Get-BcDockyardAppId -App $_).ToLowerInvariant() })
    foreach ($id in $wantedIds) {
        if ($foundIds -notcontains $id) { $blocked.Add("App id $id is not published in container '$n' (tenant '$Tenant').") }
    }
    foreach ($a in $selected) {
        if ("$($a.Publisher)" -eq 'Microsoft') {
            $blocked.Add("'$($a.Name)' is published by Microsoft and cannot be uninstalled or unpublished with this server.")
        }
    }
    # Uninstall is blocked only by installed dependents; unpublish by every published dependent (BC refuses to unpublish
    # an app other published apps depend on, installed or not). Each selected app id is checked once.
    $checked = New-Object System.Collections.Generic.List[string]
    foreach ($a in $selected) {
        $thisId = (Get-BcDockyardAppId -App $a).ToLowerInvariant()
        if ($checked.Contains($thisId)) { continue }
        $selectedInstalled = @($selected | Where-Object { (Get-BcDockyardAppId -App $_).ToLowerInvariant() -eq $thisId -and (ConvertTo-BcDockyardBool $_.IsInstalled) }).Count -gt 0
        if (-not $Unpublish -and -not $selectedInstalled) { continue }
        $checked.Add($thisId)
        $dependents = New-Object System.Collections.Generic.List[string]
        foreach ($d in $all) {
            $dId = (Get-BcDockyardAppId -App $d).ToLowerInvariant()
            if ($wantedIds -contains $dId) { continue }
            $dInstalled = ConvertTo-BcDockyardBool $d.IsInstalled
            if (-not $Unpublish -and -not $dInstalled) { continue }
            if ((Get-BcDockyardAppDependencyId -App $d) -contains $thisId) {
                $state = if ($dInstalled) { 'installed' } else { 'published' }
                $dependents.Add("'$($d.Name)' $($d.Version) ($dId, $state)")
            }
        }
        if ($dependents.Count) {
            $kind = if ($Unpublish) { 'published' } else { 'installed' }
            $blocked.Add("'$($a.Name)' is required by $kind app(s) outside the selection: $($dependents.ToArray() -join ', '). Add them to the selection or choose other apps.")
        }
    }

    $actions = New-Object System.Collections.Generic.List[object]
    $order = 0
    foreach ($a in $selected) {
        $installed = ConvertTo-BcDockyardBool $a.IsInstalled
        $steps = New-Object System.Collections.Generic.List[object]
        if ($installed) { $steps.Add(@('uninstall', 'app data is kept')) }
        if ($Unpublish) { $steps.Add(@('unpublish', '')) }
        if ($steps.Count -eq 0) { $steps.Add(@('none', 'nothing to do (not installed, unpublish not requested)')) }
        foreach ($step in $steps) {
            $order++
            $actions.Add([pscustomobject][ordered]@{
                    order     = $order
                    action    = $step[0]
                    detail    = $step[1]
                    appId     = (Get-BcDockyardAppId -App $a).ToLowerInvariant()
                    name      = "$($a.Name)"
                    publisher = "$($a.Publisher)"
                    version   = "$($a.Version)"
                })
        }
    }

    $uninstallCount = @($actions | Where-Object { $_.action -eq 'uninstall' }).Count
    $unpublishCount = @($actions | Where-Object { $_.action -eq 'unpublish' }).Count
    $summary = New-Object System.Collections.Generic.List[string]
    $summary.Add("Container '$n', tenant '$Tenant': uninstall $uninstallCount app(s), unpublish $unpublishCount app(s).")
    $summary.Add('App data is kept (never deleted).')
    foreach ($a in $actions) {
        if ($a.action -ne 'none') { $summary.Add("$($a.order). $($a.action) $($a.name) $($a.version) ($($a.publisher))") }
    }
    if ($uninstallCount + $unpublishCount -eq 0 -and $blocked.Count -eq 0) { $warnings.Add('Nothing to do for the selected apps.') }

    $fingerprint = Get-BcDockyardUninstallFingerprint -Apps $all -ScopeId $scope -Container $n -Tenant $Tenant -Unpublish ([bool]$Unpublish) -AppId $wantedIds

    [pscustomobject]@{
        operation   = 'uninstall'
        container   = $n
        tenant      = $Tenant
        unpublish   = [bool]$Unpublish
        appIds      = $wantedIds
        summary     = $summary.ToArray()
        actions     = $actions.ToArray()
        warnings    = $warnings.ToArray()
        blocked     = $blocked.ToArray()
        fingerprint = $fingerprint
    }
}
