BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')
    Import-BcDockyardForTest
    Initialize-FakeDocker
}

AfterAll {
    Remove-FakeDocker
    Remove-BcDockyardForTest
}

Describe 'Get-BcDockyardApp' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bcstopped;exited'
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev'; 'bcstopped' }
        Mock -ModuleName BcDockyard Remove-BcContainerSession { }
        $global:BcdCalls = 0
    }

    AfterEach {
        Remove-Variable -Name BcdCalls -Scope Global -ErrorAction SilentlyContinue
    }

    It 'queries with -tenantSpecificProperties and the tenant, and never with common parameters' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo { }
        $null = Get-BcDockyardApp -Name 'bcdev' -Tenant 'tenant1'
        Should -Invoke -CommandName Get-BcContainerAppInfo -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter {
            $containerName -eq 'bcdev' -and $tenant -eq 'tenant1' -and $tenantSpecificProperties
        }
    }

    It 'defaults the tenant to default' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo { }
        $null = Get-BcDockyardApp -Name 'bcdev'
        Should -Invoke -CommandName Get-BcContainerAppInfo -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $tenant -eq 'default' }
    }

    It 'uses a stub that rejects unknown parameters (sanity check of the test double)' {
        { Get-BcContainerAppInfo -containerName x -noSuchParameter } | Should -Throw
    }

    It 'maps properties, sorts by publisher, name, version and serializes cleanly' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = 'bbbbbbbb-0000-0000-0000-000000000002'; Name = 'Zeta'; Publisher = 'Contoso'; Version = [version]'1.10.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced' }
            [pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-000000000001'; Name = 'Alpha'; Publisher = 'Contoso'; Version = [version]'1.9.0.0'; IsInstalled = $false; IsPublished = $true; SyncState = 'NotSynced' }
            [pscustomobject]@{ AppId = 'cccccccc-0000-0000-0000-000000000003'; Name = 'Alpha'; Publisher = 'Contoso'; Version = [version]'1.10.0.0'; IsInstalled = 'True'; IsPublished = 'False'; SyncState = 'Synced' }
        }
        $r = Get-BcDockyardApp -Name 'bcdev'
        $r.Count | Should -Be 3
        # Alpha 1.9 before Alpha 1.10 (numeric version compare), then Zeta.
        $r[0].appId | Should -Be 'aaaaaaaa-0000-0000-0000-000000000001'
        $r[1].appId | Should -Be 'cccccccc-0000-0000-0000-000000000003'
        $r[2].name | Should -Be 'Zeta'
        $r[0].version | Should -Be '1.9.0.0'
        $r[0].isInstalled | Should -BeFalse
        $r[0].syncState | Should -Be 'NotSynced'
        $r[1].isInstalled | Should -BeTrue
        $r[1].isPublished | Should -BeFalse
        $json = ConvertTo-Json -InputObject $r -Depth 4 -Compress
        $json | Should -Match '"version":"1.9.0.0"'
        $json | Should -Not -Match 'versionSort'
    }

    It 'filters Microsoft apps only with -ExcludeMicrosoft' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = '1'; Name = 'Base Application'; Publisher = 'Microsoft'; Version = '26.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced' }
            [pscustomobject]@{ AppId = '2'; Name = 'Mine'; Publisher = 'Contoso'; Version = '1.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced' }
        }
        (Get-BcDockyardApp -Name 'bcdev' -ExcludeMicrosoft).Count | Should -Be 1
        (Get-BcDockyardApp -Name 'bcdev' -ExcludeMicrosoft)[0].name | Should -Be 'Mine'
        (Get-BcDockyardApp -Name 'bcdev').Count | Should -Be 2
    }

    It 'returns an array for 0 apps' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo { }
        $r = Get-BcDockyardApp -Name 'bcdev'
        ($r -is [array]) | Should -BeTrue
        $r.Count | Should -Be 0
        (ConvertTo-Json -InputObject $r -Compress) | Should -Be '[]'
    }

    It 'returns an array for 1 app' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = '2'; Name = 'Mine'; Publisher = 'Contoso'; Version = '1.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced' }
        }
        $r = Get-BcDockyardApp -Name 'bcdev'
        ($r -is [array]) | Should -BeTrue
        $r.Count | Should -Be 1
        (ConvertTo-Json -InputObject $r -Depth 4 -Compress) | Should -Match '^\[\{.*\}\]$'
    }

    It 'returns an array for n apps' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            1..5 | ForEach-Object { [pscustomobject]@{ AppId = "$_"; Name = "App$_"; Publisher = 'Contoso'; Version = '1.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced' } }
        }
        (Get-BcDockyardApp -Name 'bcdev').Count | Should -Be 5
    }

    It 'resets the container session and retries exactly once after a failure' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            $global:BcdCalls++
            if ($global:BcdCalls -eq 1) { throw 'The term Get-NavAppInfo is not recognized' }
            [pscustomobject]@{ AppId = '2'; Name = 'Mine'; Publisher = 'Contoso'; Version = '1.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced' }
        }
        $r = Get-BcDockyardApp -Name 'bcdev'
        $r.Count | Should -Be 1
        $global:BcdCalls | Should -Be 2
        Should -Invoke -CommandName Remove-BcContainerSession -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $containerName -eq 'bcdev' }
    }

    It 'does not retry a second time when the retry fails too' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            $global:BcdCalls++
            throw 'still broken'
        }
        { Get-BcDockyardApp -Name 'bcdev' } | Should -Throw -ExpectedMessage '*still broken*'
        $global:BcdCalls | Should -Be 2
        Should -Invoke -CommandName Remove-BcContainerSession -ModuleName BcDockyard -Times 1 -Exactly
    }

    It 'does not reset the session when the first call works' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo { }
        $null = Get-BcDockyardApp -Name 'bcdev'
        Should -Invoke -CommandName Remove-BcContainerSession -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'needs a running container' {
        { Get-BcDockyardApp -Name 'bcstopped' } | Should -Throw -ExpectedMessage '*needs it running*'
    }
}
