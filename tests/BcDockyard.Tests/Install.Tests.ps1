BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')
    Import-BcDockyardForTest
    Initialize-FakeDocker

    function New-AppFiles {
        # Folder with four app files; the content differs per file so every hash differs.
        $dir = Join-Path $TestDrive ('apps-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir | Out-Null
        foreach ($f in 'a-new.app', 'b-up.app', 'c-same.app', 'd-up2.app') { Set-Content -Path (Join-Path $dir $f) -Value "content of $f" }
        $dir
    }

    function Set-StandardMocks {
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev'; 'bcstopped'; 'other' }
        # Descending name order proves that the plan follows the dependency order returned by BcContainerHelper.
        Mock -ModuleName BcDockyard Sort-AppFilesByDependencies { $appFiles | Sort-Object -Descending }
        Mock -ModuleName BcDockyard Get-AppJsonFromAppFile {
            switch (Split-Path $appFile -Leaf) {
                'a-new.app' { [pscustomobject]@{ id = '11111111-0000-0000-0000-000000000001'; name = 'New App'; publisher = 'Contoso'; version = '1.0.0.0' } }
                'b-up.app' { [pscustomobject]@{ id = '22222222-0000-0000-0000-000000000002'; name = 'Up App'; publisher = 'Contoso'; version = '1.1.0.0' } }
                'c-same.app' { [pscustomobject]@{ id = '33333333-0000-0000-0000-000000000003'; name = 'Same App'; publisher = 'Contoso'; version = '1.0.0.0' } }
                'd-up2.app' { [pscustomobject]@{ id = '44444444-0000-0000-0000-000000000004'; name = 'Up App 2'; publisher = 'Fabrikam'; version = '2.0.0.0' } }
            }
        }
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = '22222222-0000-0000-0000-000000000002'; Name = 'Up App'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $true; IsPublished = $true }
            [pscustomobject]@{ AppId = '33333333-0000-0000-0000-000000000003'; Name = 'Same App'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $true; IsPublished = $true }
            [pscustomobject]@{ AppId = '44444444-0000-0000-0000-000000000004'; Name = 'Up App 2'; Publisher = 'Fabrikam'; Version = [version]'1.5.0.0'; IsInstalled = $true; IsPublished = $true }
        }
        Mock -ModuleName BcDockyard Publish-BcContainerApp { }
        Mock -ModuleName BcDockyard UnPublish-BcContainerApp { }
    }
}

AfterAll {
    Remove-FakeDocker
    Remove-BcDockyardForTest
}

