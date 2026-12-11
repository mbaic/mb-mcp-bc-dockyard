function Invoke-BcDockyardInstall {
    <#
    .SYNOPSIS
        Applies an install plan made by Get-BcDockyardInstallPlan. Stops at the first failure.
    .DESCRIPTION
        Copies every .app file to a private stage folder, hashes the copies and recomputes the fingerprint from the
        container's current state first; any change throws "state changed since preview". The verified copies are what
        gets published, so a file rewritten after the check cannot slip in. Superseded versions are unpublished (reverse
        order) only when every install succeeded and the plan asked for it. The stage folder is always removed.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name,
        [ValidatePattern('^[A-Za-z0-9_-]{1,64}$')][string] $Tenant = 'default',
        [Parameter(Mandatory)][string] $PlanJson
    )

    $container = Assert-BcDockyardContainer -Name $Name -RequireRunning
    $n = $container.Name
    $plan = ConvertFrom-BcDockyardPlanJson -PlanJson $PlanJson -Operation 'install' -Container $n -Tenant $Tenant
    $unpublishOld = ConvertTo-BcDockyardBool $plan.unpublishOld

    # Defense in depth: validate the plan's invariants (paths inside the previewed folder, limits, ...) first.
    Assert-BcDockyardInstallPlanInvariants -Plan $plan

    $totalBytes = 0L
    foreach ($f in @($plan.files)) {
        if (-not (Test-Path -LiteralPath "$($f.path)" -PathType Leaf)) { throw "State changed since preview, run the preview again. File no longer exists: $($f.path)" }
        $totalBytes += (Get-Item -LiteralPath "$($f.path)" -Force).Length
    }
    if ($totalBytes -gt $script:BcDockyardMaxTotalBytes) { throw 'The plan files exceed the total size limit.' }

    $stage = New-BcDockyardStageFolder
    $stageLock = $null
    try {
        # Held until the stage is removed: the server's start-up cleanup (another VS Code window) skips a stage whose lock it
        # cannot open, so a long install never loses its files (N6).
        $stageLock = New-Object System.IO.FileStream((Join-Path $stage '.lock'), [System.IO.FileMode]::Create, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
        # Hash the private copies, not the originals: what is verified is exactly what gets published.
        $planFiles = New-Object System.Collections.Generic.List[object]
        $staged = @{}
        $index = 0
        foreach ($f in @($plan.files)) {
            $index++
            $copy = Copy-BcDockyardAppToStage -Path "$($f.path)" -Stage $stage -Index $index
            $staged["$($f.path)".ToLowerInvariant()] = $copy.Path
            $planFiles.Add([pscustomobject][ordered]@{ path = "$($f.path)"; sha256 = $copy.Sha256; appId = "$($f.appId)".ToLowerInvariant() })
        }

        $appIds = @($planFiles | ForEach-Object { $_.appId } | Select-Object -Unique)
        $current = Get-BcDockyardAppList -Name $n -Tenant $Tenant
        $fingerprint = Get-BcDockyardInstallFingerprint -Apps $current -Files $planFiles.ToArray() -AppId $appIds -Container $n -Tenant $Tenant -UnpublishOld $unpublishOld
        if ($fingerprint -ne "$($plan.fingerprint)") { throw 'State changed since preview, run the preview again.' }

        Invoke-BcDockyardInstallActions -Name $n -Tenant $Tenant -Plan $plan -Staged $staged -UnpublishOld $unpublishOld
    }
    finally {
        if ($stageLock) { $stageLock.Dispose() }
        # Directory.Delete behaves the same on 5.1 and 7 and never follows a junction into its target.
        try { [System.IO.Directory]::Delete($stage, $true) } catch { Write-Verbose "Stage folder not removed: $($_.Exception.Message)" }
    }
}
