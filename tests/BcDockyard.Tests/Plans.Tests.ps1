BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')
    Import-BcDockyardForTest
}

AfterAll {
    Remove-BcDockyardForTest
}

Describe 'Test-BcDockyardFolderPath' {
    BeforeAll {
        $script:Root = Join-Path $TestDrive 'folders'
        New-Item -ItemType Directory -Path $script:Root | Out-Null
        function New-AppFolder {
            param([string] $Name, [string[]] $Files)
            $dir = Join-Path $script:Root $Name
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
            foreach ($f in $Files) {
                $path = Join-Path $dir $f
                New-Item -ItemType Directory -Path (Split-Path $path) -Force | Out-Null
                Set-Content -Path $path -Value 'x'
            }
            $dir
        }
    }

    It 'rejects relative, UNC, empty and malformed paths' {
        foreach ($p in '', 'Apps', '..\Apps', '.\Apps', '\\server\share\apps', '\\?\C:\apps', 'C:apps', '/tmp/apps', 'C:\a|b', 'C:\a*') {
            $r = InModuleScope BcDockyard -Parameters @{ P = $p } { param($P) Test-BcDockyardFolderPath -Path $P }
            $r.Valid | Should -BeFalse -Because "'$p' must be rejected"
            $r.Message | Should -Not -BeNullOrEmpty
        }
    }

    It 'rejects a folder that does not exist' {
        $path = Join-Path $script:Root 'missing'
        $r = InModuleScope BcDockyard -Parameters @{ P = $path } { param($P) Test-BcDockyardFolderPath -Path $P }
        $r.Valid | Should -BeFalse
        $r.Message | Should -Match 'Folder not found'
    }

    It 'rejects a folder with no .app files' {
        $dir = New-AppFolder -Name 'empty' -Files @('readme.txt')
        $r = InModuleScope BcDockyard -Parameters @{ P = $dir } { param($P) Test-BcDockyardFolderPath -Path $P }
        $r.Valid | Should -BeFalse
        $r.Message | Should -Match 'No \.app files'
        ($r.Files -is [array]) | Should -BeTrue
        $r.Files.Count | Should -Be 0
    }

    It 'finds .app files recursively, ignores .alpackages and longer extensions' {
        $dir = New-AppFolder -Name 'mixed' -Files @('b.app', 'sub\a.app', '.alpackages\dep.app', 'other.appx', 'other.apps', 'notes.txt')
        $r = InModuleScope BcDockyard -Parameters @{ P = $dir } { param($P) Test-BcDockyardFolderPath -Path $P }
        $r.Valid | Should -BeTrue
        $r.Files.Count | Should -Be 2
        ($r.Files | ForEach-Object { Split-Path $_ -Leaf }) -join ',' | Should -Be 'b.app,a.app'
    }

    It 'returns an array for exactly one file' {
        $dir = New-AppFolder -Name 'one' -Files @('only.app')
        $r = InModuleScope BcDockyard -Parameters @{ P = $dir } { param($P) Test-BcDockyardFolderPath -Path $P }
        $r.Valid | Should -BeTrue
        ($r.Files -is [array]) | Should -BeTrue
        $r.Files.Count | Should -Be 1
    }

    It 'stops after a fixed number of entries instead of walking a whole drive' {
        $dir = New-AppFolder -Name 'wide' -Files ((1..30 | ForEach-Object { "f$_.txt" }) + 'one.app')
        $r = InModuleScope BcDockyard -Parameters @{ P = $dir } { param($P)
            $saved = $script:BcDockyardMaxWalkEntries
            $script:BcDockyardMaxWalkEntries = 10
            try { Test-BcDockyardFolderPath -Path $P } finally { $script:BcDockyardMaxWalkEntries = $saved }
        }
        $r.Valid | Should -BeFalse
        $r.Message | Should -Match 'more than 10 entries'
    }

    It 'accepts 50 files and rejects 51' {
        $dir50 = New-AppFolder -Name 'fifty' -Files (1..50 | ForEach-Object { "app$_.app" })
        $dir51 = New-AppFolder -Name 'fiftyone' -Files (1..51 | ForEach-Object { "app$_.app" })
        (InModuleScope BcDockyard -Parameters @{ P = $dir50 } { param($P) Test-BcDockyardFolderPath -Path $P }).Valid | Should -BeTrue
        $r = InModuleScope BcDockyard -Parameters @{ P = $dir51 } { param($P) Test-BcDockyardFolderPath -Path $P }
        $r.Valid | Should -BeFalse
        $r.Message | Should -Match 'at most 50'
    }
}

