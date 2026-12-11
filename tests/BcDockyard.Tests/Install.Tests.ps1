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
        # Four different apps, each already installed in the same version.
        Mock -ModuleName BcDockyard Get-AppJsonFromAppFile {
            $n = switch (Split-Path $appFile -Leaf) { 'a-new.app' { 1 } 'b-up.app' { 2 } 'c-same.app' { 3 } default { 4 } }
            [pscustomobject]@{ id = "${n}0000000-0000-0000-0000-000000000000"; name = 'Same App'; publisher = 'Contoso'; version = '1.0.0.0' }
        }
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            foreach ($i in 1..4) { [pscustomobject]@{ AppId = "${i}0000000-0000-0000-0000-000000000000"; Name = 'Same App'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $true; IsPublished = $true } }
        }
        $plan = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir
        $plan.actions.Count | Should -Be 0
        $plan.skipped.Count | Should -Be 4
        ($plan.summary -join ' ') | Should -Match 'nothing to install'
        (ConvertTo-Json -InputObject $plan -Depth 6 -Compress) | Should -Match '"actions":\[\]'
    }

    It 'refuses a file that changes while the preview reads it' {
        Mock -ModuleName BcDockyard Get-AppJsonFromAppFile {
            Set-Content -Path $appFile -Value ('rewritten ' + [guid]::NewGuid())
            [pscustomobject]@{ id = '11111111-0000-0000-0000-000000000001'; name = 'New App'; publisher = 'Contoso'; version = '1.0.0.0' }
        }
        { Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir } | Should -Throw -ExpectedMessage '*changed while the preview was reading it*'
    }

    It 'blocks an app whose version (or a higher one) is already published but not installed' -ForEach @(@{ Published = '1.0.0.0' }, @{ Published = '2.0.0.0' }) {
        # Rebuilt AL project, same version: BcContainerHelper would install the old package, not the file (D62).
        $global:BcdPublished = $Published
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = '11111111-0000-0000-0000-000000000001'; Name = 'New App'; Publisher = 'Contoso'; Version = [version]$global:BcdPublished; IsInstalled = $false; IsPublished = $true }
        }
        Mock -ModuleName BcDockyard Get-AppJsonFromAppFile { [pscustomobject]@{ id = '11111111-0000-0000-0000-000000000001'; name = 'New App'; publisher = 'Contoso'; version = '1.0.0.0' } }
        $dir = Join-Path $TestDrive ('one-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir | Out-Null
        Set-Content -Path (Join-Path $dir 'only.app') -Value 'x'

        $plan = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $dir

        $plan.blocked.Count | Should -Be 1
        $plan.blocked[0] | Should -Match 'already published'
        $plan.blocked[0] | Should -Match 'unpublish'
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson (ConvertTo-Json -InputObject $plan -Depth 6) } | Should -Throw -ExpectedMessage '*blocked*'
        Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
        Remove-Variable -Name BcdPublished -Scope Global -ErrorAction SilentlyContinue
    }

    Context 'several builds of one app in the folder' {
        BeforeEach {
            # Container: App M 1.0.0.1 installed. Files: <leaf> = version, content = leaf name unless given.
            $script:BuildDir = Join-Path $TestDrive ('builds-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path (Join-Path $script:BuildDir 'sub') | Out-Null
            Mock -ModuleName BcDockyard Sort-AppFilesByDependencies { $appFiles }
            Mock -ModuleName BcDockyard Get-AppJsonFromAppFile {
                $leaf = Split-Path $appFile -Leaf
                $v = if ($leaf -match 'v(\d)') { "1.0.0.$($Matches[1])" } else { '1.0.0.1' }
                [pscustomobject]@{ id = '55555555-0000-0000-0000-000000000005'; name = 'App M'; publisher = 'Contoso'; version = $v }
            }
            Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
                [pscustomobject]@{ AppId = '55555555-0000-0000-0000-000000000005'; Name = 'App M'; Publisher = 'Contoso'; Version = [version]'1.0.0.1'; IsInstalled = $true; IsPublished = $true }
            }
        }

        It 'plans only the newest build, whatever the path order' {
            Set-Content -Path (Join-Path $script:BuildDir 'a-v2.app') -Value 'two'
            Set-Content -Path (Join-Path $script:BuildDir 'b-v1.app') -Value 'one'
            $plan = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:BuildDir
            $plan.actions.Count | Should -Be 1
            $plan.actions[0].action | Should -Be 'upgrade'
            $plan.actions[0].version | Should -Be '1.0.0.2'
            $plan.files.Count | Should -Be 1
            $plan.skipped.Count | Should -Be 1
            $plan.skipped[0].version | Should -Be '1.0.0.1'
            $plan.skipped[0].detail | Should -Match 'older build'
            Should -Invoke -CommandName Sort-AppFilesByDependencies -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $appFiles.Count -eq 1 }
        }

        It 'plans only the newest build when the oldest sorts first' {
            Set-Content -Path (Join-Path $script:BuildDir 'a-v1.app') -Value 'one'
            Set-Content -Path (Join-Path $script:BuildDir 'b-v2.app') -Value 'two'
            $plan = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:BuildDir
            $plan.actions.Count | Should -Be 1
            $plan.actions[0].version | Should -Be '1.0.0.2'
        }

        It 'does nothing when the newest build is already installed' {
            Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
                [pscustomobject]@{ AppId = '55555555-0000-0000-0000-000000000005'; Name = 'App M'; Publisher = 'Contoso'; Version = [version]'1.0.0.2'; IsInstalled = $true; IsPublished = $true }
            }
            Set-Content -Path (Join-Path $script:BuildDir 'a-v1.app') -Value 'one'
            Set-Content -Path (Join-Path $script:BuildDir 'b-v2.app') -Value 'two'
            $plan = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:BuildDir
            $plan.actions.Count | Should -Be 0
            ($plan.skipped | ForEach-Object { $_.detail }) -join '|' | Should -Match 'older build'
            ($plan.skipped | ForEach-Object { $_.detail }) -join '|' | Should -Match 'same version installed'
        }

        It 'refuses two different files with the same app id and version' {
            Set-Content -Path (Join-Path $script:BuildDir 'a-v2.app') -Value 'first'
            Set-Content -Path (Join-Path $script:BuildDir 'b-v2.app') -Value 'second'
            { Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:BuildDir } | Should -Throw -ExpectedMessage '*both*differ*'
        }

        It 'uses the first of two byte-identical copies and lists the other as a duplicate' {
            Set-Content -Path (Join-Path $script:BuildDir 'a-v2.app') -Value 'same'
            Set-Content -Path (Join-Path $script:BuildDir 'sub\b-v2.app') -Value 'same'
            $plan = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:BuildDir
            $plan.actions.Count | Should -Be 1
            $plan.skipped.Count | Should -Be 1
            $plan.skipped[0].detail | Should -Match '^duplicate of '
        }

        It 'shows a dependency-sort warning in the summary' {
            Mock -ModuleName BcDockyard Sort-AppFilesByDependencies { $appFiles | Select-Object -First 1 }
            Set-Content -Path (Join-Path $script:BuildDir 'a-v2.app') -Value 'two'
            Set-Content -Path (Join-Path $script:BuildDir 'x-v3.app') -Value 'three'
            Mock -ModuleName BcDockyard Get-AppJsonFromAppFile {
                $leaf = Split-Path $appFile -Leaf
                [pscustomobject]@{ id = if ($leaf -like 'a-*') { '55555555-0000-0000-0000-000000000005' } else { '66666666-0000-0000-0000-000000000006' }; name = 'App'; publisher = 'Contoso'; version = '1.0.0.2' }
            }
            $plan = Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:BuildDir
            @($plan.summary | Where-Object { $_ -match '^Warning: Dependency sorting returned' }).Count | Should -Be 1
        }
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

    It 'refuses a plan with two actions for one app id before publishing anything' {
        $plan = ConvertFrom-Json $script:PlanJson
        $plan.actions[1].appId = $plan.actions[0].appId
        $json = ConvertTo-Json -InputObject $plan -Depth 6
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $json } | Should -Throw -ExpectedMessage '*more than one action*'
        Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'rejects the plan when an .app file changed since the preview' {
        Set-Content -Path (Join-Path $script:Dir 'b-up.app') -Value 'tampered'
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage '*state changed since preview*'
        Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'publishes verified private copies (same file names), never the originals, and removes them afterwards' {
        $global:BcdLog = @()
        Mock -ModuleName BcDockyard Publish-BcContainerApp {
            $global:BcdLog += [pscustomobject]@{ Path = $appFile; Exists = (Test-Path -LiteralPath $appFile); Content = (Get-Content -LiteralPath $appFile -Raw) }
        }
        $r = Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson
        $r.ok | Should -BeTrue
        $global:BcdLog.Count | Should -Be 3
        foreach ($call in $global:BcdLog) {
            $call.Exists | Should -BeTrue
            $call.Path.StartsWith($script:Dir, [System.StringComparison]::OrdinalIgnoreCase) | Should -BeFalse
            $leaf = Split-Path $call.Path -Leaf
            $call.Content | Should -Be (Get-Content -LiteralPath (Join-Path $script:Dir $leaf) -Raw)
            Test-Path -LiteralPath $call.Path | Should -BeFalse   # stage folder removed
        }
    }

    It 'holds an exclusive lock on the stage folder while it publishes, so another server instance never cleans it up' {
        # N6: the server's start-up cleanup skips a stage whose .lock it cannot open.
        $global:BcdLog = @()
        Mock -ModuleName BcDockyard Publish-BcContainerApp {
            $lockPath = Join-Path (Split-Path (Split-Path $appFile -Parent) -Parent) '.lock'
            $held = $false
            try { $probe = New-Object System.IO.FileStream($lockPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None); $probe.Dispose() }
            catch [System.IO.IOException] { $held = $true }
            $global:BcdLog += [pscustomobject]@{ LockPath = $lockPath; Held = $held }
        }
        $r = Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson
        $r.ok | Should -BeTrue
        $global:BcdLog.Count | Should -Be 3
        foreach ($call in $global:BcdLog) {
            $call.Held | Should -BeTrue
            Test-Path -LiteralPath (Split-Path $call.LockPath -Parent) | Should -BeFalse   # lock released, stage removed
        }
    }

    It 'publishes the verified bytes even when the original file is rewritten after the check' {
        $global:BcdTamper = Join-Path $script:Dir 'b-up.app'
        $global:BcdLog = @()
        # The app-state query runs after the copies were hashed: rewrite an original there.
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            if ($global:BcdTamper) { Set-Content -Path $global:BcdTamper -Value 'tampered after the check' }
            [pscustomobject]@{ AppId = '22222222-0000-0000-0000-000000000002'; Name = 'Up App'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $true; IsPublished = $true }
            [pscustomobject]@{ AppId = '33333333-0000-0000-0000-000000000003'; Name = 'Same App'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $true; IsPublished = $true }
            [pscustomobject]@{ AppId = '44444444-0000-0000-0000-000000000004'; Name = 'Up App 2'; Publisher = 'Fabrikam'; Version = [version]'1.5.0.0'; IsInstalled = $true; IsPublished = $true }
        }
        Mock -ModuleName BcDockyard Publish-BcContainerApp { $global:BcdLog += (Get-Content -LiteralPath $appFile -Raw) }
        try {
            $r = Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson
        }
        finally { Remove-Variable -Name BcdTamper -Scope Global -ErrorAction SilentlyContinue }
        $r.ok | Should -BeTrue
        ($global:BcdLog -join '|') | Should -Not -Match 'tampered'
        ($global:BcdLog -join '|') | Should -Match 'content of b-up.app'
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
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $bad } | Should -Throw -ExpectedMessage '*outside the previewed folder*'
        $relative = $script:PlanJson -replace '"path":\s*"[^"]*a-new\.app"', '"path": "a-new.app"'
        { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $relative } | Should -Throw -ExpectedMessage '*invalid file path*'
        Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    # Defense in depth: all of these must be rejected by the invariant checks BEFORE the fingerprint is looked at,
    # so every tampered plan below also carries a wrong fingerprint and must not produce "state changed".
    Context 'plan invariants' {
        It 'rejects a traversal path' {
            $json = Edit-PlanJson $script:PlanJson { param($p) $p.fingerprint = $script:ZeroFingerprint; $p.files[0].path = ($p.folderPath + '\sub\..\a-new.app') }
            { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $json } | Should -Throw -ExpectedMessage '*non-canonical*'
        }

        It 'rejects a file outside the previewed folder (also with a prefix that only looks the same)' {
            $json = Edit-PlanJson $script:PlanJson { param($p) $p.fingerprint = $script:ZeroFingerprint; $p.folderPath = $p.folderPath + '-x' }
            { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $json } | Should -Throw -ExpectedMessage '*outside the previewed folder*'
        }

        It 'rejects .alpackages, other extensions, relative and UNC paths' {
            foreach ($case in @(
                    @{ Path = '{0}\.alpackages\x.app'; Message = '*alpackages*' },
                    @{ Path = '{0}\x.txt'; Message = '*invalid file path*' },
                    @{ Path = 'x.app'; Message = '*invalid file path*' },
                    @{ Path = '\\server\share\x.app'; Message = '*invalid file path*' })) {
                $path = $case.Path -f $script:Dir
                $json = Edit-PlanJson $script:PlanJson { param($p) $p.fingerprint = $script:ZeroFingerprint; $p.files[0].path = $path }
                { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $json } | Should -Throw -ExpectedMessage $case.Message
            }
        }

        It 'rejects a file reached through a junction' {
            $target = Join-Path $TestDrive ('outside-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $target | Out-Null
            Set-Content -Path (Join-Path $target 'evil.app') -Value 'evil'
            $link = Join-Path $script:Dir 'link'
            if (-not (New-TestJunction -Link $link -Target $target)) { Set-ItResult -Skipped -Because 'junctions cannot be created here'; return }
            $json = Edit-PlanJson $script:PlanJson { param($p) $p.fingerprint = $script:ZeroFingerprint; $p.files[0].path = (Join-Path $link 'evil.app') }
            { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $json } | Should -Throw -ExpectedMessage '*reparse point*'
            Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
        }

        It 'rejects an action whose file is not in the plan, Microsoft apps, bad ids, bad hashes and bad counts' {
            $cases = @(
                @{ Edit = { param($p) $p.actions[0].file = ($p.folderPath + '\other.app') }; Message = '*not part of it*' },
                @{ Edit = { param($p) $p.actions[0].publisher = 'Microsoft' }; Message = '*Microsoft*' },
                @{ Edit = { param($p) $p.actions[0] | Add-Member -NotePropertyName installedPublisher -NotePropertyValue 'Microsoft' -Force }; Message = '*Microsoft*' },
                @{ Edit = { param($p) $p.actions[0].appId = 'nope' }; Message = '*invalid app id*' },
                @{ Edit = { param($p) $p.actions[0].action = 'delete' }; Message = '*unknown action*' },
                @{ Edit = { param($p) $p.actions[0].name = '' }; Message = '*invalid app name*' },
                @{ Edit = { param($p) $p.files[0].appId = 'nope' }; Message = '*invalid app id*' },
                @{ Edit = { param($p) $p.files[0].sha256 = 'abc' }; Message = '*invalid file hash*' },
                @{ Edit = { param($p) $p.files = @() }; Message = '*invalid file list*' },
                @{ Edit = { param($p) $p.folderPath = 'relative' }; Message = '*invalid folder path*' },
                @{ Edit = { param($p) $p.files = @(1..51 | ForEach-Object { $p.files[0] }) }; Message = '*invalid file list*' }
            )
            foreach ($case in $cases) {
                $caseEdit = $case.Edit
                $json = Edit-PlanJson $script:PlanJson { param($p) $p.fingerprint = $script:ZeroFingerprint; & $caseEdit $p }
                { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $json } | Should -Throw -ExpectedMessage $case.Message
            }
            Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
        }

        It 'rejects files above the size limit at apply, and the preview refuses them too' {
            InModuleScope BcDockyard { $script:BcDockyardMaxAppBytes = 5 }
            try {
                { Invoke-BcDockyardInstall -Name 'bcdev' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage '*size limit*'
                { Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir } | Should -Throw -ExpectedMessage '*at most 5 bytes*'
            }
            finally {
                InModuleScope BcDockyard { $script:BcDockyardMaxAppBytes = 512MB }
            }
            Should -Invoke -CommandName Publish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
        }

        It 'rejects a total size above the limit in the preview' {
            InModuleScope BcDockyard { $script:BcDockyardMaxTotalBytes = 10 }
            try { { Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir } | Should -Throw -ExpectedMessage '*total*at most 10 bytes*' }
            finally { InModuleScope BcDockyard { $script:BcDockyardMaxTotalBytes = 2GB } }
        }

        It 'refuses a folder containing a junction in the preview' {
            $target = Join-Path $TestDrive ('outside-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $target | Out-Null
            Set-Content -Path (Join-Path $target 'evil.app') -Value 'evil'
            if (-not (New-TestJunction -Link (Join-Path $script:Dir 'link') -Target $target)) { Set-ItResult -Skipped -Because 'junctions cannot be created here'; return }
            { Get-BcDockyardInstallPlan -Name 'bcdev' -FolderPath $script:Dir } | Should -Throw -ExpectedMessage '*reparse point*'
        }
    }
}
