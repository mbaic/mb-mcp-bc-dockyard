function Get-BcDockyardInstallPlan {
    <#
    .SYNOPSIS
        Builds the dependency-ordered install/upgrade plan for the .app files of a folder. Never changes anything.
    .DESCRIPTION
        Same decision table as the reference script (Install / Upgrade / Skip same version / Skip downgrade /
        already published / other version published). A version >= the file's that is already published blocks the
        plan (D62). The fingerprint covers the SHA-256 of every .app file and the current state of every affected app id. Only the newest build per app id is planned.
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

    # Read every manifest once (hash before and after, so a manifest is never paired with another file's hash) and keep the
    # newest build per app id. AL writes Publisher_Name_Version.app into the project folder on every build, so older builds
    # next to the new one are the normal case; planning them would install a stale build or unpublish one version twice.
    $info = @{}     # file -> Manifest, Sha256, Version, Id
    $newest = @{}   # lower-case app id -> file
    foreach ($file in $folder.Files) {
        $sha256 = Get-BcDockyardFileHash -Path $file
        $manifest = Get-AppJsonFromAppFile -appFile $file
        if ((Get-BcDockyardFileHash -Path $file) -ne $sha256) {
            throw "'$file' changed while the preview was reading it. Wait until the build has finished, then run the preview again."
        }
        $version = $null
        if (-not [version]::TryParse("$($manifest.version)", [ref] $version)) {
            throw ("App '{0}' has an invalid version '{1}' in its manifest ({2})." -f $manifest.name, $manifest.version, $file)
        }
        $id = "$($manifest.id)".ToLowerInvariant()
        $info[$file] = [pscustomobject]@{ Manifest = $manifest; Sha256 = $sha256; Version = $version; Id = $id }
        if (-not $newest.ContainsKey($id)) { $newest[$id] = $file; continue }
        $other = $info[$newest[$id]]
        if ($version -gt $other.Version) { $newest[$id] = $file }
        elseif ($version -eq $other.Version -and $sha256 -ne $other.Sha256) {
            throw ("'{0}' and '{1}' are both {2} {3} but differ; remove one of them, then run the preview again." -f $newest[$id], $file, $manifest.name, $version)
        }
        # Same version and same bytes (a copy): the first one found is used.
    }
    $kept = [string[]]@($folder.Files | Where-Object { $newest[$info[$_].Id] -eq $_ })

    $skipped = New-Object System.Collections.Generic.List[object]
    foreach ($file in $folder.Files) {
        if ($kept -contains $file) { continue }
        $i = $info[$file]
        $detail = if ($i.Version -eq $info[$newest[$i.Id]].Version) { "duplicate of $($newest[$i.Id])" } else { "older build in the folder; v$($info[$newest[$i.Id]].Version) is used" }
        $skipped.Add([pscustomobject][ordered]@{ name = "$($i.Manifest.name)"; publisher = "$($i.Manifest.publisher)"; version = "$($i.Version)"; detail = $detail })
    }

    # Dependency order, as BcContainerHelper computes it from the app files.
    $sorted = New-Object System.Collections.Generic.List[string]
    foreach ($f in (Sort-AppFilesByDependencies -containerName $n -appFiles $kept)) {
        if ($f) { $sorted.Add("$f") }
    }
    $warnings = New-Object System.Collections.Generic.List[string]
    if ($sorted.Count -ne $kept.Count) {
        $warnings.Add("Dependency sorting returned $($sorted.Count) of $($kept.Count) file(s); files it did not return are not part of the plan.")
    }

    $current = Get-BcDockyardAppList -Name $n -Tenant $Tenant

    $entries = New-Object System.Collections.Generic.List[object]
    foreach ($file in $sorted) {
        if (-not $info.ContainsKey($file)) { throw "Dependency sorting returned an unknown file: $file" }
        $i = $info[$file]
        $entry = Get-BcDockyardInstallPlanEntry -Manifest $i.Manifest -CurrentApps $current -File $file
        $entry | Add-Member -NotePropertyName Sha256 -NotePropertyValue $i.Sha256
        $entries.Add($entry)
    }

    $files = New-Object System.Collections.Generic.List[object]
    $actions = New-Object System.Collections.Generic.List[object]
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
                installedName      = $e.InstalledName
                installedPublisher = $e.InstalledPublisher
                installedVersion   = $e.InstalledVersion
            })
    }

    # BcContainerHelper would skip publishing the file and install the package that is already in the container, so the
    # verified file would never be used (D62). Never silently; the user decides.
    $blocked = New-Object System.Collections.Generic.List[string]
    foreach ($e in $entries) {
        if ($e.Action -ne 'Skip' -and $e.PublishedVersion) {
            $blocked.Add("$($e.Name) $($e.PublishedVersion) is already published in the container but not installed. Installing would reuse that package, not the file in the folder. Unpublish it first (preview_uninstall_apps with unpublish = true) or raise the app version.")
        }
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

    foreach ($w in $warnings) { $summary.Add("Warning: $w") }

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
        blocked      = $blocked.ToArray()
        fingerprint  = $fingerprint
    }
}
