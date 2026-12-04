<#
.SYNOPSIS
    Child-process entry point of the bc-dockyard MCP server: runs ONE allowlisted operation and writes a JSON result file.
.DESCRIPTION
    The server starts this script as a child process (pwsh 7.6+, fallback Windows PowerShell 5.1), writes the request to
    stdin and reads the result from -ResultPath. Request (UTF-8 JSON on stdin):

        { "operation": "<name from the allowlist>", "parameters": { "<Parameter>": <value>, ... } }

    Result file (UTF-8 without BOM):

        { "ok": true,  "data": <result>, "warnings": [] }
        { "ok": false, "error": { "message": "...", "type": "ExceptionTypeName", "hint": "..." | null } }

    Exit code 0 whenever a result file was written (also for handled failures); non-zero only when the runner itself
    crashed before it could write one. Whatever the operation prints to stdout or stderr is noise: only the file counts.
    Must stay Windows PowerShell 5.1 compatible.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ResultPath
)

# Child process only: these preferences never leak into a caller.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-StrictMode -Off

# Operation allowlist: operation -> module function + the parameters it may receive (type, required, max length).
# Nothing outside this table can be invoked: no free-form commands, scripts or parameter names.
$BcDockyardMaxRequestChars = 1048576
$string = @{ Type = 'string'; MaxLength = 1024 }
$allowlist = @{
    list_containers        = @{ Function = 'Get-BcDockyardContainer'; Parameters = @{} }
    get_container_status   = @{ Function = 'Get-BcDockyardContainerStatus'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true } } }
    get_container_logs     = @{ Function = 'Get-BcDockyardContainerLog'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true }; Lines = @{ Type = 'int' } } }
    get_event_log_errors   = @{ Function = 'Get-BcDockyardEventLogError'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true }; Count = @{ Type = 'int' } } }
    get_api_access_info    = @{ Function = 'Get-BcDockyardApiInfo'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true }; Tenant = @{ Type = 'string'; MaxLength = 64 } } }
    list_apps              = @{ Function = 'Get-BcDockyardApp'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true }; Tenant = @{ Type = 'string'; MaxLength = 64 }; ExcludeMicrosoft = @{ Type = 'bool' } } }
    restart_container      = @{ Function = 'Restart-BcDockyardContainer'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true } } }
    stop_container         = @{ Function = 'Stop-BcDockyardContainer'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true } } }
    preview_uninstall_apps = @{ Function = 'Get-BcDockyardUninstallPlan'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true }; Tenant = @{ Type = 'string'; MaxLength = 64 }; AppId = @{ Type = 'string[]'; MaxLength = 64; MaxCount = 50; Required = $true }; Unpublish = @{ Type = 'bool' } } }
    uninstall_apps         = @{ Function = 'Invoke-BcDockyardUninstall'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true }; Tenant = @{ Type = 'string'; MaxLength = 64 }; PlanJson = @{ Type = 'string'; MaxLength = 1048576; Required = $true } } }
    preview_install_apps   = @{ Function = 'Get-BcDockyardInstallPlan'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true }; Tenant = @{ Type = 'string'; MaxLength = 64 }; FolderPath = @{ Type = 'string'; MaxLength = 1024; Required = $true }; UnpublishOld = @{ Type = 'bool' } } }
    install_apps           = @{ Function = 'Invoke-BcDockyardInstall'; Parameters = @{ Name = @{ Type = 'string'; MaxLength = 64; Required = $true }; Tenant = @{ Type = 'string'; MaxLength = 64 }; PlanJson = @{ Type = 'string'; MaxLength = 1048576; Required = $true } } }
}

