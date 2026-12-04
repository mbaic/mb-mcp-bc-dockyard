function Invoke-BcDockyardInstall {
    <#
    .SYNOPSIS
        Applies an install plan made by Get-BcDockyardInstallPlan. Stops at the first failure.
    .DESCRIPTION
        Re-hashes every .app file and recomputes the fingerprint from the container's current state first; any change
        throws "state changed since preview". Superseded versions are unpublished (reverse order) only when every
        install succeeded and the plan asked for it.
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

    $planFiles = New-Object System.Collections.Generic.List[object]
    foreach ($f in @($plan.files)) {
        if ("$($f.path)" -notmatch '^[A-Za-z]:\\' -or "$($f.path)" -notmatch '\.app$') { throw "The plan contains an invalid file path '$($f.path)'." }
        if ("$($f.appId)" -notmatch $script:BcDockyardGuidPattern) { throw 'The plan contains an invalid app id.' }
        if (-not (Test-Path -LiteralPath "$($f.path)" -PathType Leaf)) { throw "State changed since preview, run the preview again. File no longer exists: $($f.path)" }
        $planFiles.Add([pscustomobject][ordered]@{ path = "$($f.path)"; sha256 = (Get-BcDockyardFileHash -Path "$($f.path)"); appId = "$($f.appId)".ToLowerInvariant() })
    }
    if ($planFiles.Count -lt 1 -or $planFiles.Count -gt 50) { throw 'The plan has an invalid file list.' }

    $appIds = @($planFiles | ForEach-Object { $_.appId } | Select-Object -Unique)
    $current = Get-BcDockyardAppList -Name $n -Tenant $Tenant
    $fingerprint = Get-BcDockyardInstallFingerprint -Apps $current -Files $planFiles.ToArray() -AppId $appIds -Container $n -Tenant $Tenant -UnpublishOld $unpublishOld
    if ($fingerprint -ne "$($plan.fingerprint)") { throw 'State changed since preview, run the preview again.' }

    # Every action must refer to a file that is part of the verified plan (same path and hash).
    foreach ($a in @($plan.actions)) {
        if (@('install', 'upgrade') -notcontains "$($a.action)") { throw "The plan contains an unknown action '$($a.action)'." }
        $known = $planFiles | Where-Object { $_.path -eq "$($a.file)" -and $_.sha256 -eq "$($a.sha256)" }
        if (-not $known) { throw "The plan refers to a file that is not part of it: $($a.file)" }
    }

    $perApp = New-Object System.Collections.Generic.List[object]
    $failed = $false
    foreach ($a in @($plan.actions)) {
        $result = [ordered]@{ appId = "$($a.appId)"; name = "$($a.name)"; version = "$($a.version)"; action = "$($a.action)"; outcome = $null; error = $null }
        if ($failed) { $result.outcome = 'notRun' }
        else {
            try {
                # -install and -upgrade together: BcContainerHelper chooses install vs. data upgrade from the tenant's
                # ExtensionDataVersion. -ignoreIfAppExists only when this exact version is already published.
                $same = ConvertTo-BcDockyardBool $a.samePublished
                $null = Publish-BcContainerApp -containerName $n -appFile "$($a.file)" -tenant $Tenant -skipVerification -sync -install -upgrade -ignoreIfAppExists:$same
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

    # Superseded versions: reverse install order = dependents first. Only when every install succeeded.
    $unpublished = New-Object System.Collections.Generic.List[object]
    if (-not $failed -and $unpublishOld) {
        $upgrades = @(@($plan.actions) | Where-Object { "$($_.action)" -eq 'upgrade' -and "$($_.installedVersion)" })
        for ($i = $upgrades.Count - 1; $i -ge 0; $i--) {
            $u = $upgrades[$i]
            $entry = [ordered]@{ name = "$($u.installedName)"; version = "$($u.installedVersion)"; outcome = $null; error = $null }
            try {
                $null = UnPublish-BcContainerApp -containerName $n -name "$($u.installedName)" -publisher "$($u.installedPublisher)" -version "$($u.installedVersion)"
                $entry.outcome = 'done'
            }
            catch {
                $entry.outcome = 'failed'
                $entry.error = $_.Exception.Message
            }
            $unpublished.Add([pscustomobject]$entry)
        }
    }

    [pscustomobject]@{
        operation      = 'install'
        container      = $n
        tenant         = $Tenant
        ok             = (-not $failed) -and (@($unpublished | Where-Object { $_.outcome -eq 'failed' }).Count -eq 0)
        done           = @($perApp | Where-Object { $_.outcome -eq 'done' }).Count
        failed         = @($perApp | Where-Object { $_.outcome -eq 'failed' }).Count
        notRun         = @($perApp | Where-Object { $_.outcome -eq 'notRun' }).Count
        perApp         = $perApp.ToArray()
        unpublishedOld = $unpublished.ToArray()
    }
}
