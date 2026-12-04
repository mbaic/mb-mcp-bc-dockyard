@{
    RootModule        = 'BcDockyard.psm1'
    ModuleVersion     = '0.1.0'
    GUID              = '6b1f6f0e-3c5a-4a55-9d57-0f6a3f3c9b21'
    Author            = 'mbaic'
    Description       = 'Non-interactive BcContainerHelper operations for the bc-dockyard MCP server.'
    PowerShellVersion = '5.1'
    FunctionsToExport = @(
        'Get-BcDockyardContainer'
        'Get-BcDockyardContainerStatus'
        'Get-BcDockyardContainerLog'
        'Get-BcDockyardEventLogError'
        'Get-BcDockyardApiInfo'
        'Get-BcDockyardApp'
        'Restart-BcDockyardContainer'
        'Stop-BcDockyardContainer'
        'Get-BcDockyardUninstallPlan'
        'Invoke-BcDockyardUninstall'
        'Get-BcDockyardInstallPlan'
        'Invoke-BcDockyardInstall'
    )
    CmdletsToExport   = @()
    VariablesToExport = @()
    AliasesToExport   = @()
}
