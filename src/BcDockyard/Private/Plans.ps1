# Helpers shared by the uninstall and install plans. Windows PowerShell 5.1 compatible.

$script:BcDockyardGuidPattern = '^[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$'
$script:BcDockyardMaxApps = 50
$script:BcDockyardMaxWalkEntries = 20000
# Size limits per plan: a single .app and all files together (BC apps are normally far smaller).
$script:BcDockyardMaxAppBytes = 512MB
$script:BcDockyardMaxTotalBytes = 2GB

function Get-BcDockyardAppList {
    <#
    .SYNOPSIS
        All published apps of a container with tenant state (raw BcContainerHelper objects), optionally dependency-sorted.
    .DESCRIPTION
        -tenantSpecificProperties is required: without it IsInstalled is not populated. Stale cached sessions are
        reset and the query is retried exactly once. Returns ONE array (possibly empty).
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string] $Name,
        [Parameter(Mandatory)][string] $Tenant,
        [ValidateSet('None', 'DependenciesFirst', 'DependenciesLast')][string] $Sort = 'None'
    )

    $n = $Name
    $t = $Tenant
    $s = $Sort
    $apps = Invoke-BcDockyardWithSessionRetry -Name $n -Query {
        Get-BcContainerAppInfo -containerName $n -tenant $t -tenantSpecificProperties -sort $s
    }
    $list = New-Object System.Collections.Generic.List[object]
    foreach ($a in $apps) {
        if ($null -ne $a) { $list.Add($a) }
    }
    , $list.ToArray()
}

function Get-BcDockyardAppStateLine {
    # One canonical line per app for the state fingerprint. Host independent (no JSON).
    [CmdletBinding()]
    param($App)

    '{0}|{1}|{2}|{3}|{4}|{5}' -f (Get-BcDockyardAppId -App $App).ToLowerInvariant(), "$($App.Name)", "$($App.Publisher)", "$($App.Version)",
    (ConvertTo-BcDockyardBool $App.IsInstalled), (Get-BcDockyardAppIsPublished -App $App)
}

function Get-BcDockyardStateFingerprint {
    <#
    .SYNOPSIS
        SHA-256 (lower-case hex) over the ordinal-sorted canonical lines of the relevant state.
    .DESCRIPTION
        Lines, not JSON: ConvertTo-Json output is not a stable format to hash, and the preview and the apply step
        must produce the same fingerprint.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][AllowEmptyCollection()][string[]] $Line)

    $sorted = [string[]]@($Line)
    [System.Array]::Sort($sorted, [System.StringComparer]::Ordinal)
    $bytes = [System.Text.Encoding]::UTF8.GetBytes(($sorted -join "`n"))
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash($bytes) } finally { $sha.Dispose() }
    (($hash | ForEach-Object { $_.ToString('x2') }) -join '')
}

function Get-BcDockyardFileHash {
    # SHA-256 of a file (lower-case hex).
    [CmdletBinding()]
    param([Parameter(Mandatory)][string] $Path)

    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = [System.IO.File]::OpenRead($Path)
    try { $hash = $sha.ComputeHash($stream) } finally { $stream.Dispose(); $sha.Dispose() }
    (($hash | ForEach-Object { $_.ToString('x2') }) -join '')
}

function New-BcDockyardStageFolder {
    # A fresh private folder for verified copies of .app files (see Copy-BcDockyardAppToStage). Under the per-user temp folder
    # (the server's bc-dockyard temp folder is restricted to the current user); removed by the caller.
    [CmdletBinding()]
    param()

    $path = Join-Path ([System.IO.Path]::GetTempPath()) ('bc-dockyard\stage-' + [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $path -Force
    $path
}

function Copy-BcDockyardAppToStage {
    <#
    .SYNOPSIS
        Copies one .app file into the stage folder and returns { Path; Sha256 } of the COPY.
    .DESCRIPTION
        Closes the time-of-check/time-of-use gap of apply: the hash is taken from the private copy, and the copy (not the
        original, which a build or another process may rewrite at any time) is what gets published. The file name is kept
        (one sub-folder per file) because BcContainerHelper and its logs show it.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string] $Path,
        [Parameter(Mandatory)][string] $Stage,
        [Parameter(Mandatory)][int] $Index
    )

    $folder = Join-Path $Stage ([string]$Index)
    $null = New-Item -ItemType Directory -Path $folder -Force
    $copy = Join-Path $folder ([System.IO.Path]::GetFileName($Path))
    [System.IO.File]::Copy($Path, $copy, $false)
    [pscustomobject]@{ Path = $copy; Sha256 = (Get-BcDockyardFileHash -Path $copy) }
}

