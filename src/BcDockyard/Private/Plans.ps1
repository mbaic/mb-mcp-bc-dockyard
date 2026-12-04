# Helpers shared by the uninstall and install plans. Windows PowerShell 5.1 compatible.

$script:BcDockyardGuidPattern = '^[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$'
$script:BcDockyardMaxApps = 50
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

function Get-BcDockyardAppStateLine {
    # One canonical line per app for the state fingerprint. Host independent (no JSON).
    [CmdletBinding()]
    param($App)

    '{0}|{1}|{2}|{3}|{4}|{5}' -f "$($App.AppId)".ToLowerInvariant(), "$($App.Name)", "$($App.Publisher)", "$($App.Version)",
    (ConvertTo-BcDockyardBool $App.IsInstalled), (ConvertTo-BcDockyardBool $App.IsPublished)
}

function Get-BcDockyardStateFingerprint {
    <#
    .SYNOPSIS
        SHA-256 (lower-case hex) over the ordinal-sorted canonical lines of the relevant state.
    .DESCRIPTION
        Lines, not JSON: ConvertTo-Json output differs between Windows PowerShell 5.1 and PowerShell 7, and the
        preview and the apply step may run on different hosts (fallback policy).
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
    while ($pending.Count -gt 0) {
        $dir = $pending.Pop()
        foreach ($item in (Get-ChildItem -LiteralPath $dir -Force)) {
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
        if ($a -and "$($a.AppId)" -eq "$($Manifest.id)") { $sameId.Add($a) }
    }
    $installed = $null
    $samePublished = $false
    foreach ($a in $sameId) {
        if (-not $installed -and (ConvertTo-BcDockyardBool $a.IsInstalled)) { $installed = $a }
        $published = $null
        if ([version]::TryParse("$($a.Version)", [ref] $published) -and $published -eq $version) { $samePublished = $true }
    }

    $action = 'Install'
    $detail = 'new'
    $installedVersion = $null
    if ($installed) {
        $installedVersion = [version]"$($installed.Version)"
        if ($version -gt $installedVersion) { $action = 'Upgrade'; $detail = "v$installedVersion -> v$version" }
        elseif ($version -eq $installedVersion) { $action = 'Skip'; $detail = 'same version installed' }
        else { $action = 'Skip'; $detail = "downgrade from v$installedVersion not supported" }
    }
    elseif ($samePublished) { $detail = 'already published, not installed' }
    elseif ($sameId.Count) { $detail = 'other version published' }

    [pscustomobject]@{
        File             = $File
        AppId            = "$($Manifest.id)"
        Name             = "$($Manifest.name)"
        Publisher        = "$($Manifest.publisher)"
        Version          = "$version"
        Action           = $action
        Detail           = $detail
        SamePublished    = $samePublished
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
        $aId = "$($a.AppId)".ToLowerInvariant()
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
        if ($ScopeId -contains "$($a.AppId)".ToLowerInvariant()) { $lines.Add('app=' + (Get-BcDockyardAppStateLine -App $a)) }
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
        if ($AppId -contains "$($a.AppId)".ToLowerInvariant()) { $lines.Add('app=' + (Get-BcDockyardAppStateLine -App $a)) }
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
    foreach ($a in $actions) {
        if (@('install', 'upgrade') -notcontains "$($a.action)") { throw "The plan contains an unknown action '$($a.action)'." }
        if ("$($a.appId)" -notmatch $script:BcDockyardGuidPattern) { throw 'The plan contains an invalid app id.' }
        Assert-BcDockyardPlanFilePath -Path "$($a.file)" -Root $folder
        if ($paths -notcontains "$($a.file)".ToLowerInvariant()) { throw "The plan refers to a file that is not part of it: $($a.file)" }
        foreach ($field in 'name', 'publisher', 'version') {
            $value = "$($a.$field)"
            if (-not $value -or $value.Length -gt 256) { throw "The plan contains an invalid app $field." }
        }
        if ("$($a.publisher)" -eq 'Microsoft') { throw "The plan refers to a Microsoft app ('$($a.name)'); Microsoft apps are never installed or upgraded with this server." }
    }
}
