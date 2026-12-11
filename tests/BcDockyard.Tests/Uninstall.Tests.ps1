BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')
    Import-BcDockyardForTest
    Initialize-FakeDocker

    # Ids: A and B are third-party (B depends on A), C is published but not installed, M is Microsoft.
    $script:IdA = 'aaaaaaaa-0000-0000-0000-00000000000a'
    $script:IdB = 'bbbbbbbb-0000-0000-0000-00000000000b'
    $script:IdC = 'cccccccc-0000-0000-0000-00000000000c'
    $script:IdM = 'dddddddd-0000-0000-0000-00000000000d'
    $script:IdUnknown = 'eeeeeeee-0000-0000-0000-00000000000e'

    function Set-StandardApps {
        # Dependents first, as -sort DependenciesLast returns them.
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = 'bbbbbbbb-0000-0000-0000-00000000000b'; Name = 'App B'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced'
                Dependencies = @([pscustomobject]@{ AppId = 'AAAAAAAA-0000-0000-0000-00000000000A'; Name = 'App A' }) }
            [pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a'; Name = 'App A'; Publisher = 'Contoso'; Version = [version]'2.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced'; Dependencies = @() }
            [pscustomobject]@{ AppId = 'cccccccc-0000-0000-0000-00000000000c'; Name = 'App C'; Publisher = 'Contoso'; Version = [version]'3.0.0.0'; IsInstalled = $false; IsPublished = $true; SyncState = 'NotSynced'; Dependencies = @() }
            [pscustomobject]@{ AppId = 'dddddddd-0000-0000-0000-00000000000d'; Name = 'Base Application'; Publisher = 'Microsoft'; Version = [version]'26.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced'; Dependencies = @() }
        }
    }
}

AfterAll {
    Remove-FakeDocker
    Remove-BcDockyardForTest
}