function Test-BcDockyardFolderPath {
    <#
    .SYNOPSIS
        Validates an app folder: absolute local path, exists, 1-50 .app files (recursive, .alpackages ignored).
    .OUTPUTS
        { Valid; Message; Path; Files } where Files is an array of full paths (sorted by path).
    #>
    [CmdletBinding()]
    param([AllowEmptyString()][string] $Path = '')

    $fail = { param($m) [pscustomobject]@{ Valid = $false; Message = $m; Path = $Path; Files = @() } }

    if (-not $Path -or $Path -notmatch '^[A-Za-z]:\\') {
        return (& $fail 'folderPath must be an absolute local path such as C:\Apps (UNC paths and relative paths are not allowed).')
    }
    if ($Path -match '[\x00-\x1f<>|"?*]') {
        return (& $fail 'folderPath contains invalid characters.')
    }
    $full = [System.IO.Path]::GetFullPath($Path)
    try {
        if ((New-Object System.IO.DriveInfo($full.Substring(0, 1))).DriveType -eq [System.IO.DriveType]::Network) {
            return (& $fail 'folderPath is on a network drive; only local folders are allowed.')
        }
    }
    catch {
        return (& $fail "folderPath drive '$($full.Substring(0, 1)):' is not available.")
    }
    if (-not (Test-Path -LiteralPath $full -PathType Container)) {
        return (& $fail "Folder not found: $full")
    }

    # Manual walk instead of Get-ChildItem -Recurse: links (junctions, symbolic links) are never followed and are
    # refused, and .alpackages (downloaded symbols and dependencies, never something to publish) is not entered.
    $found = New-Object System.Collections.Generic.List[string]
    $reparse = [System.IO.FileAttributes]::ReparsePoint
    $pending = New-Object System.Collections.Generic.Stack[string]
    $pending.Push($full)
    $visited = 0
    while ($pending.Count -gt 0) {
        $dir = $pending.Pop()
        foreach ($item in (Get-ChildItem -LiteralPath $dir -Force)) {
            # Fixed cap so a drive or user profile cannot turn a read-only preview into a full disk walk.
            $visited++
            if ($visited -gt $script:BcDockyardMaxWalkEntries) {
                return (& $fail "The folder has more than $($script:BcDockyardMaxWalkEntries) entries; point folderPath at the folder that holds the .app files.")
            }
            if ($item.Attributes -band $reparse) {
                return (& $fail "'$($item.FullName)' is a link (reparse point); links are not allowed in an app folder.")
            }
            if ($item.PSIsContainer) {
                if ($item.Name -ne '.alpackages') { $pending.Push($item.FullName) }
            }
            elseif ($item.Extension -ieq '.app') { $found.Add($item.FullName) }
        }
    }
    $files = [string[]]$found.ToArray()
    [System.Array]::Sort($files, [System.StringComparer]::OrdinalIgnoreCase)

    if ($files.Count -eq 0) { return (& $fail 'No .app files found (.alpackages folders are ignored).') }
    if ($files.Count -gt $script:BcDockyardMaxApps) { return (& $fail "Found $($files.Count) .app files; at most $($script:BcDockyardMaxApps) are allowed per plan.") }

    $total = 0L
    foreach ($file in $files) {
        $violation = Get-BcDockyardReparseViolation -Path $file -Root $full
        if ($violation) { return (& $fail $violation) }
        $length = (Get-Item -LiteralPath $file -Force).Length
        if ($length -gt $script:BcDockyardMaxAppBytes) { return (& $fail "File '$file' is $length bytes; at most $($script:BcDockyardMaxAppBytes) bytes are allowed per .app file.") }
        $total += $length
    }
    if ($total -gt $script:BcDockyardMaxTotalBytes) { return (& $fail "The .app files total $total bytes; at most $($script:BcDockyardMaxTotalBytes) bytes are allowed per plan.") }
    [pscustomobject]@{ Valid = $true; Message = ''; Path = $full; Files = $files }
}

