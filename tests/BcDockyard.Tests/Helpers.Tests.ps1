BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')
    Import-BcDockyardForTest
    Initialize-FakeDocker
}

AfterAll {
    Remove-FakeDocker
    Remove-BcDockyardForTest
}

Describe 'Format-BcDockyardEventMessage' {
    It 'extracts the key lines and strips <ii> markers' {
        $message = @(
            'Server instance: BC',
            'Session ID: 12',
            'Type: Microsoft.Dynamics.Nav.Types.NavCSideException',
            'Message: <ii>Customer</ii> was not found',
            'User: SYSTEM',
            'Other: ignored'
        ) -join "`r`n"
        $r = InModuleScope BcDockyard -Parameters @{ Message = $message } { param($Message) Format-BcDockyardEventMessage -Message $Message }
        $r.Count | Should -Be 3
        $r[0] | Should -Be 'Type: Microsoft.Dynamics.Nav.Types.NavCSideException'
        $r[1] | Should -Be 'Message: Customer was not found'
        $r[2] | Should -Be 'User: SYSTEM'
    }

    It 'falls back to the first 6 lines when no key line exists' {
        $message = (1..9 | ForEach-Object { "line $_" }) -join "`n"
        $r = InModuleScope BcDockyard -Parameters @{ Message = $message } { param($Message) Format-BcDockyardEventMessage -Message $Message }
        $r.Count | Should -Be 6
        $r[5] | Should -Be 'line 6'
    }

    It 'truncates long lines to MaxLength' {
        $message = 'Message: ' + ('x' * 1000)
        $r = InModuleScope BcDockyard -Parameters @{ Message = $message } { param($Message) Format-BcDockyardEventMessage -Message $Message -MaxLength 50 }
        $r.Count | Should -Be 1
        $r[0].Length | Should -Be 50
        $r[0] | Should -Match '\.\.\.$'
    }

    It 'returns one empty array for an empty message (0 lines)' {
        $r = InModuleScope BcDockyard { Format-BcDockyardEventMessage -Message '' }
        ($r -is [array]) | Should -BeTrue
        $r.Count | Should -Be 0
    }

    It 'returns one array with a single line (1 line)' {
        $r = InModuleScope BcDockyard { Format-BcDockyardEventMessage -Message 'only one line' }
        ($r -is [array]) | Should -BeTrue
        $r.Count | Should -Be 1
        $r[0] | Should -Be 'only one line'
    }
}

Describe 'ConvertTo-BcDockyardIsoString' {
    It 'converts DateTime to ISO 8601 UTC' {
        $r = InModuleScope BcDockyard { ConvertTo-BcDockyardIsoString ([datetime]::SpecifyKind([datetime]'2026-12-04T13:30:00', 'Utc')) }
        $r | Should -Be '2026-12-04T13:30:00.0000000Z'
    }

    It 'returns $null for $null' {
        InModuleScope BcDockyard { ConvertTo-BcDockyardIsoString $null } | Should -BeNullOrEmpty
    }

    It 'never leaves a Date(...) token in JSON on this host' {
        $json = InModuleScope BcDockyard {
            $o = [pscustomobject]@{ t = ConvertTo-BcDockyardIsoString ([datetime]::UtcNow) }
            ConvertTo-Json -InputObject $o -Compress
        }
        $json | Should -Not -Match 'Date\('
        $json | Should -Match '"t":"\d{4}-\d{2}-\d{2}T[\d:.]+Z"'
    }
}

Describe 'Limit-BcDockyardText' {
    It 'keeps short text untouched' {
        $r = InModuleScope BcDockyard { Limit-BcDockyardText -Text 'abc' -MaxChars 10 }
        $r.Text | Should -Be 'abc'
        $r.Truncated | Should -BeFalse
    }

    It 'keeps the tail of long text' {
        $r = InModuleScope BcDockyard { Limit-BcDockyardText -Text '0123456789' -MaxChars 4 }
        $r.Text | Should -Be '6789'
        $r.Truncated | Should -BeTrue
    }
}

Describe 'Get-BcDockyardHint' {
    It 'maps access denied to the permissions hint' {
        InModuleScope BcDockyard { Get-BcDockyardHint -Message 'Access is denied.' } | Should -Match 'Check-BcContainerHelperPermissions -Fix'
    }

    It 'maps a missing docker engine to a hint' {
        InModuleScope BcDockyard { Get-BcDockyardHint -Message 'error during connect: the docker daemon is not running' } | Should -Match 'Docker'
    }

    It 'returns $null for unknown text' {
        InModuleScope BcDockyard { Get-BcDockyardHint -Message 'something else' } | Should -BeNullOrEmpty
    }
}

Describe 'Assert-BcDockyardContainer' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bcstopped;exited', 'sql;running'
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev'; 'bcstopped' }
    }

    It 'rejects invalid names before anything else' {
        { InModuleScope BcDockyard { Assert-BcDockyardContainer -Name 'bad name;rm' } } | Should -Throw
        { InModuleScope BcDockyard { Assert-BcDockyardContainer -Name '-leading' } } | Should -Throw
        { InModuleScope BcDockyard { Assert-BcDockyardContainer -Name ('a' * 65) } } | Should -Throw
    }

    It 'rejects an unknown container' {
        { InModuleScope BcDockyard { Assert-BcDockyardContainer -Name 'nope' } } | Should -Throw -ExpectedMessage "*'nope' does not exist*"
    }

    It 'rejects a docker container that is not a Business Central container' {
        { InModuleScope BcDockyard { Assert-BcDockyardContainer -Name 'sql' } } | Should -Throw -ExpectedMessage '*not a Business Central container*'
    }

    It 'returns name and state for a known container' {
        $r = InModuleScope BcDockyard { Assert-BcDockyardContainer -Name 'bcdev' }
        $r.Name | Should -Be 'bcdev'
        $r.State | Should -Be 'running'
    }

    It 'rejects a stopped container when it must be running' {
        { InModuleScope BcDockyard { Assert-BcDockyardContainer -Name 'bcstopped' -RequireRunning } } | Should -Throw -ExpectedMessage '*is exited*needs it running*'
    }

    It 'accepts a stopped container when it need not be running' {
        (InModuleScope BcDockyard { Assert-BcDockyardContainer -Name 'bcstopped' }).State | Should -Be 'exited'
    }

    It 'works when Get-BcContainers returns a single name' {
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev' }
        (InModuleScope BcDockyard { Assert-BcDockyardContainer -Name 'bcdev' }).Name | Should -Be 'bcdev'
    }

    It 'rejects everything when there are no BC containers' {
        Mock -ModuleName BcDockyard Get-BcContainers { }
        { InModuleScope BcDockyard { Assert-BcDockyardContainer -Name 'bcdev' } } | Should -Throw -ExpectedMessage '*does not exist*'
    }
}
