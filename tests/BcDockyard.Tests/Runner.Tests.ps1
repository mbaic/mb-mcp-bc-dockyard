Describe 'Runner' {
    BeforeAll {
        # The runner is copied next to a stub module (same file names as the real one) so each test controls what
        # the "module" does. Scenario is chosen through the BCD_SCENARIO environment variable of the child process.
        $script:RunnerSource = Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path 'src\BcDockyard\Invoke-BcDockyardOperation.ps1'
        $script:HostExe = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh' } else { 'powershell.exe' }
        $script:Work = Join-Path ([System.IO.Path]::GetTempPath()) ('bcdockyard-runner-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $script:Work | Out-Null
        $script:StubDir = Join-Path $script:Work 'stub'
        New-Item -ItemType Directory -Path $script:StubDir | Out-Null
        Copy-Item -LiteralPath $script:RunnerSource -Destination (Join-Path $script:StubDir 'Invoke-BcDockyardOperation.ps1')

        $psm1 = @'
function Get-BcDockyardHint { param([string] $Message) 'HINT:' + $Message }
function Get-BcDockyardContainer {
    switch ($env:BCD_SCENARIO) {
        'empty' { , @() }
        'one'   { , @([pscustomobject]@{ name = 'bc1' }) }
        'many'  { , @([pscustomobject]@{ name = 'bc1' }, [pscustomobject]@{ name = 'bc2' }) }
        'noise' {
            Write-Output 'stray output'
            Write-Host 'host noise'
            [Console]::Error.WriteLine('stderr noise')
            [pscustomobject]@{ name = 'real' }
        }
        'unicode' { [pscustomobject]@{ name = ([string][char]0x00E4 + [char]0x20AC) } }
        'throw' { throw (New-Object System.InvalidOperationException 'boom from module') }
        default { [pscustomobject]@{ scenario = $env:BCD_SCENARIO } }
    }
}
function Get-BcDockyardContainerStatus {
    param([Parameter(Mandatory)][string] $Name)
    [pscustomobject]@{ name = $Name }
}
function Get-BcDockyardUninstallPlan {
    param([Parameter(Mandatory)][string] $Name, [string] $Tenant, [Parameter(Mandatory)][string[]] $AppId, [switch] $Unpublish)
    [pscustomobject]@{ name = $Name; tenant = $Tenant; appIds = $AppId; count = @($AppId).Count; unpublish = [bool]$Unpublish }
}
function Get-BcDockyardContainerLog {
    param([Parameter(Mandatory)][string] $Name, [int] $Lines)
    [pscustomobject]@{ name = $Name; lines = $Lines; type = $Lines.GetType().Name }
}
Export-ModuleMember -Function Get-BcDockyardContainer, Get-BcDockyardContainerStatus, Get-BcDockyardUninstallPlan, Get-BcDockyardContainerLog
'@
        $psd1 = "@{ RootModule = 'BcDockyard.psm1'; ModuleVersion = '0.0.1'; GUID = '5d7f3f3e-2b1c-4a53-9d5e-0a1b2c3d4e5f'; FunctionsToExport = '*' }"
        [System.IO.File]::WriteAllText((Join-Path $script:StubDir 'BcDockyard.psm1'), $psm1, [System.Text.Encoding]::UTF8)
        [System.IO.File]::WriteAllText((Join-Path $script:StubDir 'BcDockyard.psd1'), $psd1, [System.Text.Encoding]::UTF8)

        function Invoke-RunnerProcess {
            param(
                [string] $Stdin,
                [string] $Scenario = 'default',
                [string] $RunnerFolder = $script:StubDir,
                [string] $ResultPath = (Join-Path $script:Work ([guid]::NewGuid().ToString('N') + '.json'))
            )
            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName = $script:HostExe
            $psi.Arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + (Join-Path $RunnerFolder 'Invoke-BcDockyardOperation.ps1') + '" -ResultPath "' + $ResultPath + '"'
            $psi.UseShellExecute = $false
            $psi.RedirectStandardInput = $true
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.EnvironmentVariables['BCD_SCENARIO'] = $Scenario
            $proc = [System.Diagnostics.Process]::Start($psi)
            $bytes = (New-Object System.Text.UTF8Encoding($false)).GetBytes([string]$Stdin)
            $proc.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
            $proc.StandardInput.Close()
            $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
            $stderrTask = $proc.StandardError.ReadToEndAsync()
            if (-not $proc.WaitForExit(120000)) { $proc.Kill(); throw 'runner child process timed out' }
            $proc.WaitForExit()
            $raw = $null
            $parsed = $null
            if (Test-Path -LiteralPath $ResultPath -PathType Leaf) {
                $raw = [System.IO.File]::ReadAllText($ResultPath, (New-Object System.Text.UTF8Encoding($false)))
                $parsed = $raw | ConvertFrom-Json
            }
            [pscustomobject]@{ Exit = $proc.ExitCode; Stdout = $stdoutTask.Result; Stderr = $stderrTask.Result; Raw = $raw; Result = $parsed; Path = $ResultPath }
        }
    }

    AfterAll {
        Remove-Item -LiteralPath $script:Work -Recurse -Force -ErrorAction SilentlyContinue
    }

    Context 'success path' {
        It 'returns ok=true with data and an empty warnings array' {
            $r = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -Scenario 'default'
            $r.Exit | Should -Be 0
            $r.Result.ok | Should -BeTrue
            $r.Result.data.scenario | Should -Be 'default'
            $r.Raw | Should -Match '"warnings":\s*\[\s*\]'
        }

        It 'keeps arrays with 0, 1 and n items as JSON arrays' {
            $r0 = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -Scenario 'empty'
            $r0.Raw | Should -Match '"data":\s*\[\s*\]'
            $r1 = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -Scenario 'one'
            $r1.Raw | Should -Match '"data":\s*\[\s*\{'
            $rn = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -Scenario 'many'
            @($rn.Result.data).Count | Should -Be 2
        }

        It 'ignores stdout and stderr noise and keeps the last output object' {
            $r = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -Scenario 'noise'
            $r.Exit | Should -Be 0
            $r.Result.ok | Should -BeTrue
            $r.Result.data.name | Should -Be 'real'
            $r.Result.warnings.Count | Should -Be 1
            $r.Result.warnings[0] | Should -BeLike '*unexpected output*'
        }

        It 'writes UTF-8 without BOM and round-trips non-ASCII text' {
            $r = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -Scenario 'unicode'
            $bytes = [System.IO.File]::ReadAllBytes($r.Path)
            ($bytes.Length -gt 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) | Should -BeFalse
            $r.Result.data.name | Should -Be ([string][char]0x00E4 + [char]0x20AC)
        }

        It 'accepts parameter names case-insensitively and passes typed values' {
            $r = Invoke-RunnerProcess -Stdin '{"operation":"get_container_logs","parameters":{"name":"bc1","LINES":25}}'
            $r.Result.ok | Should -BeTrue
            $r.Result.data.name | Should -Be 'bc1'
            $r.Result.data.lines | Should -Be 25
            $r.Result.data.type | Should -Be 'Int32'
        }

        It 'passes string arrays and booleans through' {
            $r = Invoke-RunnerProcess -Stdin '{"operation":"preview_uninstall_apps","parameters":{"Name":"bc1","AppId":["11111111-1111-1111-1111-111111111111"],"Unpublish":true}}'
            $r.Result.ok | Should -BeTrue
            $r.Result.data.count | Should -Be 1
            $r.Result.data.unpublish | Should -BeTrue
            $r.Raw | Should -Match '"appIds":\s*\[\s*"11111111'
        }
    }

    Context 'handled failures (exit 0, ok=false)' {
        It 'fails for <Name>' -ForEach @(
            @{ Name = 'an unknown operation'; Stdin = '{"operation":"format_disk"}'; Match = '*Unknown operation*' }
            @{ Name = 'an excluded operation name'; Stdin = '{"operation":"remove_container"}'; Match = '*Unknown operation*' }
            @{ Name = 'a missing operation'; Stdin = '{"parameters":{}}'; Match = '*needs an operation*' }
            @{ Name = 'a non-string operation'; Stdin = '{"operation":5}'; Match = '*needs an operation*' }
            @{ Name = 'an unknown parameter'; Stdin = '{"operation":"get_container_status","parameters":{"Name":"bc1","Force":true}}'; Match = '*Unknown parameter*' }
            @{ Name = 'a missing required parameter'; Stdin = '{"operation":"get_container_status","parameters":{}}'; Match = "*needs the parameter 'Name'*" }
            @{ Name = 'a wrong parameter type'; Stdin = '{"operation":"get_container_logs","parameters":{"Name":"bc1","Lines":"ten"}}'; Match = '*must be an integer*' }
            @{ Name = 'a number where a string is expected'; Stdin = '{"operation":"get_container_status","parameters":{"Name":5}}'; Match = '*must be a string*' }
            @{ Name = 'a null parameter'; Stdin = '{"operation":"get_container_status","parameters":{"Name":null}}'; Match = '*must not be null*' }
            @{ Name = 'a parameter that is too long'; Stdin = ('{"operation":"get_container_status","parameters":{"Name":"' + ('a' * 65) + '"}}'); Match = '*longer than 64*' }
            @{ Name = 'a string instead of an array'; Stdin = '{"operation":"preview_uninstall_apps","parameters":{"Name":"bc1","AppId":"x"}}'; Match = '*array of strings*' }
            @{ Name = 'too many array items'; Stdin = ('{"operation":"preview_uninstall_apps","parameters":{"Name":"bc1","AppId":[' + ((1..51 | ForEach-Object { '"a"' }) -join ',') + ']}}'); Match = '*more than 50 items*' }
            @{ Name = 'a duplicate parameter spelled differently'; Stdin = '{"operation":"get_container_status","parameters":{"Name":"a","name":"b"}}'; Match = '*' }
            @{ Name = 'an unknown top-level property'; Stdin = '{"operation":"list_containers","command":"calc"}'; Match = '*Unknown request property*' }
            @{ Name = 'empty stdin'; Stdin = ''; Match = '*empty*' }
            @{ Name = 'invalid JSON'; Stdin = '{not json'; Match = '*not valid JSON*' }
            @{ Name = 'a JSON array request'; Stdin = '[1,2]'; Match = '*must be a JSON object*' }
        ) {
            $r = Invoke-RunnerProcess -Stdin $Stdin
            $r.Exit | Should -Be 0
            $r.Result.ok | Should -BeFalse
            $r.Result.error.message | Should -BeLike $Match
        }

        It 'reports a module exception with type, message and hint' {
            $r = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -Scenario 'throw'
            $r.Exit | Should -Be 0
            $r.Result.ok | Should -BeFalse
            $r.Result.error.message | Should -Be 'boom from module'
            $r.Result.error.type | Should -Be 'InvalidOperationException'
            $r.Result.error.hint | Should -Be 'HINT:boom from module'
        }

        It 'reports a missing module as a handled failure' {
            $lonely = Join-Path $script:Work 'lonely'
            New-Item -ItemType Directory -Path $lonely | Out-Null
            Copy-Item -LiteralPath $script:RunnerSource -Destination (Join-Path $lonely 'Invoke-BcDockyardOperation.ps1')
            $r = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -RunnerFolder $lonely
            $r.Exit | Should -Be 0
            $r.Result.ok | Should -BeFalse
            $r.Result.error.hint | Should -BeNullOrEmpty
        }
    }

    Context 'runner crashes (non-zero exit, no result)' {
        It 'exits 2 for a relative result path' {
            $r = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -ResultPath 'result.json'
            $r.Exit | Should -Be 2
            $r.Stderr | Should -BeLike '*ResultPath*'
        }

        It 'exits 2 when the result folder does not exist' {
            $r = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -ResultPath (Join-Path $script:Work 'missing\result.json')
            $r.Exit | Should -Be 2
        }

        It 'exits 3 when the result file cannot be written' {
            # A directory with the result file name makes WriteAllText fail.
            $blocked = Join-Path $script:Work 'blocked.json'
            New-Item -ItemType Directory -Path $blocked | Out-Null
            $r = Invoke-RunnerProcess -Stdin '{"operation":"list_containers"}' -ResultPath $blocked
            $r.Exit | Should -Be 3
        }
    }

    Context 'real module' {
        It 'imports the real module and handles a call without BcContainerHelper or docker as a failure' {
            $real = Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path 'src\BcDockyard'
            $r = Invoke-RunnerProcess -Stdin '{"operation":"get_container_status","parameters":{"Name":"does-not-exist"}}' -RunnerFolder $real
            $r.Exit | Should -Be 0
            $r.Result | Should -Not -BeNullOrEmpty
            if (-not $r.Result.ok) {
                $r.Result.error.message | Should -Not -BeLike 'Unknown*'
                $r.Result.error.type | Should -Not -BeNullOrEmpty
            }
        }

        It 'rejects an unknown operation before importing anything' {
            $real = Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path 'src\BcDockyard'
            $r = Invoke-RunnerProcess -Stdin '{"operation":"nope"}' -RunnerFolder $real
            $r.Result.ok | Should -BeFalse
            $r.Result.error.message | Should -BeLike 'Unknown operation*'
        }
    }
}