function Get-BcDockyardInstallPlanEntry {
    <#
    .SYNOPSIS
        Decides what to do with one .app file (port of Get-InstallPlanEntry). Pure: no container access.
    .DESCRIPTION
        Install / Upgrade / Skip. Downgrades are skipped: BC cannot install a lower version over a higher one.
        PublishedVersion is set when a version >= the file's is already published (never installed in an Install/Upgrade
        entry); the plan blocks such an entry.
        CurrentApps is the Get-BcContainerAppInfo -tenantSpecificProperties output (all publishers).
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] $Manifest,
        [AllowNull()][object[]] $CurrentApps = @(),
        [string] $File
    )

    $version = $null
    if (-not [version]::TryParse("$($Manifest.version)", [ref] $version)) {
        throw ("App '{0}' has an invalid version '{1}' in its manifest ({2})." -f $Manifest.name, $Manifest.version, $File)
    }

    $sameId = New-Object System.Collections.Generic.List[object]
    foreach ($a in $CurrentApps) {
        if ($a -and (Get-BcDockyardAppId -App $a) -eq "$($Manifest.id)") { $sameId.Add($a) }
    }
    $installed = $null
    $publishedVersion = $null   # highest published version >= the file's: BcContainerHelper would reuse it instead of the file
    foreach ($a in $sameId) {
        if (-not $installed -and (ConvertTo-BcDockyardBool $a.IsInstalled)) { $installed = $a }
        $published = $null
        if ([version]::TryParse("$($a.Version)", [ref] $published) -and $published -ge $version -and (-not $publishedVersion -or $published -gt $publishedVersion)) { $publishedVersion = $published }
    }

    $action = 'Install'
    $detail = 'new'
    $installedVersion = $null
    # Apply refuses Microsoft apps every time, so the preview must not promise them (Test Runner, Library Assert, ...).
    if ("$($Manifest.publisher)" -eq 'Microsoft') {
        $action = 'Skip'
        $detail = 'published by Microsoft; not managed by bc-dockyard'
        if ($installed) { $installedVersion = [version]"$($installed.Version)" }
    }
    elseif ($installed) {
        $installedVersion = [version]"$($installed.Version)"
        if ($version -gt $installedVersion) { $action = 'Upgrade'; $detail = "v$installedVersion -> v$version" }
        elseif ($version -eq $installedVersion) { $action = 'Skip'; $detail = 'same version installed' }
        else { $action = 'Skip'; $detail = "downgrade from v$installedVersion not supported" }
    }
    elseif ($publishedVersion -and $publishedVersion -eq $version) { $detail = 'already published, not installed' }
    elseif ($sameId.Count) { $detail = 'other version published' }

    [pscustomobject]@{
        File             = $File
        AppId            = "$($Manifest.id)"
        Name             = "$($Manifest.name)"
        Publisher        = "$($Manifest.publisher)"
        Version          = "$version"
        Action           = $action
        Detail           = $detail
        PublishedVersion = $(if ($publishedVersion) { "$publishedVersion" } else { $null })
        InstalledName    = $(if ($installed) { "$($installed.Name)" } else { $null })
        InstalledPublisher = $(if ($installed) { "$($installed.Publisher)" } else { $null })
        InstalledVersion = $(if ($installed) { "$installedVersion" } else { $null })
    }
}

