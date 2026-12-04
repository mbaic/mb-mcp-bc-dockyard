# Runs PSScriptAnalyzer on src/BcDockyard: errors fail the job, warnings become annotations.
[CmdletBinding()]
param([string] $Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path)

$ErrorActionPreference = 'Stop'
Install-Module PSScriptAnalyzer -Force -Scope CurrentUser -SkipPublisherCheck
Import-Module PSScriptAnalyzer

$results = @(Invoke-ScriptAnalyzer -Path (Join-Path $Root 'src\BcDockyard') -Recurse -Severity Error, Warning)
$errorCount = 0
foreach ($r in $results) {
    $relative = $r.ScriptPath.Substring($Root.Length).TrimStart('\', '/')
    if ($r.Severity -eq 'Error') {
        Write-Host "::error file=$relative,line=$($r.Line)::$($r.RuleName): $($r.Message)"
        $errorCount++
    }
    else {
        Write-Host "::warning file=$relative,line=$($r.Line)::$($r.RuleName): $($r.Message)"
    }
}
Write-Host "PSScriptAnalyzer: $errorCount error(s), $(@($results).Count - $errorCount) warning(s)."
if ($errorCount -gt 0) { exit 1 }
