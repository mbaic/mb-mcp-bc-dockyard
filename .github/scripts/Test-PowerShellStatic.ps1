# Parses every PowerShell file under src/ and tests/ and asserts UTF-8 BOM.
# Runs on Windows PowerShell 5.1 and PowerShell 7 (the file itself must stay 5.1 compatible).
[CmdletBinding()]
param([string] $Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path)

$ErrorActionPreference = 'Stop'
Write-Host "Host: PowerShell $($PSVersionTable.PSVersion)"

$files = @('src', 'tests') |
    ForEach-Object { Join-Path $Root $_ } |
    Where-Object { Test-Path $_ } |
    ForEach-Object { Get-ChildItem -Path $_ -Recurse -File -Include *.ps1, *.psm1, *.psd1 }

$failures = 0
foreach ($file in $files) {
    $relative = $file.FullName.Substring($Root.Length).TrimStart('\', '/')

    $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
    if ($bytes.Length -lt 3 -or $bytes[0] -ne 0xEF -or $bytes[1] -ne 0xBB -or $bytes[2] -ne 0xBF) {
        Write-Host "::error file=$relative::Missing UTF-8 BOM"
        $failures++
    }

    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref] $tokens, [ref] $errors)
    foreach ($e in $errors) {
        Write-Host "::error file=$relative,line=$($e.Extent.StartLineNumber)::$($e.Message)"
        $failures++
    }
}

Write-Host "Checked $(@($files).Count) file(s), $failures problem(s)."
if ($failures -gt 0) { exit 1 }