function Read-RunnerRequest {
    # stdin as UTF-8 (the console code page would mangle non-ASCII text in Windows PowerShell 5.1).
    $reader = New-Object System.IO.StreamReader([Console]::OpenStandardInput(), (New-Object System.Text.UTF8Encoding($false)))
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function ConvertTo-RunnerValue {
    # Checks one request value against its allowlist entry and returns the typed value.
    param([string] $Operation, [string] $Parameter, $Spec, $Value)

    $bad = { param($why) throw "Parameter '$Parameter' of operation '$Operation' $why." }
    if ($null -eq $Value) { & $bad 'must not be null' }
    switch ($Spec.Type) {
        'string' {
            if ($Value -isnot [string]) { & $bad 'must be a string' }
            if ($Value.Length -gt $Spec.MaxLength) { & $bad "is longer than $($Spec.MaxLength) characters" }
            return [string]$Value
        }
        'int' {
            if ($Value -isnot [int] -and $Value -isnot [long]) { & $bad 'must be an integer' }
            if ($Value -lt -2147483648 -or $Value -gt 2147483647) { & $bad 'is out of range' }
            return [int]$Value
        }
        'bool' {
            if ($Value -isnot [bool]) { & $bad 'must be true or false' }
            return [bool]$Value
        }
        'string[]' {
            if ($Value -isnot [System.Array]) { & $bad 'must be an array of strings' }
            if ($Value.Count -gt $Spec.MaxCount) { & $bad "has more than $($Spec.MaxCount) items" }
            $items = New-Object System.Collections.Generic.List[string]
            foreach ($item in $Value) {
                if ($item -isnot [string]) { & $bad 'must contain only strings' }
                if ($item.Length -gt $Spec.MaxLength) { & $bad "has an item longer than $($Spec.MaxLength) characters" }
                $items.Add([string]$item)
            }
            return , $items.ToArray()
        }
    }
}

function Write-RunnerResult {
    param([Parameter(Mandatory)] $Envelope)
    # ConvertTo-Json -InputObject keeps arrays as arrays (also with 0 or 1 element).
    $json = ConvertTo-Json -InputObject $Envelope -Depth 8 -Compress
    [System.IO.File]::WriteAllText($script:ResultPath, $json, (New-Object System.Text.UTF8Encoding($false)))
}

# A result path the runner cannot write to is a runner crash (non-zero exit), not a handled failure.
try {
    if (-not [System.IO.Path]::IsPathRooted($ResultPath) -or -not (Test-Path -LiteralPath (Split-Path -Path $ResultPath -Parent) -PathType Container)) {
        throw "ResultPath must be an absolute path in an existing folder: $ResultPath"
    }
}
catch {
    [Console]::Error.WriteLine("bc-dockyard runner: $($_.Exception.Message)")
    exit 2
}

try {
    $raw = Read-RunnerRequest
    if (-not $raw -or -not $raw.Trim()) { throw 'The request on stdin is empty.' }
    if ($raw.Length -gt $BcDockyardMaxRequestChars) { throw 'The request is too large.' }
    try { $request = $raw | ConvertFrom-Json } catch { throw "The request is not valid JSON: $($_.Exception.Message)" }
    if ($request -isnot [System.Management.Automation.PSCustomObject]) { throw 'The request must be a JSON object.' }
    foreach ($property in $request.PSObject.Properties) {
        if (@('operation', 'parameters') -notcontains $property.Name) { throw "Unknown request property '$($property.Name)'." }
    }

    $operation = $request.operation
    if ($operation -isnot [string] -or $operation -notmatch '^[a-z][a-z_]{0,63}$') { throw 'The request needs an operation name (string).' }
    if (-not $allowlist.ContainsKey($operation)) { throw "Unknown operation '$operation'." }
    $entry = $allowlist[$operation]

    # Build the splat from allowlisted parameter names only.
    $splat = @{}
    if ($null -ne $request.parameters) {
        if ($request.parameters -isnot [System.Management.Automation.PSCustomObject]) { throw 'parameters must be a JSON object.' }
        foreach ($property in $request.parameters.PSObject.Properties) {
            $canonical = $null
            foreach ($name in $entry.Parameters.Keys) { if ($name -ieq $property.Name) { $canonical = $name; break } }
            if (-not $canonical) { throw "Unknown parameter '$($property.Name)' for operation '$operation'." }
            if ($splat.ContainsKey($canonical)) { throw "Parameter '$canonical' is given twice." }
            $splat[$canonical] = ConvertTo-RunnerValue -Operation $operation -Parameter $canonical -Spec $entry.Parameters[$canonical] -Value $property.Value
        }
    }
    foreach ($name in $entry.Parameters.Keys) {
        if ($entry.Parameters[$name].Required -and -not $splat.ContainsKey($name)) { throw "Operation '$operation' needs the parameter '$name'." }
    }

    Import-Module (Join-Path $PSScriptRoot 'BcDockyard.psd1') -Force

    # Keep the LAST output object: module functions return one object or one array (`, $array`); anything else
    # a command wrote to the output stream is noise and only counted.
    # Collected with @() instead of ForEach-Object: Windows PowerShell 5.1 serializes an empty array that went through
    # `$_` as {"value":[],"Count":0}.
    $results = @(& $entry.Function @splat)
    $outputCount = $results.Count
    $data = $null
    if ($outputCount -gt 0) { $data = $results[$outputCount - 1] }
    if ($data -is [System.Management.Automation.PSObject] -and $data.BaseObject -is [System.Array]) { $data = $data.BaseObject }
    $warnings = New-Object System.Collections.Generic.List[string]
    if ($outputCount -gt 1) { $warnings.Add("Ignored $($outputCount - 1) unexpected output object(s) before the result.") }

    Write-RunnerResult -Envelope ([ordered]@{ ok = $true; data = $data; warnings = $warnings.ToArray() })
    exit 0
}
catch {
    $message = $_.Exception.Message
    $hint = $null
    try {
        $module = Get-Module -Name BcDockyard
        if ($module) { $hint = & $module { param($m) Get-BcDockyardHint -Message $m } $message }
    }
    catch { $hint = $null }
    try {
        Write-RunnerResult -Envelope ([ordered]@{
                ok    = $false
                error = [ordered]@{ message = $message; type = $_.Exception.GetType().Name; hint = $hint }
            })
        exit 0
    }
    catch {
        [Console]::Error.WriteLine("bc-dockyard runner: could not write the result file: $($_.Exception.Message)")
        exit 3
    }
}
