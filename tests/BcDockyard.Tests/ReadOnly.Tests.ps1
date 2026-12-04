BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')
    Import-BcDockyardForTest
    Initialize-FakeDocker
}

AfterAll {
    Remove-FakeDocker
    Remove-BcDockyardForTest
}

Describe 'parameter validation' {
    It 'rejects bad container names on every function that takes -Name' {
        foreach ($name in 'Get-BcDockyardContainerStatus', 'Get-BcDockyardContainerLog', 'Get-BcDockyardEventLogError', 'Get-BcDockyardApiInfo',
            'Get-BcDockyardApp', 'Restart-BcDockyardContainer', 'Stop-BcDockyardContainer') {
            { & $name -Name 'bad name' } | Should -Throw
            { & $name -Name '..\evil' } | Should -Throw
            { & $name -Name '' } | Should -Throw
        }
    }

    It 'rejects bad tenants' {
        { Get-BcDockyardApp -Name 'bcdev' -Tenant 'a b' } | Should -Throw
        { Get-BcDockyardApiInfo -Name 'bcdev' -Tenant "x'; drop" } | Should -Throw
        { Get-BcDockyardApp -Name 'bcdev' -Tenant ('t' * 65) } | Should -Throw
    }

    It 'rejects out-of-range line and event counts' {
        { Get-BcDockyardContainerLog -Name 'bcdev' -Lines 0 } | Should -Throw
        { Get-BcDockyardContainerLog -Name 'bcdev' -Lines 2001 } | Should -Throw
        { Get-BcDockyardEventLogError -Name 'bcdev' -Count 0 } | Should -Throw
        { Get-BcDockyardEventLogError -Name 'bcdev' -Count 201 } | Should -Throw
    }
}

Describe 'Get-BcDockyardContainer' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bctest;exited', 'bcdev;running'
    }

    It 'returns containers sorted by name with state and labels' {
        Mock -ModuleName BcDockyard Get-BcContainers {
            [pscustomobject]@{ name = 'bctest'; status = 'Exited (0) 2 days ago'; version = '25.0.1.0'; country = 'de'; platform = '25.0.0.0'; image = 'mcr/bc:25' }
            [pscustomobject]@{ name = 'bcdev'; status = 'Up 2 hours (healthy)'; version = '26.0.1.0'; country = 'w1'; platform = '26.0.0.0'; image = 'mcr/bc:26' }
        }
        $r = Get-BcDockyardContainer
        $r.Count | Should -Be 2
        $r[0].name | Should -Be 'bcdev'
        $r[0].state | Should -Be 'running'
        $r[0].bcVersion | Should -Be '26.0.1.0'
        $r[0].country | Should -Be 'w1'
        $r[0].platform | Should -Be '26.0.0.0'
        $r[0].image | Should -Be 'mcr/bc:26'
        $r[1].name | Should -Be 'bctest'
        $r[1].state | Should -Be 'exited'
    }

    It 'returns an array for 0 containers' {
        Mock -ModuleName BcDockyard Get-BcContainers { }
        $r = Get-BcDockyardContainer
        ($r -is [array]) | Should -BeTrue
        $r.Count | Should -Be 0
        (ConvertTo-Json -InputObject $r -Compress) | Should -Be '[]'
    }

    It 'returns an array for 1 container' {
        Mock -ModuleName BcDockyard Get-BcContainers {
            [pscustomobject]@{ name = 'bcdev'; status = 'Up'; version = '26.0.1.0'; country = 'w1'; platform = '26.0.0.0'; image = 'i' }
        }
        $r = Get-BcDockyardContainer
        ($r -is [array]) | Should -BeTrue
        $r.Count | Should -Be 1
        (ConvertTo-Json -InputObject $r -Compress) | Should -Match '^\[\{.*\}\]$'
    }

    It 'passes -includeLabels and nothing else' {
        Mock -ModuleName BcDockyard Get-BcContainers { }
        $null = Get-BcDockyardContainer
        Should -Invoke -CommandName Get-BcContainers -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $includeLabels }
    }
}