function ConvertFrom-BcDockyardPlanJson {
    # Parses plan JSON produced by the matching Get-*Plan function and checks its envelope.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string] $PlanJson,
        [Parameter(Mandatory)][string] $Operation,
        [Parameter(Mandatory)][string] $Container,
        [Parameter(Mandatory)][string] $Tenant
    )

    try { $plan = $PlanJson | ConvertFrom-Json }
    catch { throw "The plan is not valid JSON: $($_.Exception.Message)" }
    if (-not $plan -or "$($plan.operation)" -ne $Operation) { throw "The plan is not an '$Operation' plan." }
    if ("$($plan.container)" -ne $Container) { throw "The plan was made for container '$($plan.container)', not '$Container'." }
    if ("$($plan.tenant)" -ne $Tenant) { throw "The plan was made for tenant '$($plan.tenant)', not '$Tenant'." }
    if (@($plan.blocked).Count -gt 0) { throw 'The plan is blocked and cannot be applied.' }
    if (-not "$($plan.fingerprint)") { throw 'The plan has no fingerprint.' }
    $plan
}

function Get-BcDockyardUninstallScope {
    # Lower-case ids of the selected apps plus every app that depends on one of them (any state).
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]] $Apps,
        [Parameter(Mandatory)][string[]] $AppId
    )

    $scope = New-Object System.Collections.Generic.List[string]
    foreach ($id in $AppId) { if (-not $scope.Contains($id)) { $scope.Add($id) } }
    foreach ($a in $Apps) {
        $aId = (Get-BcDockyardAppId -App $a).ToLowerInvariant()
        if ($scope.Contains($aId)) { continue }
        $deps = Get-BcDockyardAppDependencyId -App $a
        foreach ($dep in $deps) {
            if ($AppId -contains $dep) { $scope.Add($aId); break }
        }
    }
    , $scope.ToArray()
}

function Get-BcDockyardUninstallFingerprint {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]] $Apps,
        [Parameter(Mandatory)][string[]] $ScopeId,
        [Parameter(Mandatory)][string] $Container,
        [Parameter(Mandatory)][string] $Tenant,
        [Parameter(Mandatory)][bool] $Unpublish,
        [Parameter(Mandatory)][string[]] $AppId
    )

    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('operation=uninstall')
    $lines.Add("container=$Container")
    $lines.Add("tenant=$Tenant")
    $lines.Add("unpublish=$Unpublish")
    foreach ($id in $AppId) { $lines.Add("selected=$id") }
    foreach ($a in $Apps) {
        if ($ScopeId -contains (Get-BcDockyardAppId -App $a).ToLowerInvariant()) { $lines.Add('app=' + (Get-BcDockyardAppStateLine -App $a)) }
    }
    Get-BcDockyardStateFingerprint -Line $lines.ToArray()
}

function Get-BcDockyardInstallFingerprint {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]] $Apps,
        [Parameter(Mandatory)][object[]] $Files,
        [Parameter(Mandatory)][string[]] $AppId,
        [Parameter(Mandatory)][string] $Container,
        [Parameter(Mandatory)][string] $Tenant,
        [Parameter(Mandatory)][bool] $UnpublishOld
    )

    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('operation=install')
    $lines.Add("container=$Container")
    $lines.Add("tenant=$Tenant")
    $lines.Add("unpublishOld=$UnpublishOld")
    foreach ($f in $Files) { $lines.Add('file=' + "$($f.path)".ToLowerInvariant() + '|' + "$($f.sha256)") }
    foreach ($a in $Apps) {
        if ($AppId -contains (Get-BcDockyardAppId -App $a).ToLowerInvariant()) { $lines.Add('app=' + (Get-BcDockyardAppStateLine -App $a)) }
    }
    Get-BcDockyardStateFingerprint -Line $lines.ToArray()
}

