# Runs a Pester 5 suite from tests/BcDockyard.Tests and writes JUnit results.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('unit', 'contract')][string] $Suite,
    [Parameter(Mandatory)][string] $ResultPath
)

$ErrorActionPreference = 'Stop'
Install-Module Pester -MinimumVersion 5.5.0 -Force -Scope CurrentUser -SkipPublisherCheck
Import-Module Pester -MinimumVersion 5.5.0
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