Describe 'Get-BcDockyardContainerStatus' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bcstopped;exited'
        Mock -ModuleName BcDockyard Get-BcContainers {
            if ($includeLabels) {
                [pscustomobject]@{ name = 'bcdev'; version = '26.0.1.0'; country = 'w1' }
                [pscustomobject]@{ name = 'bcstopped'; version = '25.0.1.0'; country = 'de' }
            }
            else { 'bcdev'; 'bcstopped' }
        }
        Mock -ModuleName BcDockyard Get-BcContainerServerConfiguration {
            [pscustomobject]@{
                ServerInstance = 'BC'; ClientServicesCredentialType = 'NavUserPassword'; ApiServicesEnabled = 'true'; ODataServicesEnabled = 'false'
                DeveloperServicesPort = '7049'; ODataServicesPort = '7048'; ODataServicesSSLEnabled = 'false'; Multitenant = 'false'
            }
        }
    }

    It 'returns configuration and resource usage for a running container' {
        Set-FakeDocker -Sub 'stats' -Out '1.25%;512MiB / 4GiB;1.2kB / 3kB;0B / 0B'
        $r = Get-BcDockyardContainerStatus -Name 'bcdev'
        $r.name | Should -Be 'bcdev'
        $r.state | Should -Be 'running'
        $r.bcVersion | Should -Be '26.0.1.0'
        $r.serverInstance | Should -Be 'BC'
        $r.authentication | Should -Be 'NavUserPassword'
        $r.apiServicesEnabled | Should -BeTrue
        $r.odataServicesEnabled | Should -BeFalse
        $r.developerServicesPort | Should -Be 7049
        $r.odataPort | Should -Be 7048
        $r.ssl | Should -BeFalse
        $r.multitenant | Should -BeFalse
        $r.cpuPercent | Should -Be 1.25
        $r.memoryUsage | Should -Be '512MiB / 4GiB'
        $r.netIO | Should -Be '1.2kB / 3kB'
        $r.blockIO | Should -Be '0B / 0B'
    }

    It 'leaves configuration and resource fields empty for a stopped container' {
        $r = Get-BcDockyardContainerStatus -Name 'bcstopped'
        $r.state | Should -Be 'exited'
        $r.country | Should -Be 'de'
        $r.serverInstance | Should -BeNullOrEmpty
        $r.cpuPercent | Should -BeNullOrEmpty
        Should -Invoke -CommandName Get-BcContainerServerConfiguration -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'calls docker stats once with --no-stream' {
        Set-FakeDocker -Sub 'stats' -Out '0.00%;1MiB / 2GiB;0B / 0B;0B / 0B'
        Clear-FakeDockerCall
        $null = Get-BcDockyardContainerStatus -Name 'bcdev'
        @(Get-FakeDockerCall | Where-Object { $_ -like 'stats --no-stream*bcdev' }).Count | Should -Be 1
    }

    It 'throws a clear error for an unknown container' {
        { Get-BcDockyardContainerStatus -Name 'nope' } | Should -Throw -ExpectedMessage "*'nope' does not exist*"
    }
}

Describe 'Get-BcDockyardContainerLog' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running'
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev' }
        Clear-FakeDockerCall
    }

    It 'passes --tail and returns stdout and stderr in one string' {
        Set-FakeDocker -Sub 'logs' -Out 'out line 1', 'out line 2' -Err 'err line'
        $r = Get-BcDockyardContainerLog -Name 'bcdev' -Lines 25
        $r.container | Should -Be 'bcdev'
        $r.text | Should -Match 'out line 1'
        $r.text | Should -Match 'err line'
        $r.truncated | Should -BeFalse
        $r.lines | Should -Be 3
        @(Get-FakeDockerCall | Where-Object { $_ -eq 'logs --tail 25 bcdev' }).Count | Should -Be 1
    }

    It 'defaults to 100 lines' {
        Set-FakeDocker -Sub 'logs' -Out 'x'
        $null = Get-BcDockyardContainerLog -Name 'bcdev'
        @(Get-FakeDockerCall | Where-Object { $_ -eq 'logs --tail 100 bcdev' }).Count | Should -Be 1
    }

    It 'truncates to 64 KB and keeps the tail' {
        $big = 1..2000 | ForEach-Object { 'line {0:D5} {1}' -f $_, ('x' * 60) }
        Set-FakeDocker -Sub 'logs' -Out $big
        $r = Get-BcDockyardContainerLog -Name 'bcdev' -Lines 2000
        $r.truncated | Should -BeTrue
        $r.text.Length | Should -Be 65536
        $r.text | Should -Match 'line 02000'
    }

    It 'throws when docker logs fails, even under ErrorActionPreference Stop' {
        Set-FakeDocker -Sub 'logs' -Err 'Error response from daemon: No such container: bcdev' -Code 1
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Stop'
        try {
            { Get-BcDockyardContainerLog -Name 'bcdev' } | Should -Throw -ExpectedMessage '*docker logs failed with exit code 1*No such container*'
        }
        finally {
            $ErrorActionPreference = $previous
        }
    }
}

