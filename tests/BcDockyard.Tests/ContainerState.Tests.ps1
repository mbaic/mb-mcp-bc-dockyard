BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')
    Import-BcDockyardForTest
    Initialize-FakeDocker
}

AfterAll {
    Remove-FakeDocker
    Remove-BcDockyardForTest
}

Describe 'Restart-BcDockyardContainer' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bcstopped;exited'
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev'; 'bcstopped' }
        Mock -ModuleName BcDockyard Restart-BcContainer { }
    }

    It 'restarts a running container' {
        $r = Restart-BcDockyardContainer -Name 'bcdev'
        $r.name | Should -Be 'bcdev'
        $r.previousState | Should -Be 'running'
        $r.state | Should -Be 'running'
        $r.action | Should -Be 'restarted'
        $r.durationSeconds | Should -BeGreaterOrEqual 0
        Should -Invoke -CommandName Restart-BcContainer -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $containerName -eq 'bcdev' }
    }

    It 'starts a stopped container (restart also starts, like the reference menu)' {
        $r = Restart-BcDockyardContainer -Name 'bcstopped'
        $r.previousState | Should -Be 'exited'
        $r.action | Should -Be 'started'
        Should -Invoke -CommandName Restart-BcContainer -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $containerName -eq 'bcstopped' }
    }

    It 'rejects an unknown container without calling BcContainerHelper' {
        { Restart-BcDockyardContainer -Name 'nope' } | Should -Throw -ExpectedMessage '*does not exist*'
        Should -Invoke -CommandName Restart-BcContainer -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'passes errors from BcContainerHelper through' {
        Mock -ModuleName BcDockyard Restart-BcContainer { throw 'restart failed badly' }
        { Restart-BcDockyardContainer -Name 'bcdev' } | Should -Throw -ExpectedMessage '*restart failed badly*'
    }
}

Describe 'Stop-BcDockyardContainer' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bcstopped;exited'
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev'; 'bcstopped' }
        Mock -ModuleName BcDockyard Stop-BcContainer { }
    }

    It 'stops a running container' {
        $r = Stop-BcDockyardContainer -Name 'bcdev'
        $r.previousState | Should -Be 'running'
        $r.action | Should -Be 'stopped'
        $r.durationSeconds | Should -BeGreaterOrEqual 0
        Should -Invoke -CommandName Stop-BcContainer -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $containerName -eq 'bcdev' }
    }

    It 'does nothing and reports action none for a container that is not running' {
        $r = Stop-BcDockyardContainer -Name 'bcstopped'
        $r.previousState | Should -Be 'exited'
        $r.state | Should -Be 'exited'
        $r.action | Should -Be 'none'
        Should -Invoke -CommandName Stop-BcContainer -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'rejects an unknown container' {
        { Stop-BcDockyardContainer -Name 'nope' } | Should -Throw -ExpectedMessage '*does not exist*'
        Should -Invoke -CommandName Stop-BcContainer -ModuleName BcDockyard -Times 0 -Exactly
    }
}
