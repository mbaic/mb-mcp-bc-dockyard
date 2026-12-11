BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')
    Import-BcDockyardForTest
}

AfterAll {
    Remove-BcDockyardForTest
}

Describe 'BcDockyard module surface' {
    It 'has a valid manifest' {
        { Test-ModuleManifest -Path (Join-Path $script:ModuleRoot 'BcDockyard.psd1') -ErrorAction Stop } | Should -Not -Throw
    }

    It 'exports exactly the Phase 1 functions' {
        $expected = @(
            'Get-BcDockyardApiInfo', 'Get-BcDockyardApp', 'Get-BcDockyardContainer', 'Get-BcDockyardContainerLog',
            'Get-BcDockyardContainerStatus', 'Get-BcDockyardEventLogError', 'Restart-BcDockyardContainer', 'Stop-BcDockyardContainer',
            'Get-BcDockyardInstallPlan', 'Get-BcDockyardUninstallPlan', 'Invoke-BcDockyardInstall', 'Invoke-BcDockyardUninstall'
        )
        $actual = @((Get-Command -Module BcDockyard).Name | Sort-Object)
        (@($expected | Sort-Object) -join ',') | Should -Be ($actual -join ',')
    }

    It 'does not export any excluded operation (plan 5.5)' {
        $excluded = 'Remove-BcDockyard*', 'Start-BcDockyard*', 'Import-BcDockyard*', 'Backup-BcDockyard*', 'Restore-BcDockyard*',
        'Copy-BcDockyard*', 'Clear-BcDockyard*', 'Set-BcDockyard*', 'Enable-BcDockyard*', 'Invoke-BcDockyardCommand*', 'Invoke-BcDockyardScript*'
        foreach ($pattern in $excluded) {
            @(Get-Command -Module BcDockyard -Name $pattern -ErrorAction SilentlyContinue).Count | Should -Be 0
        }
    }

    It 'uses approved verbs and [CmdletBinding()] on every exported function' {
        foreach ($command in Get-Command -Module BcDockyard) {
            $command.CmdletBinding | Should -BeTrue
            @(Get-Verb -Verb ($command.Name.Split('-')[0])).Count | Should -Be 1
        }
    }
}

Describe 'Module source rules' {
    BeforeAll {
        $script:Files = @(Get-BcDockyardModuleFile)
        $script:Uses = Get-BcDockyardCommandUse -Path $script:Files
    }

    It 'finds the module source files' {
        $script:Files.Count | Should -BeGreaterThan 8
    }

    It 'turns strict mode off at module scope' {
        (Get-Content -Path (Join-Path $script:ModuleRoot 'BcDockyard.psm1') -Raw) | Should -Match '(?m)^Set-StrictMode -Off'
    }

    It 'never passes a common parameter to a BcContainerHelper command' {
        $stubNames = Get-BcDockyardStubName
        $offenders = @($script:Uses | Where-Object { $stubNames -contains $_.Name } | ForEach-Object {
                $use = $_
                foreach ($p in $use.Parameters) {
                    if ($script:CommonParameterName -contains $p) { "$($use.File):$($use.Line) $($use.Name) -$p" }
                }
            })
        $offenders -join '; ' | Should -Be ''
    }

    It 'detects a common parameter on a non-advanced BcContainerHelper function (positive control)' {
        $uses = Get-BcDockyardCommandUse -Text 'Get-BcContainerAppInfo -containerName x -ErrorAction Stop'
        $uses.Count | Should -Be 1
        $uses[0].Name | Should -Be 'Get-BcContainerAppInfo'
        $script:CommonParameterName -contains $uses[0].Parameters[1] | Should -BeTrue
    }

    It 'never uses -doNotSaveData, docker.exe, exit, Read-Host or Write-Host' {
        foreach ($use in $script:Uses) {
            $use.Name | Should -Not -BeIn @('Read-Host', 'Write-Host', 'docker.exe', 'exit')
            ($use.Parameters -contains 'doNotSaveData') | Should -BeFalse
        }
        foreach ($file in $script:Files) {
            $text = Get-Content -Path $file -Raw
            $text | Should -Not -Match '(?im)^\s*exit\b'
            $text | Should -Not -Match 'docker\.exe'
            $text | Should -Not -Match '(?i)doNotSaveData'
        }
    }

    It 'passes -tenantSpecificProperties whenever it queries app info' {
        foreach ($use in @($script:Uses | Where-Object { $_.Name -eq 'Get-BcContainerAppInfo' })) {
            ($use.Parameters -contains 'tenantSpecificProperties') | Should -BeTrue
        }
    }
}
