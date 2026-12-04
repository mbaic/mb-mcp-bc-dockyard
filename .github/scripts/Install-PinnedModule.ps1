# Installs a PowerShell Gallery module at the exact version pinned in .github/pins.psd1
# (or the latest version with -Latest, used only by the report-only drift workflow).
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Pester', 'PSScriptAnalyzer', 'BcContainerHelper')][string] $Name,
    [switch] $Latest
)

$ErrorActionPreference = 'Stop'
$pins = Import-PowerShellDataFile (Join-Path $PSScriptRoot '..\pins.psd1')

if ($Latest) {
    Install-Module $Name -Force -Scope CurrentUser -SkipPublisherCheck -AllowClobber
    $module = Get-Module -ListAvailable $Name | Sort-Object Version -Descending | Select-Object -First 1
    Write-Host "$Name (latest): $($module.Version)"
}
else {
    $version = $pins[$Name]
    Install-Module $Name -RequiredVersion $version -Force -Scope CurrentUser -SkipPublisherCheck -AllowClobber
    Write-Host "$Name (pinned): $version"
}