Describe 'Get-BcDockyardInstallPlanEntry (decision table)' {
    BeforeAll {
        function Get-Entry {
            param([string] $Version, $Current)
            $manifest = [pscustomobject]@{ id = 'aaaaaaaa-0000-0000-0000-000000000001'; name = 'My App'; publisher = 'Contoso'; version = $Version }
            InModuleScope BcDockyard -Parameters @{ M = $manifest; C = $Current } {
                param($M, $C)
                Get-BcDockyardInstallPlanEntry -Manifest $M -CurrentApps $C -File 'C:\x\my.app'
            }
        }
        function New-Current {
            param([string] $Version, [bool] $Installed, [string] $Id = 'aaaaaaaa-0000-0000-0000-000000000001')
            [pscustomobject]@{ AppId = $Id; Name = 'My App'; Publisher = 'Contoso'; Version = [version]$Version; IsInstalled = $Installed; IsPublished = $true }
        }
    }

    It 'new app: Install (new)' {
        $e = Get-Entry -Version '1.0.0.0' -Current @()
        $e.Action | Should -Be 'Install'
        $e.Detail | Should -Be 'new'
        $e.SamePublished | Should -BeFalse
    }

    It 'Microsoft apps are skipped in the preview, because apply always refuses them' {
        $manifest = [pscustomobject]@{ id = 'aaaaaaaa-0000-0000-0000-000000000001'; name = 'Test Runner'; publisher = 'Microsoft'; version = '27.0.0.0' }
        $e = InModuleScope BcDockyard -Parameters @{ M = $manifest } { param($M) Get-BcDockyardInstallPlanEntry -Manifest $M -CurrentApps @() -File 'C:\x\runner.app' }
        $e.Action | Should -Be 'Skip'
        $e.Detail | Should -Match 'Microsoft'
    }

    It 'unrelated apps do not matter: Install (new)' {
        $e = Get-Entry -Version '1.0.0.0' -Current @(New-Current '5.0.0.0' $true 'bbbbbbbb-0000-0000-0000-000000000002')
        $e.Action | Should -Be 'Install'
        $e.Detail | Should -Be 'new'
    }

    It 'higher version than installed: Upgrade' {
        $e = Get-Entry -Version '1.1.0.0' -Current @(New-Current '1.0.0.0' $true)
        $e.Action | Should -Be 'Upgrade'
        $e.InstalledVersion | Should -Be '1.0.0.0'
        $e.InstalledName | Should -Be 'My App'
    }

    It 'compares versions numerically: 1.10 is higher than 1.9' {
        (Get-Entry -Version '1.10.0.0' -Current @(New-Current '1.9.0.0' $true)).Action | Should -Be 'Upgrade'
        (Get-Entry -Version '1.9.0.0' -Current @(New-Current '1.10.0.0' $true)).Action | Should -Be 'Skip'
    }

    It 'same version installed: Skip' {
        $e = Get-Entry -Version '1.0.0.0' -Current @(New-Current '1.0.0.0' $true)
        $e.Action | Should -Be 'Skip'
        $e.Detail | Should -Be 'same version installed'
    }

    It 'lower version than installed: Skip (downgrade not supported)' {
        $e = Get-Entry -Version '1.0.0.0' -Current @(New-Current '2.0.0.0' $true)
        $e.Action | Should -Be 'Skip'
        $e.Detail | Should -Match 'downgrade'
    }

    It 'same version published but not installed: Install, flagged as published (the plan blocks it)' {
        $e = Get-Entry -Version '1.0.0.0' -Current @(New-Current '1.0.0.0' $false)
        $e.Action | Should -Be 'Install'
        $e.Detail | Should -Be 'already published, not installed'
        $e.PublishedVersion | Should -Be '1.0.0.0'
    }

    It 'higher version published but not installed: flagged with the highest published version' {
        $e = Get-Entry -Version '1.0.0.0' -Current @((New-Current '1.5.0.0' $false), (New-Current '2.0.0.0' $false))
        $e.PublishedVersion | Should -Be '2.0.0.0'
    }

    It 'other version published but not installed: Install' {
        $e = Get-Entry -Version '2.0.0.0' -Current @(New-Current '1.0.0.0' $false)
        $e.Action | Should -Be 'Install'
        $e.Detail | Should -Be 'other version published'
        $e.PublishedVersion | Should -BeNullOrEmpty
    }

    It 'several versions published, one installed: decides against the installed one' {
        $current = @((New-Current '1.0.0.0' $false), (New-Current '2.0.0.0' $true), (New-Current '3.0.0.0' $false))
        $e = Get-Entry -Version '2.5.0.0' -Current $current
        $e.Action | Should -Be 'Upgrade'
        $e.InstalledVersion | Should -Be '2.0.0.0'
        (Get-Entry -Version '3.0.0.0' -Current $current).Action | Should -Be 'Upgrade'
        (Get-Entry -Version '3.0.0.0' -Current $current).PublishedVersion | Should -Be '3.0.0.0'
        (Get-Entry -Version '2.0.0.0' -Current $current).Action | Should -Be 'Skip'
    }

    It 'matches app ids case-insensitively' {
        $manifest = [pscustomobject]@{ id = 'AAAAAAAA-0000-0000-0000-000000000001'; name = 'My App'; publisher = 'Contoso'; version = '1.1.0.0' }
        $current = @(New-Current '1.0.0.0' $true)
        $e = InModuleScope BcDockyard -Parameters @{ M = $manifest; C = $current } { param($M, $C) Get-BcDockyardInstallPlanEntry -Manifest $M -CurrentApps $C -File 'x.app' }
        $e.Action | Should -Be 'Upgrade'
    }

    It 'accepts IsInstalled as the string True' {
        $current = @([pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-000000000001'; Name = 'My App'; Publisher = 'Contoso'; Version = '1.0.0.0'; IsInstalled = 'True'; IsPublished = 'True' })
        (Get-Entry -Version '1.1.0.0' -Current $current).Action | Should -Be 'Upgrade'
    }

    It 'throws a clear error for an invalid manifest version' {
        { Get-Entry -Version 'not-a-version' -Current @() } | Should -Throw -ExpectedMessage '*invalid version*'
    }
}

Describe 'Get-BcDockyardStateFingerprint' {
    It 'is a stable SHA-256 over the ordinal-sorted lines (known vector, same on every host)' {
        $f = InModuleScope BcDockyard { Get-BcDockyardStateFingerprint -Line @('b', 'a') }
        $f | Should -Be '7e18f737311b2dc3b2f269dd78396b0351f14fb66efa879f768cb23181883c78'
    }

    It 'does not depend on the order of the lines' {
        $a = InModuleScope BcDockyard { Get-BcDockyardStateFingerprint -Line @('x=1', 'y=2', 'Z=3') }
        $b = InModuleScope BcDockyard { Get-BcDockyardStateFingerprint -Line @('Z=3', 'y=2', 'x=1') }
        $a | Should -Be $b
    }

    It 'changes when any line changes' {
        $a = InModuleScope BcDockyard { Get-BcDockyardStateFingerprint -Line @('app=1|1.0.0.0|True') }
        $b = InModuleScope BcDockyard { Get-BcDockyardStateFingerprint -Line @('app=1|1.0.0.1|True') }
        $a | Should -Not -Be $b
    }

    It 'accepts an empty list' {
        InModuleScope BcDockyard { Get-BcDockyardStateFingerprint -Line @() } | Should -Be 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855'
    }
}

Describe 'Get-BcDockyardFileHash' {
    It 'returns the lower-case SHA-256 of the file content' {
        $path = Join-Path $TestDrive 'hash.bin'
        [System.IO.File]::WriteAllBytes($path, [System.Text.Encoding]::ASCII.GetBytes('abc'))
        InModuleScope BcDockyard -Parameters @{ P = $path } { param($P) Get-BcDockyardFileHash -Path $P } |
            Should -Be 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'
    }
}