Describe 'Get-BcDockyardUninstallPlan' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bcstopped;exited'
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev'; 'bcstopped' }
        Mock -ModuleName BcDockyard UnInstall-BcContainerApp { }
        Mock -ModuleName BcDockyard UnPublish-BcContainerApp { }
        Set-StandardApps
    }

    It 'validates parameters' {
        { Get-BcDockyardUninstallPlan -Name 'bad name' -AppId $script:IdA } | Should -Throw
        { Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId 'not-a-guid' } | Should -Throw
        { Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId @() } | Should -Throw
        { Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId (1..51 | ForEach-Object { [guid]::NewGuid().ToString() }) } | Should -Throw
        { Get-BcDockyardUninstallPlan -Name 'bcdev' -Tenant 'a b' -AppId $script:IdA } | Should -Throw
        { Get-BcDockyardUninstallPlan -Name 'bcstopped' -AppId $script:IdA } | Should -Throw -ExpectedMessage '*needs it running*'
    }

    It 'orders dependents first, keeps app data and asks BcContainerHelper for the dependency order' {
        $plan = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB
        $plan.operation | Should -Be 'uninstall'
        $plan.container | Should -Be 'bcdev'
        $plan.tenant | Should -Be 'default'
        $plan.blocked.Count | Should -Be 0
        $plan.actions.Count | Should -Be 2
        $plan.actions[0].name | Should -Be 'App B'
        $plan.actions[0].action | Should -Be 'uninstall'
        $plan.actions[1].name | Should -Be 'App A'
        $plan.actions[0].order | Should -Be 1
        $plan.actions[1].order | Should -Be 2
        ($plan.summary -join ' ') | Should -Match 'App data is kept'
        $plan.fingerprint | Should -Match '^[0-9a-f]{64}$'
        Should -Invoke -CommandName Get-BcContainerAppInfo -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $sort -eq 'DependenciesLast' -and $tenantSpecificProperties }
    }

    It 'never changes anything while previewing' {
        $null = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB -Unpublish
        Should -Invoke -CommandName UnInstall-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
        Should -Invoke -CommandName UnPublish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'adds an unpublish step after each uninstall with -Unpublish' {
        $plan = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB -Unpublish
        ($plan.actions | ForEach-Object { "$($_.name):$($_.action)" }) -join ',' | Should -Be 'App B:uninstall,App B:unpublish,App A:uninstall,App A:unpublish'
        $plan.unpublish | Should -BeTrue
    }

    It 'blocks an app that installed apps outside the selection depend on, and lists the dependents' {
        $plan = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA
        $plan.blocked.Count | Should -Be 1
        $plan.blocked[0] | Should -Match "'App A' is required by installed app\(s\)"
        $plan.blocked[0] | Should -Match 'App B'
    }

    It 'does not block when the dependent is part of the selection' {
        (Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB).blocked.Count | Should -Be 0
    }

    It 'blocks Microsoft apps' {
        $plan = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdM
        $plan.blocked.Count | Should -BeGreaterOrEqual 1
        $plan.blocked[0] | Should -Match 'Microsoft'
    }

    It 'blocks unknown app ids' {
        $plan = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdUnknown
        $plan.blocked.Count | Should -Be 1
        $plan.blocked[0] | Should -Match 'not published'
        $plan.actions.Count | Should -Be 0
    }

    It 'lists an app that is not installed as nothing to do, or as unpublish when requested' {
        $none = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdC
        $none.actions.Count | Should -Be 1
        $none.actions[0].action | Should -Be 'none'
        $none.actions[0].detail | Should -Match 'nothing to do'
        $none.warnings.Count | Should -Be 1
        $unpub = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdC -Unpublish
        $unpub.actions.Count | Should -Be 1
        $unpub.actions[0].action | Should -Be 'unpublish'
    }

    Context 'published (not installed) dependents' {
        BeforeEach {
            # T (depends on A) and U (depends on C) are published but not installed; dependents first.
            Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
                [pscustomobject]@{ AppId = '11111111-0000-0000-0000-000000000001'; Name = 'App T'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $false; IsPublished = $true; SyncState = 'Synced'
                    Dependencies = @([pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a'; Name = 'App A' }) }
                [pscustomobject]@{ AppId = '22222222-0000-0000-0000-000000000002'; Name = 'App U'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $false; IsPublished = $true; SyncState = 'Synced'
                    Dependencies = @([pscustomobject]@{ AppId = 'cccccccc-0000-0000-0000-00000000000c'; Name = 'App C' }) }
                [pscustomobject]@{ AppId = 'bbbbbbbb-0000-0000-0000-00000000000b'; Name = 'App B'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced'
                    Dependencies = @([pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a'; Name = 'App A' }) }
                [pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a'; Name = 'App A'; Publisher = 'Contoso'; Version = [version]'2.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced'; Dependencies = @() }
                [pscustomobject]@{ AppId = 'cccccccc-0000-0000-0000-00000000000c'; Name = 'App C'; Publisher = 'Contoso'; Version = [version]'3.0.0.0'; IsInstalled = $false; IsPublished = $true; SyncState = 'NotSynced'; Dependencies = @() }
            }
        }

        It 'blocks unpublish while a published, not installed app depends on the selection' {
            $plan = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB -Unpublish
            $plan.blocked.Count | Should -Be 1
            $plan.blocked[0] | Should -Match 'App T'
            $plan.blocked[0] | Should -Match 'published'
        }

        It 'does not let a not installed dependent block a plain uninstall' {
            (Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB).blocked.Count | Should -Be 0
        }

        It 'does not block when the published dependent is part of the selection' {
            $plan = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB, '11111111-0000-0000-0000-000000000001' -Unpublish
            $plan.blocked.Count | Should -Be 0
            $plan.actions[0].name | Should -Be 'App T'
        }

        It 'checks an app that is only published' {
            $plan = Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdC -Unpublish
            $plan.blocked.Count | Should -Be 1
            $plan.blocked[0] | Should -Match 'App U'
        }

        It 'reports each selected app once even when several versions are published' {
            Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
                [pscustomobject]@{ AppId = '11111111-0000-0000-0000-000000000001'; Name = 'App T'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $false; IsPublished = $true; SyncState = 'Synced'
                    Dependencies = @([pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a'; Name = 'App A' }) }
                [pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a'; Name = 'App A'; Publisher = 'Contoso'; Version = [version]'2.0.0.0'; IsInstalled = $true; IsPublished = $true; SyncState = 'Synced'; Dependencies = @() }
                [pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a'; Name = 'App A'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $false; IsPublished = $true; SyncState = 'Synced'; Dependencies = @() }
            }
            (Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA -Unpublish).blocked.Count | Should -Be 1
        }
    }

    It 'changes the fingerprint when the app state changes' {
        $before = (Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB).fingerprint
        $same = (Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB).fingerprint
        $same | Should -Be $before
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = 'bbbbbbbb-0000-0000-0000-00000000000b'; Name = 'App B'; Publisher = 'Contoso'; Version = [version]'1.0.0.1'; IsInstalled = $true; IsPublished = $true; Dependencies = @([pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a' }) }
            [pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a'; Name = 'App A'; Publisher = 'Contoso'; Version = [version]'2.0.0.0'; IsInstalled = $true; IsPublished = $true; Dependencies = @() }
        }
        (Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB).fingerprint | Should -Not -Be $before
    }

    It 'serializes arrays as arrays, including empty ones' {
        $json = ConvertTo-Json -InputObject (Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB) -Depth 6 -Compress
        $json | Should -Match '"blocked":\[\]'
        $json | Should -Match '"warnings":\[\]'
        $json | Should -Match '"summary":\['
        $json | Should -Not -Match 'Date\('
    }
}

Describe 'Invoke-BcDockyardUninstall' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'other;running'
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev'; 'other' }
        Mock -ModuleName BcDockyard UnInstall-BcContainerApp { }
        Mock -ModuleName BcDockyard UnPublish-BcContainerApp { }
        Set-StandardApps
        $script:PlanJson = ConvertTo-Json -InputObject (Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA, $script:IdB -Unpublish) -Depth 6
        $global:BcdLog = @()
    }

    AfterEach {
        Remove-Variable -Name BcdLog -Scope Global -ErrorAction SilentlyContinue
    }

    It 'runs the plan in order: uninstall with -Force and never -doNotSaveData, then unpublish' {
        Mock -ModuleName BcDockyard UnInstall-BcContainerApp { $global:BcdLog += "uninstall:${name}:${version}:${tenant}" }
        Mock -ModuleName BcDockyard UnPublish-BcContainerApp { $global:BcdLog += "unpublish:${name}:${version}" }
        $r = Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson $script:PlanJson
        $r.ok | Should -BeTrue
        $r.done | Should -Be 4
        $global:BcdLog -join ',' | Should -Be 'uninstall:App B:1.0.0.0:default,unpublish:App B:1.0.0.0,uninstall:App A:2.0.0.0:default,unpublish:App A:2.0.0.0'
        Should -Invoke -CommandName UnInstall-BcContainerApp -ModuleName BcDockyard -Times 2 -Exactly -ParameterFilter { $Force -and -not $doNotSaveData -and -not $doNotSaveSchema -and $containerName -eq 'bcdev' }
        Should -Invoke -CommandName UnInstall-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly -ParameterFilter { $doNotSaveData }
        Should -Invoke -CommandName UnPublish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly -ParameterFilter { $doNotSaveData }
        @($r.perApp | Where-Object { $_.outcome -eq 'done' }).Count | Should -Be 4
    }

    It 'rejects the plan when the state changed since the preview' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = 'bbbbbbbb-0000-0000-0000-00000000000b'; Name = 'App B'; Publisher = 'Contoso'; Version = [version]'1.5.0.0'; IsInstalled = $true; IsPublished = $true; Dependencies = @([pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a' }) }
            [pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a'; Name = 'App A'; Publisher = 'Contoso'; Version = [version]'2.0.0.0'; IsInstalled = $true; IsPublished = $true; Dependencies = @() }
        }
        { Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage '*state changed since preview*'
        Should -Invoke -CommandName UnInstall-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'rejects the plan when a new app that depends on the selection appeared' {
        Mock -ModuleName BcDockyard Get-BcContainerAppInfo {
            [pscustomobject]@{ AppId = 'ffffffff-0000-0000-0000-00000000000f'; Name = 'New dependent'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $true; IsPublished = $true; Dependencies = @([pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a' }) }
            [pscustomobject]@{ AppId = 'bbbbbbbb-0000-0000-0000-00000000000b'; Name = 'App B'; Publisher = 'Contoso'; Version = [version]'1.0.0.0'; IsInstalled = $true; IsPublished = $true; Dependencies = @([pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a' }) }
            [pscustomobject]@{ AppId = 'aaaaaaaa-0000-0000-0000-00000000000a'; Name = 'App A'; Publisher = 'Contoso'; Version = [version]'2.0.0.0'; IsInstalled = $true; IsPublished = $true; Dependencies = @() }
        }
        { Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage '*state changed since preview*'
    }

    It 'stops at the first failure and reports the rest as notRun' {
        Mock -ModuleName BcDockyard UnInstall-BcContainerApp { if ($name -eq 'App B') { throw 'cannot uninstall App B' } }
        $r = Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson $script:PlanJson
        $r.ok | Should -BeFalse
        $r.failed | Should -Be 1
        $r.notRun | Should -Be 3
        $r.perApp[0].outcome | Should -Be 'failed'
        $r.perApp[0].error | Should -Match 'cannot uninstall App B'
        ($r.perApp[1..3] | ForEach-Object { $_.outcome }) -join ',' | Should -Be 'notRun,notRun,notRun'
        Should -Invoke -CommandName UnPublish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'skips steps that have nothing to do' {
        $noneJson = ConvertTo-Json -InputObject (Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdC) -Depth 6
        $r = Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson $noneJson
        $r.ok | Should -BeTrue
        $r.skipped | Should -Be 1
        $r.perApp[0].outcome | Should -Be 'skipped'
        Should -Invoke -CommandName UnInstall-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'rejects plans for another container, tenant or operation, blocked plans and garbage' {
        { Invoke-BcDockyardUninstall -Name 'other' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage "*made for container 'bcdev'*"
        { Invoke-BcDockyardUninstall -Name 'bcdev' -Tenant 'tenant2' -PlanJson $script:PlanJson } | Should -Throw -ExpectedMessage "*made for tenant 'default'*"
        { Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson ($script:PlanJson -replace '"operation":\s*"uninstall"', '"operation": "install"') } | Should -Throw -ExpectedMessage "*not an 'uninstall' plan*"
        { Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson 'not json' } | Should -Throw -ExpectedMessage '*not valid JSON*'
        $blocked = ConvertTo-Json -InputObject (Get-BcDockyardUninstallPlan -Name 'bcdev' -AppId $script:IdA) -Depth 6
        { Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson $blocked } | Should -Throw -ExpectedMessage '*blocked*'
        Should -Invoke -CommandName UnInstall-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'rejects a plan whose action was tampered with' {
        $tampered = $script:PlanJson -replace '"action":\s*"uninstall"', '"action": "remove"'
        { Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson $tampered } | Should -Throw -ExpectedMessage "*unknown action*"
        $other = $script:PlanJson -replace '"name":\s*"App B"', '"name": "App Z"'
        { Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson $other } | Should -Throw -ExpectedMessage '*not in the container*'
        Should -Invoke -CommandName UnInstall-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
    }

    # Defense in depth: rejected by the invariant checks BEFORE the fingerprint, so each plan also carries a wrong
    # fingerprint and must not produce "state changed".
    Context 'plan invariants' {
        It 'rejects Microsoft apps, bad ids, unselected apps, unknown actions and bad counts' {
            $cases = @(
                @{ Edit = { param($p) $p.actions[0].publisher = 'Microsoft' }; Message = '*Microsoft*' },
                @{ Edit = { param($p) $p.actions[0].appId = 'nope' }; Message = '*invalid app id*' },
                @{ Edit = { param($p) $p.actions[0].appId = 'eeeeeeee-0000-0000-0000-00000000000e' }; Message = '*not selected*' },
                @{ Edit = { param($p) $p.actions[0].action = 'delete' }; Message = '*unknown action*' },
                @{ Edit = { param($p) $p.actions[0].name = '' }; Message = '*invalid app name*' },
                @{ Edit = { param($p) $p.actions[0].version = ('9' * 300) }; Message = '*invalid app version*' },
                @{ Edit = { param($p) $p.appIds = @('nope') }; Message = '*invalid app id*' },
                @{ Edit = { param($p) $p.appIds = @() }; Message = '*invalid app list*' },
                @{ Edit = { param($p) $p.actions = @() }; Message = '*invalid action list*' },
                @{ Edit = { param($p) $p.actions = @(1..101 | ForEach-Object { $p.actions[0] }) }; Message = '*invalid action list*' },
                @{ Edit = { param($p) $p.unpublish = $false }; Message = '*unpublishing was not requested*' }
            )
            foreach ($case in $cases) {
                $caseEdit = $case.Edit
                $json = Edit-PlanJson $script:PlanJson { param($p) $p.fingerprint = $script:ZeroFingerprint; & $caseEdit $p }
                { Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson $json } | Should -Throw -ExpectedMessage $case.Message
            }
            Should -Invoke -CommandName UnInstall-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
            Should -Invoke -CommandName UnPublish-BcContainerApp -ModuleName BcDockyard -Times 0 -Exactly
        }

        It 'rejects a plan without a fingerprint and an envelope mismatch before reading container state' {
            $noFp = Edit-PlanJson $script:PlanJson { param($p) $p.fingerprint = '' }
            { Invoke-BcDockyardUninstall -Name 'bcdev' -PlanJson $noFp } | Should -Throw -ExpectedMessage '*no fingerprint*'
            Should -Invoke -CommandName Get-BcContainerAppInfo -ModuleName BcDockyard -Times 1 -Exactly   # only the one made while building the plan in BeforeEach
        }
    }
}