Describe 'Get-BcDockyardInstallPlan' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bcstopped;exited', 'other;running'
        Set-StandardMocks
        $script:Dir = New-AppFiles
    }

    It 'rejects bad folders with the reason' {
        { Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath 'Apps' } | Should -Throw -ExpectedMessage '*absolute local path*'
        { Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath '\\server\share\apps' } | Should -Throw -ExpectedMessage '*absolute local path*'
        { Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath (Join-Path $TestDrive 'nope') } | Should -Throw -ExpectedMessage '*Folder not found*'
        { Get-BcDockyardInstallPlan -Name 'bcstopped' -FolderPath $script:Dir } | Should -Throw -ExpectedMessage '*needs it running*'
        { Get-BcDockyardInstallPlan -Name 'bad name' -FolderPath $script:Dir } | Should -Throw
    }

    It 'builds the plan in dependency order with the reference decision table' {
        $plan = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir
        $plan.operation | Should -Be 'install'
        $plan.container | Should -Be 'bcdev'
        $plan.tenant | Should -Be 'default'
        $plan.unpublishOld | Should -BeTrue
        $plan.blocked.Count | Should -Be 0
        $plan.actions.Count | Should -Be 3
        # Sort mock returns d-up2, c-same, b-up, a-new; c-same is skipped (same version installed).
        ($plan.actions | ForEach-Object { "$($_.order):$($_.action):$($_.name)" }) -join ',' | Should -Be '1:upgrade:Up App 2,2:upgrade:Up App,3:install:New App'
        $plan.actions[0].installedVersion | Should -Be '1.5.0.0'
        $plan.actions[0].installedName | Should -Be 'Up App 2'
        $plan.actions[0].installedPublisher | Should -Be 'Fabrikam'
        $plan.actions[2].installedVersion | Should -BeNullOrEmpty
        $plan.skipped.Count | Should -Be 1
        $plan.skipped[0].name | Should -Be 'Same App'
        $plan.skipped[0].detail | Should -Be 'same version installed'
        $plan.files.Count | Should -Be 4
        $plan.files[0].sha256 | Should -Match '^[0-9a-f]{64}$'
        $plan.fingerprint | Should -Match '^[0-9a-f]{64}$'
        $plan.folderPath | Should -Be $script:Dir
    }

    It 'passes the container and the .app files to the dependency sort and never publishes while previewing' {
        $null = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir
        Should -Invoke -CommandName Sort-AppFilesByDependencies -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $containerName -eq 'bcdev' -and $appFiles.Count -eq 4 }
        Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
        Should -Invoke -CommandName UnPublish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'honours -UnpublishOld $false' {
        $plan = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir -UnpublishOld $false
        $plan.unpublishOld | Should -BeFalse
    }

    It 'has no actions and says so when every app is skipped' {
        Mock -ModuleName BcDockyard Get-AppJsonFromAppFile { [pscustomobject]@{ id = '33333333-0000-0000-0000-000000000003'; name = 'Same App'; publisher = 'Contoso'; version = '1.0.0.0' } }
        $plan = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir
        $plan.actions.Count | Should -Be 0
        $plan.skipped.Count | Should -Be 4
        ($plan.summary -join ' ') | Should -Match 'nothing to install'
        (ConvertTo-Json -InputObject $plan -Depth 6 -Compress) | Should -Match '"actions":\[\]'
    }

    It 'changes the fingerprint when a file changes and when app state changes' {
        $a = (Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir).fingerprint
        (Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir).fingerprint | Should -Be $a
        Set-Content -Path (Join-Path $script:Dir 'a-new.app') -Value 'changed content'
        $b = (Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir).fingerprint
        $b | Should -Not -Be $a
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = '22222222-0000-0000-0000-000000000002'; Name = 'Up App'; Publisher = 'Contoso'; Version = [version]'1.0.5.0'; IsInstalled = $true; IsPublished = $true }
        }
        (Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir).fingerprint | Should -Not -Be $b
    }
}

