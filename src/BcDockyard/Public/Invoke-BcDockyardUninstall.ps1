function Invoke-BcDockyardUninstall {
    <#
    .SYNOPSIS
        Applies an uninstall plan made by Get-BcDockyardUninstallPlan. Stops at the first failure.
    .DESCRIPTION
        The plan JSON comes from the server's plan store, never from the agent. The fingerprint is recomputed from the
        container's current state first; any change throws "state changed since preview". App data is never deleted.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name,
        [ValidatePattern('^[A-Za-z0-9_-]{1,64}$')][string] $Tenant = 'default',
        [Parameter(Mandatory)][string] $PlanJson
    )

    $container = Assert-BcDockyardContainer -Name $Name -RequireRunning
    $n = $container.Name
    $plan = ConvertFrom-BcDockyardPlanJson -PlanJson $PlanJson -Operation 'uninstall' -Container $n -Tenant $Tenant

    $wantedIds = [string[]]@($plan.appIds | ForEach-Object { "$_".ToLowerInvariant() })
    if ($wantedIds.Count -lt 1 -or $wantedIds.Count -gt 50) { throw 'The plan has an invalid app list.' }
    foreach ($id in $wantedIds) { if ($id -notmatch $script:BcDockyardGuidPattern) { throw 'The plan contains an invalid app id.' } }
    $unpublish = ConvertTo-BcDockyardBool $plan.unpublish

    $all = Get-BcDockyardAppList -Name $n -Tenant $Tenant -Sort DependenciesLast
    $scope = Get-BcDockyardUninstallScope -Apps $all -AppId $wantedIds
    $current = Get-BcDockyardUninstallFingerprint -Apps $all -ScopeId $scope -Container $n -Tenant $Tenant -Unpublish $unpublish -AppId $wantedIds
    if ($current -ne "$($plan.fingerprint)") { throw 'State changed since preview, run the preview again.' }

    # Every step must be one the preview could have produced for an app that is in the verified state.
    $steps = New-Object System.Collections.Generic.List[object]
    foreach ($a in @($plan.actions)) {
        if (@('uninstall', 'unpublish', 'none') -notcontains "$($a.action)") { throw "The plan contains an unknown action '$($a.action)'." }
        $match = $null
        foreach ($c in $all) {
            if ("$($c.AppId)".ToLowerInvariant() -eq "$($a.appId)".ToLowerInvariant() -and "$($c.Version)" -eq "$($a.version)" -and
                "$($c.Name)" -eq "$($a.name)" -and "$($c.Publisher)" -eq "$($a.publisher)") { $match = $c; break }
        }
        if (-not $match) { throw "The plan refers to '$($a.name)' $($a.version), which is not in the container." }
        if ("$($a.publisher)" -eq 'Microsoft') { throw "The plan refers to a Microsoft app ('$($a.name)')." }
        $steps.Add($a)
    }

    $perApp = New-Object System.Collections.Generic.List[object]
    $failed = $false
    foreach ($s in $steps) {
        $result = [ordered]@{ appId = "$($s.appId)"; name = "$($s.name)"; version = "$($s.version)"; action = "$($s.action)"; outcome = $null; error = $null }
        if ($failed) { $result.outcome = 'notRun' }
        elseif ($s.action -eq 'none') { $result.outcome = 'skipped' }
        else {
            try {
                if ($s.action -eq 'uninstall') {
                    $null = UnInstall-BcContainerApp -containerName $n -tenant $Tenant -name "$($s.name)" -publisher "$($s.publisher)" -version "$($s.version)" -Force
                }
                else {
                    $null = UnPublish-BcContainerApp -containerName $n -name "$($s.name)" -publisher "$($s.publisher)" -version "$($s.version)"
                }
                $result.outcome = 'done'
            }
            catch {
                $failed = $true
                $result.outcome = 'failed'
                $result.error = $_.Exception.Message
            }
        }
        $perApp.Add([pscustomobject]$result)
    }

    [pscustomobject]@{
        operation = 'uninstall'
        container = $n
        tenant    = $Tenant
        ok        = (-not $failed)
        done      = @($perApp | Where-Object { $_.outcome -eq 'done' }).Count
        failed    = @($perApp | Where-Object { $_.outcome -eq 'failed' }).Count
        notRun    = @($perApp | Where-Object { $_.outcome -eq 'notRun' }).Count
        skipped   = @($perApp | Where-Object { $_.outcome -eq 'skipped' }).Count
        perApp    = $perApp.ToArray()
    }
}
