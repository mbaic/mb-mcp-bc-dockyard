function Get-BcDockyardInstallPlan {
    <#
    .SYNOPSIS
        Builds the dependency-ordered install/upgrade plan for the .app files of a folder. Never changes anything.
    .DESCRIPTION
        Same decision table as the reference script (Install / Upgrade / Skip same version / Skip downgrade /
        already published / other version published). The fingerprint covers the SHA-256 of every .app file and the
        current state of every affected app id.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$')][string] $Name,
        [ValidatePattern('^[A-Za-z0-9_-]{1,64}$')][string] $Tenant = 'default',
        [Parameter(Mandatory)][string] $FolderPath,
        [bool] $UnpublishOld = $true
    )

    $container = Assert-BcDockyardContainer -Name $Name -RequireRunning
    $n = $container.Name

    $folder = Test-BcDockyardFolderPath -Path $FolderPath
    if (-not $folder.Valid) { throw $folder.Message }

    # Dependency order, as BcContainerHelper computes it from the app files.
    $sorted = New-Object System.Collections.Generic.List[string]
    foreach ($f in (Sort-AppFilesByDependencies -containerName $n -appFiles $folder.Files)) {
        if ($f) { $sorted.Add("$f") }
    }
    $warnings = New-Object System.Collections.Generic.List[string]
    if ($sorted.Count -ne $folder.Files.Count) {
        $warnings.Add("Dependency sorting returned $($sorted.Count) of $($folder.Files.Count) file(s); files it did not return are not part of the plan.")
    }

    $current = Get-BcDockyardAppList -Name $n -Tenant $Tenant

    $entries = New-Object System.Collections.Generic.List[object]
    foreach ($file in $sorted) {
        $manifest = Get-AppJsonFromAppFile -appFile $file
        $entry = Get-BcDockyardInstallPlanEntry -Manifest $manifest -CurrentApps $current -File $file
        $entry | Add-Member -NotePropertyName Sha256 -NotePropertyValue (Get-BcDockyardFileHash -Path $file)
        $entries.Add($entry)
    }

    $files = New-Object System.Collections.Generic.List[object]
    $actions = New-Object System.Collections.Generic.List[object]
    $skipped = New-Object System.Collections.Generic.List[object]
    $order = 0
    foreach ($e in $entries) {
        $files.Add([pscustomobject][ordered]@{ path = $e.File; sha256 = $e.Sha256; appId = $e.AppId.ToLowerInvariant() })
        if ($e.Action -eq 'Skip') {
            $skipped.Add([pscustomobject][ordered]@{ name = $e.Name; publisher = $e.Publisher; version = $e.Version; detail = $e.Detail })
            continue
        }
        $order++
        $actions.Add([pscustomobject][ordered]@{
                order              = $order
                action             = $e.Action.ToLowerInvariant()
                detail             = $e.Detail
                file               = $e.File
                sha256             = $e.Sha256
                appId              = $e.AppId.ToLowerInvariant()
                name               = $e.Name
                publisher          = $e.Publisher
                version            = $e.Version
                samePublished      = $e.SamePublished
                installedName      = $e.InstalledName
                installedPublisher = $e.InstalledPublisher
                installedVersion   = $e.InstalledVersion
            })
    }

    $summary = New-Object System.Collections.Generic.List[string]
    $installCount = @($actions | Where-Object { $_.action -eq 'install' }).Count
    $upgradeCount = @($actions | Where-Object { $_.action -eq 'upgrade' }).Count
    if ($actions.Count -eq 0) {
        $summary.Add("Container '$n', tenant '$Tenant': nothing to install ($($skipped.Count) app(s) skipped).")
    }
    else {
        $summary.Add("Container '$n', tenant '$Tenant': install $installCount new app(s), upgrade $upgradeCount app(s), skip $($skipped.Count).")
        if ($UnpublishOld) { $summary.Add('Superseded versions are unpublished after all installs succeeded.') }
        foreach ($a in $actions) { $summary.Add("$($a.order). $($a.action) $($a.name) $($a.version) ($($a.publisher)): $($a.detail)") }
    }

    $appIds = @($entries | ForEach-Object { $_.AppId.ToLowerInvariant() } | Select-Object -Unique)
    $fingerprint = Get-BcDockyardInstallFingerprint -Apps $current -Files $files.ToArray() -AppId $appIds -Container $n -Tenant $Tenant -UnpublishOld $UnpublishOld

    [pscustomobject]@{
        operation    = 'install'
        container    = $n
        tenant       = $Tenant
        folderPath   = $folder.Path
        unpublishOld = $UnpublishOld
        summary      = $summary.ToArray()
        actions      = $actions.ToArray()
        skipped      = $skipped.ToArray()
        files        = $files.ToArray()
        warnings     = $warnings.ToArray()
        blocked      = @()
        fingerprint  = $fingerprint
    }
}