function Get-BcDockyardReparseViolation {
    # $null, or a message when the file or any folder between the root and the file is a reparse point
    # (junction or symbolic link), which could point outside the previewed folder.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string] $Path,
        [Parameter(Mandatory)][string] $Root
    )

    $rootTrim = [System.IO.Path]::GetFullPath($Root).TrimEnd('\')
    $reparse = [System.IO.FileAttributes]::ReparsePoint
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    if ((Get-Item -LiteralPath $Path -Force).Attributes -band $reparse) {
        return "'$Path' is a link (reparse point); links are not allowed in an app folder."
    }
    $dir = Split-Path -Path $Path -Parent
    while ($dir -and $dir.Length -gt $rootTrim.Length) {
        if ((Get-Item -LiteralPath $dir -Force).Attributes -band $reparse) {
            return "'$dir' is a link (reparse point); links are not allowed in an app folder."
        }
        $dir = Split-Path -Path $dir -Parent
    }
    $null
}

function Assert-BcDockyardPlanFilePath {
    # Defense in depth for apply: the path must be an absolute, canonical .app path inside the previewed folder,
    # without traversal, .alpackages or reparse-point escape, and within the size limit.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string] $Path,
        [Parameter(Mandatory)][string] $Root
    )

    if ($Root -notmatch '^[A-Za-z]:\\') { throw "The plan has an invalid folder path '$Root'." }
    if ($Path -notmatch '^[A-Za-z]:\\' -or $Path -notmatch '\.app$') { throw "The plan contains an invalid file path '$Path'." }
    $full = [System.IO.Path]::GetFullPath($Path)
    if ($full -ne $Path) { throw "The plan contains a non-canonical file path '$Path' (traversal is not allowed)." }
    $rootFull = [System.IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    if (-not $full.StartsWith($rootFull, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "The plan contains a file outside the previewed folder: $Path"
    }
    if ($full -match '[\\/]\.alpackages[\\/]') { throw "The plan contains a file from an .alpackages folder: $Path" }
    $violation = Get-BcDockyardReparseViolation -Path $full -Root $Root
    if ($violation) { throw "The plan contains an unsafe file path. $violation" }
    if (Test-Path -LiteralPath $full -PathType Leaf) {
        if ((Get-Item -LiteralPath $full -Force).Length -gt $script:BcDockyardMaxAppBytes) { throw "File '$Path' exceeds the size limit." }
    }
}

function Assert-BcDockyardUninstallPlanInvariants {
    # Defense in depth, before the fingerprint check: the plan must be something the preview could have produced.
    [CmdletBinding()]
    param([Parameter(Mandatory)] $Plan)

    $appIds = [string[]]@($Plan.appIds | ForEach-Object { "$_".ToLowerInvariant() })
    if ($appIds.Count -lt 1 -or $appIds.Count -gt $script:BcDockyardMaxApps) { throw 'The plan has an invalid app list.' }
    foreach ($id in $appIds) { if ($id -notmatch $script:BcDockyardGuidPattern) { throw 'The plan contains an invalid app id.' } }

    $actions = @($Plan.actions)
    if ($actions.Count -lt 1 -or $actions.Count -gt (2 * $script:BcDockyardMaxApps)) { throw 'The plan has an invalid action list.' }
    $unpublish = ConvertTo-BcDockyardBool $Plan.unpublish
    foreach ($a in $actions) {
        if (@('uninstall', 'unpublish', 'none') -notcontains "$($a.action)") { throw "The plan contains an unknown action '$($a.action)'." }
        if ("$($a.action)" -eq 'unpublish' -and -not $unpublish) { throw 'The plan contains an unpublish step although unpublishing was not requested.' }
        $id = "$($a.appId)".ToLowerInvariant()
        if ($id -notmatch $script:BcDockyardGuidPattern) { throw 'The plan contains an invalid app id.' }
        if ($appIds -notcontains $id) { throw "The plan acts on an app that was not selected: $id" }
        foreach ($field in 'name', 'publisher', 'version') {
            $value = "$($a.$field)"
            if (-not $value -or $value.Length -gt 256) { throw "The plan contains an invalid app $field." }
        }
        if ("$($a.publisher)" -eq 'Microsoft') { throw "The plan refers to a Microsoft app ('$($a.name)'); Microsoft apps are never uninstalled or unpublished." }
    }
}

function Assert-BcDockyardInstallPlanInvariants {
    # Defense in depth, before the fingerprint check. Returns nothing; throws on the first violation.
    [CmdletBinding()]
    param([Parameter(Mandatory)] $Plan)

    $folder = "$($Plan.folderPath)"
    if ($folder -notmatch '^[A-Za-z]:\\') { throw "The plan has an invalid folder path '$folder'." }

    $files = @($Plan.files)
    if ($files.Count -lt 1 -or $files.Count -gt $script:BcDockyardMaxApps) { throw 'The plan has an invalid file list.' }
    $paths = New-Object System.Collections.Generic.List[string]
    foreach ($f in $files) {
        Assert-BcDockyardPlanFilePath -Path "$($f.path)" -Root $folder
        if ("$($f.appId)" -notmatch $script:BcDockyardGuidPattern) { throw 'The plan contains an invalid app id.' }
        if ("$($f.sha256)" -notmatch '^[0-9a-f]{64}$') { throw 'The plan contains an invalid file hash.' }
        $paths.Add("$($f.path)".ToLowerInvariant())
    }

    $actions = @($Plan.actions)
    if ($actions.Count -gt $script:BcDockyardMaxApps) { throw 'The plan has an invalid action list.' }
    $seen = New-Object System.Collections.Generic.List[string]
    foreach ($a in $actions) {
        if (@('install', 'upgrade') -notcontains "$($a.action)") { throw "The plan contains an unknown action '$($a.action)'." }
        if ("$($a.appId)" -notmatch $script:BcDockyardGuidPattern) { throw 'The plan contains an invalid app id.' }
        $id = "$($a.appId)".ToLowerInvariant()
        if ($seen.Contains($id)) { throw "The plan contains more than one action for app id $id." }
        $seen.Add($id)
        Assert-BcDockyardPlanFilePath -Path "$($a.file)" -Root $folder
        if ($paths -notcontains "$($a.file)".ToLowerInvariant()) { throw "The plan refers to a file that is not part of it: $($a.file)" }
        foreach ($field in 'name', 'publisher', 'version') {
            $value = "$($a.$field)"
            if (-not $value -or $value.Length -gt 256) { throw "The plan contains an invalid app $field." }
        }
        if ("$($a.publisher)" -eq 'Microsoft' -or "$($a.installedPublisher)" -eq 'Microsoft') { throw "The plan refers to a Microsoft app ('$($a.name)'); Microsoft apps are never installed or upgraded with this server." }
    }
}

function Invoke-BcDockyardInstallActions {
    # The publish and unpublish steps of a verified install plan. -Staged maps each plan file (lower-case path) to its
    # verified copy. Not exported.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string] $Name,
        [Parameter(Mandatory)][string] $Tenant,
        [Parameter(Mandatory)] $Plan,
        [Parameter(Mandatory)][hashtable] $Staged,
        [Parameter(Mandatory)][bool] $UnpublishOld
    )

    $n = $Name
    $plan = $Plan
    $unpublishOld = $UnpublishOld
    $perApp = New-Object System.Collections.Generic.List[object]
    $failed = $false
    foreach ($a in @($plan.actions)) {
        $result = [ordered]@{ appId = "$($a.appId)"; name = "$($a.name)"; version = "$($a.version)"; action = "$($a.action)"; outcome = $null; error = $null }
        if ($failed) { $result.outcome = 'notRun' }
        else {
            try {
                # -install and -upgrade together: BcContainerHelper chooses install vs. data upgrade from the tenant's
                # ExtensionDataVersion. No -ignoreIfAppExists: it would skip publishing the staged file and install the old
                # package; the preview blocks that case (D62).
                $appFile = $Staged["$($a.file)".ToLowerInvariant()]
                if (-not $appFile) { throw "No verified copy of '$($a.file)'." }
                $null = Publish-BcContainerApp -containerName $n -appFile $appFile -tenant $Tenant -skipVerification -sync -install -upgrade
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
