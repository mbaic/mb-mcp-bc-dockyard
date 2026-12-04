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

function global:UnInstall-BcContainerApp {
    Param (
        [string] $containerName,
        [Parameter(Mandatory = $false)]
        [string] $tenant = "default",
        [Alias("appName")]
        [Parameter(Mandatory = $true)]
        [string] $name,
        [Parameter(Mandatory = $false)]
        [Alias("appPublisher")]
        [string] $publisher,
        [Alias("appVersion")]
        [Parameter(Mandatory = $false)]
        [string] $version,
        [switch] $doNotSaveData,
        [switch] $doNotSaveSchema,
        [switch] $Force
    )
}

function global:UnPublish-BcContainerApp {
    Param (
        [string] $containerName,
        [Parameter(Mandatory = $false)]
        [string] $tenant = "default",
        [Alias("appName")]
        [Parameter(Mandatory = $true)]
        [string] $name,
        [Alias("appPublisher")]
        [Parameter(Mandatory = $false)]
        [string] $publisher,
        [Alias("appVersion")]
        [Parameter(Mandatory = $false)]
        [string] $version,
        [switch] $unInstall,
        [switch] $doNotSaveData,
        [switch] $doNotSaveSchema,
        [switch] $force
    )
}

function global:Publish-BcContainerApp {
    Param (
        [string] $containerName = "",
        [Parameter(Mandatory = $true)]
        $appFile,
        [switch] $skipVerification,
        [switch] $ignoreIfAppExists,
        [switch] $sync,
        [Parameter(Mandatory = $false)]
        [ValidateSet('Add', 'Clean', 'Development', 'ForceSync')]
        [string] $syncMode,
        [switch] $install,
        [switch] $upgrade,
        [Parameter(Mandatory = $false)]
        [string] $tenant = "default",
        [ValidateSet('Extension', 'SymbolsOnly')]
        [string] $packageType = 'Extension',
        [Parameter(Mandatory = $false)]
        [ValidateSet('Global', 'Tenant')]
        [string] $scope,
        [switch] $useDevEndpoint,
        [pscredential] $credential,
        [string] $language = "",
        [string[]] $includeOnlyAppIds = @(),
        [string] $copyInstalledAppsToFolder = "",
        [hashtable] $replaceDependencies = $null,
        [hashtable[]] $internalsVisibleTo = $null,
        [ValidateSet('Ignore', 'True', 'False', 'Check')]
        [string] $ShowMyCode = "Ignore",
        [switch] $replacePackageId,
        [string] $PublisherAzureActiveDirectoryTenantId,
        [Hashtable] $bcAuthContext,
        [string] $environment,
        [switch] $checkAlreadyInstalled,
        [ValidateSet('default', 'ignore', 'strict')]
        [string] $dependencyPublishingOption = "default",
        [switch] $excludeRuntimePackages
    )
}

function global:Sort-AppFilesByDependencies {
    Param (
        [Parameter(Mandatory = $false)]
        [string] $containerName = "",
        [Parameter(Mandatory = $false)]
        [string[]] $appFiles,
        [string[]] $includeOnlyAppIds = @(),
        $excludeInstalledApps = @(),
        [Parameter(Mandatory = $false)]
        [ref] $unknownDependencies,
        [switch] $excludeRuntimePackages,
        [switch] $includeSystemDependencies,
        [switch] $includeDependencyVersion
    )
}

function global:Get-AppJsonFromAppFile {
    Param (
        [Parameter(Mandatory = $true)]
        [string] $appFile
    )
}