Describe 'Get-BcDockyardEventLogError' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bcstopped;exited'
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev'; 'bcstopped' }
    }

    It 'returns events newest first with ISO UTC times and formatted lines' {
        Mock -ModuleName BcDockyard Invoke-ScriptInBcContainer {
            [pscustomobject]@{ Time = [datetime]::SpecifyKind([datetime]'2026-12-04T10:00:00', 'Utc'); Level = 'Error'; Message = "Type: A`r`nMessage: <ii>first</ii>`r`nnoise" }
            'a progress string that must be ignored'
            [pscustomobject]@{ Time = [datetime]::SpecifyKind([datetime]'2026-12-04T12:00:00', 'Utc'); Level = 'Critical'; Message = 'Message: second' }
        }
        $r = Get-BcDockyardEventLogError -Name 'bcdev' -Count 5
        $r.Count | Should -Be 2
        $r[0].timeUtc | Should -Be '2026-12-04T12:00:00.0000000Z'
        $r[0].level | Should -Be 'Critical'
        $r[0].lines.Count | Should -Be 1
        $r[1].lines[1] | Should -Be 'Message: first'
        (ConvertTo-Json -InputObject $r -Depth 5 -Compress) | Should -Not -Match 'Date\('
    }

    It 'returns an array for 0 events' {
        Mock -ModuleName BcDockyard Invoke-ScriptInBcContainer { }
        $r = Get-BcDockyardEventLogError -Name 'bcdev'
        ($r -is [array]) | Should -BeTrue
        $r.Count | Should -Be 0
        (ConvertTo-Json -InputObject $r -Compress) | Should -Be '[]'
    }

    It 'returns an array for 1 event whose lines is also an array' {
        Mock -ModuleName BcDockyard Invoke-ScriptInBcContainer {
            [pscustomobject]@{ Time = [datetime]::UtcNow; Level = 'Error'; Message = 'Message: only' }
        }
        $r = Get-BcDockyardEventLogError -Name 'bcdev'
        ($r -is [array]) | Should -BeTrue
        $r.Count | Should -Be 1
        ($r[0].lines -is [array]) | Should -BeTrue
        (ConvertTo-Json -InputObject $r -Depth 5 -Compress) | Should -Match '"lines":\["Message: only"\]'
    }

    It 'passes the count to the container script and needs a running container' {
        Mock -ModuleName BcDockyard Invoke-ScriptInBcContainer { }
        $null = Get-BcDockyardEventLogError -Name 'bcdev' -Count 7
        Should -Invoke -CommandName Invoke-ScriptInBcContainer -ModuleName BcDockyard -Times 1 -Exactly -ParameterFilter { $containerName -eq 'bcdev' -and $argumentList[0] -eq 7 }
        { Get-BcDockyardEventLogError -Name 'bcstopped' } | Should -Throw -ExpectedMessage '*needs it running*'
    }
}

