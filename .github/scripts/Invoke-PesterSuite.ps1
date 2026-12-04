# Runs a Pester suite from tests/BcDockyard.Tests (pinned Pester version) and writes JUnit results.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('unit', 'contract')][string] $Suite,
    [Parameter(Mandatory)][string] $ResultPath
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Install-PinnedModule.ps1') -Name Pester
$pins = Import-PowerShellDataFile (Join-Path $PSScriptRoot '..\pins.psd1')
Import-Module Pester -RequiredVersion $pins.Pester
Write-Host "Host: PowerShell $($PSVersionTable.PSVersion); Pester $((Get-Module Pester).Version)"

$testRoot = Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path 'tests\BcDockyard.Tests'
$contractFile = Join-Path $testRoot 'BcContainerHelper.Contract.Tests.ps1'

$config = New-PesterConfiguration
if ($Suite -eq 'unit') {
    $config.Run.Path = $testRoot
    $config.Run.ExcludePath = $contractFile
}
else {
    $config.Run.Path = $contractFile
}
$config.Run.Exit = $true
$config.Output.Verbosity = 'Detailed'
$config.TestResult.Enabled = $true
$config.TestResult.OutputFormat = 'JUnitXml'
$config.TestResult.OutputPath = $ResultPath

Invoke-Pester -Configuration $config
