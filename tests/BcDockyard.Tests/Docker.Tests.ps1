# Native docker behaviour, exercised against a real docker.cmd on PATH (see TestHelpers.ps1).
# Runs on Windows PowerShell 5.1 and PowerShell 7.

BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')
    Import-BcDockyardForTest
    Initialize-FakeDocker
}

AfterAll {
    Remove-FakeDocker
    Remove-BcDockyardForTest
}

Describe 'Invoke-BcDockyardDocker' {
    BeforeEach {
        Clear-FakeDockerCall
    }

    It 'returns stdout lines and exit code 0' {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bctest;exited'
        $r = InModuleScope BcDockyard { Invoke-BcDockyardDocker -Arguments @('ps', '-a') }
        $r.ExitCode | Should -Be 0
        $r.Stdout.Count | Should -Be 2
        $r.Stdout[0] | Should -Be 'bcdev;running'
        $r.Stderr.Count | Should -Be 0
    }

    It 'does not throw on stderr output with exit code 0, even when the caller uses ErrorActionPreference Stop' {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running' -Err 'warning: something harmless on stderr'
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Stop'
        try {
            $r = InModuleScope BcDockyard { Invoke-BcDockyardDocker -Arguments @('ps', '-a') }
        }
        finally {
            $ErrorActionPreference = $previous
        }
        $r.ExitCode | Should -Be 0
        $r.Stdout[0] | Should -Be 'bcdev;running'
        $r.Stderr.Count | Should -Be 1
        $r.Stderr[0] | Should -Match 'harmless'
        $r.Combined.Count | Should -Be 2
    }

    It 'does not leak the Continue preference to the caller' {
        Set-FakeDocker -Sub 'ps' -Out 'x;running'
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Stop'
        try {
            $null = InModuleScope BcDockyard { Invoke-BcDockyardDocker -Arguments @('ps') }
            $ErrorActionPreference | Should -Be 'Stop'
        }
        finally {
            $ErrorActionPreference = $previous
        }
    }

    It 'throws with exit code and stderr text on a non-zero exit code (ErrorActionPreference Stop)' {
        Set-FakeDocker -Sub 'ps' -Err 'error during connect: the docker daemon is not running' -Code 1
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Stop'
        try {
            { InModuleScope BcDockyard { Invoke-BcDockyardDocker -Arguments @('ps', '-a') } } |
                Should -Throw -ExpectedMessage '*docker ps failed with exit code 1*daemon is not running*'
        }
        finally {
            $ErrorActionPreference = $previous
        }
    }

    It 'throws on a non-zero exit code without any stderr text' {
        Set-FakeDocker -Sub 'ps' -Out 'partial output' -Code 3
        { InModuleScope BcDockyard { Invoke-BcDockyardDocker -Arguments @('ps') } } |
            Should -Throw -ExpectedMessage '*exit code 3*partial output*'
    }

    It 'returns the result instead of throwing with -AllowFailure' {
        Set-FakeDocker -Sub 'ps' -Err 'boom' -Code 2
        $r = InModuleScope BcDockyard { Invoke-BcDockyardDocker -Arguments @('ps') -AllowFailure }
        $r.ExitCode | Should -Be 2
        $r.Stderr[0] | Should -Be 'boom'
    }

    It 'passes the arguments through unchanged' {
        Set-FakeDocker -Sub 'logs' -Out 'line'
        $null = InModuleScope BcDockyard { Invoke-BcDockyardDocker -Arguments @('logs', '--tail', '25', 'bcdev') }
        $calls = Get-FakeDockerCall
        $calls.Count | Should -Be 1
        $calls[0] | Should -Be 'logs --tail 25 bcdev'
    }
}

Describe 'Get-BcDockyardContainerState' {
    BeforeEach {
        Clear-FakeDockerCall
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bctest;exited'
    }

    It 'reads the state with a single docker ps call' {
        InModuleScope BcDockyard { Get-BcDockyardContainerState -Name 'bctest' } | Should -Be 'exited'
        (Get-FakeDockerCall).Count | Should -Be 1
    }

    It 'returns $null for an unknown container' {
        InModuleScope BcDockyard { Get-BcDockyardContainerState -Name 'nope' } | Should -BeNullOrEmpty
    }

    It 'throws when docker fails' {
        Set-FakeDocker -Sub 'ps' -Err 'cannot connect' -Code 1
        { InModuleScope BcDockyard { Get-BcDockyardContainerState -Name 'bcdev' } } | Should -Throw -ExpectedMessage '*docker ps failed*'
    }
}