Describe 'Get-BcDockyardApiInfo' {
    BeforeEach {
        Set-FakeDocker -Sub 'ps' -Out 'bcdev;running', 'bcstopped;exited'
        Mock -ModuleName BcDockyard Get-BcContainers { 'bcdev'; 'bcstopped' }
        Mock -ModuleName BcDockyard Test-BcDockyardHostResolves { $true }
        Mock -ModuleName BcDockyard Get-BcContainerIpAddress { '172.30.1.5' }
    }

    It 'builds http endpoints with the container name and a published port' {
        Mock -ModuleName BcDockyard Get-BcContainerServerConfiguration {
            [pscustomobject]@{ ServerInstance = 'BC'; ApiServicesEnabled = 'true'; ODataServicesEnabled = 'true'; ODataServicesSSLEnabled = 'false'; ODataServicesPort = '7048'; ClientServicesCredentialType = 'Windows'; Multitenant = 'false' }
        }
        Set-FakeDocker -Sub 'port' -Out '7048/tcp -> 0.0.0.0:7148', '7049/tcp -> 0.0.0.0:7049'
        $r = Get-BcDockyardApiInfo -Name 'bcdev' -Tenant 'default'
        $r.protocol | Should -Be 'http'
        $r.port | Should -Be 7048
        $r.hostName | Should -Be 'bcdev'
        $r.hostResolves | Should -BeTrue
        $r.containerIp | Should -BeNullOrEmpty
        $r.publishedPort | Should -Be 7148
        $r.endpoints.companies | Should -Be 'http://bcdev:7048/BC/api/v2.0/companies?tenant=default'
        $r.endpoints.metadata | Should -Be 'http://bcdev:7048/BC/api/v2.0/$metadata?tenant=default'
        $r.endpoints.odataV4 | Should -Match '^http://bcdev:7048/BC/ODataV4/Company'
        $r.endpoints.customApiTemplate | Should -Match '^http://bcdev:7048/BC/api/<publisher>'
        ($r.notes -is [array]) | Should -BeTrue
        Should -Invoke -CommandName Get-BcContainerIpAddress -ModuleName BcDockyard -Times 0 -Exactly
    }

    It 'uses https and notes the certificate for SSL containers' {
        Mock -ModuleName BcDockyard Get-BcContainerServerConfiguration {
            [pscustomobject]@{ ServerInstance = 'BC'; ApiServicesEnabled = 'true'; ODataServicesEnabled = 'true'; ODataServicesSSLEnabled = 'true'; ODataServicesPort = '7048'; ClientServicesCredentialType = 'NavUserPassword'; Multitenant = 'true' }
        }
        Set-FakeDocker -Sub 'port'
        $r = Get-BcDockyardApiInfo -Name 'bcdev' -Tenant 'tenant1'
        $r.protocol | Should -Be 'https'
        $r.multitenant | Should -BeTrue
        $r.publishedPort | Should -BeNullOrEmpty
        $r.endpoints.companies | Should -Be 'https://bcdev:7048/BC/api/v2.0/companies?tenant=tenant1'
        ($r.notes -join ' ') | Should -Match 'self-signed'
        ($r.notes -join ' ') | Should -Match 'not published'
    }

    It 'falls back to the container IP when the name does not resolve' {
        Mock -ModuleName BcDockyard Test-BcDockyardHostResolves { $false }
        Mock -ModuleName BcDockyard Get-BcContainerServerConfiguration {
            [pscustomobject]@{ ServerInstance = 'BC'; ApiServicesEnabled = 'false'; ODataServicesEnabled = 'true'; ODataServicesSSLEnabled = 'false'; ODataServicesPort = ''; ClientServicesCredentialType = 'Windows'; Multitenant = 'false' }
        }
        Set-FakeDocker -Sub 'port'
        $r = Get-BcDockyardApiInfo -Name 'bcdev'
        $r.hostResolves | Should -BeFalse
        $r.containerIp | Should -Be '172.30.1.5'
        $r.hostName | Should -Be '172.30.1.5'
        $r.port | Should -Be 7048
        $r.apiServicesEnabled | Should -BeFalse
        $r.endpoints.companies | Should -Be 'http://172.30.1.5:7048/BC/api/v2.0/companies?tenant=default'
        ($r.notes -join ' ') | Should -Match 'HTTP 405'
    }

    It 'needs a running container' {
        { Get-BcDockyardApiInfo -Name 'bcstopped' } | Should -Throw -ExpectedMessage '*needs it running*'
    }
}