Describe 'Invoke-BcDockyardInstall' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'other;running'
        Set-StandardMocks
        $script:Dir = New-AppFiles
        $script:PlanJson = ConvertTo-Json -InputObject (Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir) -Depth 6
        $global:BcdLog = @()
    }

    AfterEach {
        Remove-Variable -Name BcdLog -Scope Global -ErrorAction SilentlyContinue
    }

    It 'publishes in plan order with the reference parameters, then unpublishes superseded versions in reverse order' {
        Mock -ModuleName BcDockyard Publish-BcContainerApp { $global:BcdLog += "publish:$(Split-Path $appFile -Leaf)" }
        Mock -ModuleName BcDockyard UnPublish-BcContainerApp { $global:BcdLog += "unpublish:${name}:${version}" }
        $r = Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson
        $r.ok | Should -BeTrue
        $r.done | Should -Be 3
        $global:BcdLog -join ',' | Should -Be 'publish:d-up2.app,publish:b-up.app,publish:a-new.app,unpublish:Up App:1.0.0.0,unpublish:Up App 2:1.5.0.0'
        Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 3 -Exactly -ParameterFilter {
            $containerName -eq 'bcdev' -and $tenant -eq 'default' -and $skipVerification -and $sync -and $install -and $upgrade -and -not $ignoreIfAppExists
        }
        $r.unpublishedOld.Count | Should -Be 2
        @($r.perApp | Where-Object { $_.outcome -eq 'done' }).Count | Should -Be 3
    }

    It 'uses -ignoreIfAppExists only when that exact version is already published' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = '11111111-0000-0000-0000-000000000001'; Name = 'New App'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $false; IsPublished = $true }
        }
        Mock -ModuleName BcDockyard Get-AppJsonFromAppFile { [pscustomobject]@{ id = '11111111-0000-0000-0000-000000000001'; name = 'New App'; publisher = 'Contoso'; version = '1.0.0.0' } }
        $dir = Join-Path $TestDrive ('one-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir | Out-Null
        Set-Content -Path (Join-Path $dir 'only.app') -Value 'x'
        $json = ConvertTo-Json -InputObject (Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $dir) -Depth 6
        $null = Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $json
        Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $ignoreIfAppExists }
    }

    It 'stops at the first failure, reports notRun and does not unpublish anything' {
        Mock -ModuleName BcDockyard Publish-BcContainerApp { if ((Split-Path $appFile -Leaf) -eq 'b-up.app') { throw 'publish failed for b-up' } }
        $r = Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson
        $r.ok | Should -BeFalse
        ($r.perApp | ForEach-Object { $_.outcome }) -join ',' | Should -Be 'done,failed,notRun'
        $r.perApp[1].error | Should -Match 'publish failed for b-up'
        $r.unpublishedOld.Count | Should -Be 0
        Should -Invoke -CommandName UnPublish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'does not unpublish when the plan says not to' {
        $json = ConvertTo-Json -InputObject (Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir -UnpublishOld $false) -Depth 6
        $r = Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $json
        $r.ok | Should -BeTrue
        $r.unpublishedOld.Count | Should -Be 0
        Should -Invoke -CommandName UnPublish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'reports a failed unpublish of an old version without hiding the installs' {
        Mock -ModuleName BcDockyard UnPublish-BcContainerApp { if ($name -eq 'Up App') { throw 'still in use' } }
        $r = Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson
        $r.done | Should -Be 3
        $r.ok | Should -BeFalse
        ($r.unpublishedOld | ForEach-Object { $_.outcome }) -join ',' | Should -Be 'failed,done'
        $r.unpublishedOld[0].error | Should -Match 'still in use'
    }

    It 'rejects the plan when an .app file changed since the preview' {
        Set-Content -Path (Join-Path $script:Dir 'b-up.app') -Value 'tampered'
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage '*state changed since preview*'
        Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'rejects the plan when an .app file disappeared' {
        Remove-Item -Path (Join-Path $script:Dir 'a-new.app')
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage '*no longer exists*'
    }

    It 'rejects the plan when the installed app state changed since the preview' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = '22222222-0000-0000-0000-000000000002'; Name = 'Up App'; Publisher = 'Contoso'; Version = [version]'1.0.9.0'; IsInstalled = $true; IsPublished = $true }
        }
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage '*state changed since preview*'
        Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'rejects plans for another container or tenant, wrong operation and garbage' {
        { Invoke-BcDockyardInstall -Name 'other' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage "*made for container 'bcdev'*"
        { Invoke-BcDockyardInstall -Name 'bcdev' -Tenant 'tenant2' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage "*made for tenant 'default'*"
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson ($script:PlanJson -replace '"operation":\s*"install"', '"operation": "uninstall"') } | Should -Throw -ExpectedMessage "*not an 'install' plan*"
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson '{' } | Should -Throw -ExpectedMessage '*not valid JSON*'
    }

    It 'rejects a plan with a file outside the verified list or a bad path' {
        $outside = Join-Path $TestDrive 'outside.app'
        Set-Content -Path $outside -Value 'x'
        $escaped = $outside.Replace('\', '\\')
        $bad = $script:PlanJson -replace '"file":\s*"[^"]*d-up2\.app"', ('"file": "' + $escaped + '"')
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $bad } | Should -Throw -ExpectedMessage '*not part of it*'
        $relative = $script:PlanJson -replace '"path":\s*"[^"]*a-new\.app"', '"path": "a-new.app"'
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $relative } | Should -Throw -ExpectedMessage '*invalid file path*'
        Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }
}
