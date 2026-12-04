# Stubs for the BcContainerHelper commands used by the module (unit tests must not need BcContainerHelper or Docker).
# Each stub copies the REAL signature: parameter names, types and whether the function is an advanced function
# ([CmdletBinding()]). Non-advanced real functions are non-advanced here, so passing -ErrorAction (or any other
# common parameter) to them fails in the unit tests exactly as it does against the real module.
# BcContainerHelper.Contract.Tests.ps1 compares every stub with the real function of the pinned version, so the
# stubs cannot drift. Keep this file dot-sourceable and free of other code: the contract test parses it (AST).

function global:Get-BcContainers {
    Param (
        [switch] $includeLabels
    )
}

function global:Get-BcContainerAppInfo {
    Param (
        [Parameter(Position = 0)]
        [string] $containerName,
        [Parameter(Mandatory = $false, ParameterSetName = 'Original')]
        [string] $tenant = "",
        [Parameter(Mandatory = $true, ParameterSetName = 'AppFile')]
        [string] $appFilePath,
        [Parameter(Mandatory = $false, ParameterSetName = 'Original')]
        [switch] $symbolsOnly,
        [Parameter(Mandatory = $false, ParameterSetName = 'Original')]
        [switch] $tenantSpecificProperties,
        [Parameter(Mandatory = $false, ParameterSetName = 'Original')]
        [ValidateSet('None', 'DependenciesFirst', 'DependenciesLast')]
        [string] $sort = 'None',
        [Parameter(Mandatory = $false, ParameterSetName = 'Original')]
        [switch] $publishedOnly,
        [Parameter(Mandatory = $false, ParameterSetName = 'Original')]
        [switch] $installedOnly,
        [Parameter(Mandatory = $false)]
        [switch] $useNewFormat
    )
}

function global:Remove-BcContainerSession {
    [CmdletBinding()]
    Param (
        [Parameter(Mandatory = $false, ValueFromPipeline)]
        [string] $containerName,
        [switch] $killPsSessionProcess
    )
}

function global:Get-BcContainerServerConfiguration {
    Param (
        [String] $ContainerName
    )
}

function global:Invoke-ScriptInBcContainer {
    Param (
        [string] $containerName,
        [Parameter(Mandatory = $true)]
        [ScriptBlock] $scriptblock,
        [Parameter(Mandatory = $false)]
        [Object[]] $argumentList,
        [bool] $useSession,
        [bool] $usePwsh
    )
}

function global:Get-BcContainerIpAddress {
    [CmdletBinding()]
    Param (
        [string] $containerName,
        [Parameter(Mandatory = $false)]
        [string] $networkName = ""
    )
}

function global:Restart-BcContainer {
    [CmdletBinding()]
    Param (
        [Parameter(Mandatory = $false, ValueFromPipeline)]
        [string] $containerName,
        [switch] $renewBindings,
        [int] $timeout = 1800
    )
}

function global:Stop-BcContainer {
    [CmdletBinding()]
    Param (
        [Parameter(Mandatory = $false, ValueFromPipeline)]
        [string] $containerName
    )
}
