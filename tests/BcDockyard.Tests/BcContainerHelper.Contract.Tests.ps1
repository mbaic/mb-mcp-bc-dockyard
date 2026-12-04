# Contract tests against the REAL, pinned BcContainerHelper (installed by .github/scripts/Install-PinnedModule.ps1).
# Run on Windows PowerShell 5.1 and PowerShell 7.6. The weekly contract-drift workflow runs them against the latest version.
#
#  1. Every stub in BcContainerHelperStubs.ps1 has exactly the signature of the real function (names, types, parameter
#     sets, mandatory flags, advanced-function behaviour), so the unit-test doubles cannot drift.
#  2. Every BcContainerHelper command the module invokes exists and accepts every named parameter used (aliases included).
#  3. No common parameter (-ErrorAction, ...) is ever passed to a BcContainerHelper command.
#  4. Every command the module invokes resolves.

BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')

    Import-Module BcContainerHelper -DisableNameChecking
    $script:Bch = Get-Module BcContainerHelper
    Write-Host "BcContainerHelper $($script:Bch.Version) loaded from $($script:Bch.ModuleBase)"

    # Define the stubs under renamed functions (Get-DockyardStubBcContainers for Get-BcContainers, ...) so they can be
    # inspected with Get-Command without ever shadowing the real functions.
    $stubText = (Get-Content -Path (Join-Path $PSScriptRoot 'BcContainerHelperStubs.ps1') -Raw) -replace '(?m)^function global:(\w+)-', 'function $1-DockyardStub'
    . ([scriptblock]::Create($stubText))
    $script:StubCommands = @(Get-Command -Name '*-DockyardStub*' -CommandType Function)

    function Get-RealName {
        param($StubCommand)
        $StubCommand.Name -replace '-DockyardStub', '-'
    }

    function Get-RealCommand {
        param([string] $Name)
        Get-Command -Name $Name -CommandType Function -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike '*-DockyardStub*' } | Select-Object -First 1
    }

    function Get-ParameterShape {
        # A comparable description of one parameter: type plus, per parameter set, the mandatory flag.
        param($Parameter)
        $sets = @($Parameter.ParameterSets.GetEnumerator() | Sort-Object Key | ForEach-Object { '{0}:mandatory={1}' -f $_.Key, $_.Value.IsMandatory })
        '{0} [{1}]' -f $Parameter.ParameterType.FullName, ($sets -join ',')
    }

    $script:ModuleFiles = @(Get-BcDockyardModuleFile)
    $script:Uses = Get-BcDockyardCommandUse -Path $script:ModuleFiles
}

Describe 'BcContainerHelper stubs match the real functions' {
    It 'has stubs to compare' {
        $script:StubCommands.Count | Should -BeGreaterThan 0
    }

    It 'every stub has a real counterpart' {
        $missing = @($script:StubCommands | Where-Object { -not (Get-RealCommand (Get-RealName $_)) } | ForEach-Object { Get-RealName $_ })
        $missing -join ', ' | Should -Be ''
    }

    It 'every stub has the same parameters, types, sets and mandatory flags as the real function' {
        $differences = New-Object System.Collections.Generic.List[string]
        foreach ($stub in $script:StubCommands) {
            $realName = Get-RealName $stub
            $real = Get-RealCommand $realName
            $stubNames = @($stub.Parameters.Keys | Sort-Object)
            $realNames = @($real.Parameters.Keys | Sort-Object)
            if (($stubNames -join ',') -ne ($realNames -join ',')) {
                $differences.Add("${realName}: stub parameters [$($stubNames -join ',')] vs real [$($realNames -join ',')]")
                continue
            }
            foreach ($p in $stubNames) {
                $a = Get-ParameterShape $stub.Parameters[$p]
                $b = Get-ParameterShape $real.Parameters[$p]
                if ($a -ne $b) { $differences.Add("$realName -$p : stub $a vs real $b") }
            }
        }
        $differences -join "`n" | Should -Be ''
    }

    It 'every stub is an advanced function exactly when the real function is' {
        $differences = @($script:StubCommands | ForEach-Object {
                $real = Get-RealCommand (Get-RealName $_)
                if ($_.CmdletBinding -ne $real.CmdletBinding) { "$(Get-RealName $_): stub CmdletBinding=$($_.CmdletBinding) real=$($real.CmdletBinding)" }
            })
        $differences -join "`n" | Should -Be ''
    }

    It 'reports which used commands accept common parameters (informational)' {
        $stubRealNames = @($script:StubCommands | ForEach-Object { Get-RealName $_ })
        $used = @($script:Uses | Where-Object { $stubRealNames -contains $_.Name } | ForEach-Object { $_.Name } | Sort-Object -Unique)
        foreach ($name in $used) {
            $real = Get-RealCommand $name
            Write-Host ("{0} (module {1}): CmdletBinding={2}, accepts -ErrorAction={3}" -f $name, $real.Source, $real.CmdletBinding, $real.Parameters.ContainsKey('ErrorAction'))
        }
        $used.Count | Should -BeGreaterThan 0
    }
}

Describe 'the module only uses BcContainerHelper as it really is' {
    It 'every BcContainerHelper command invoked by the module exists in the module' {
        $missing = @($script:Uses | Where-Object { $_.Name -match 'BcContainer' -or $_.Name -in @('Sort-AppFilesByDependencies', 'Get-AppJsonFromAppFile') } |
                Where-Object { -not (Get-RealCommand $_.Name) } |
                ForEach-Object { "$($_.File):$($_.Line) $($_.Name)" })
        $missing -join "`n" | Should -Be ''
    }

    It 'every named parameter used on a BcContainerHelper command exists (aliases included)' {
        $problems = New-Object System.Collections.Generic.List[string]
        foreach ($use in $script:Uses) {
            $real = Get-RealCommand $use.Name
            if (-not $real) { continue }
            $known = New-Object System.Collections.Generic.List[string]
            foreach ($p in $real.Parameters.Values) {
                $known.Add($p.Name)
                foreach ($alias in $p.Aliases) { $known.Add($alias) }
            }
            foreach ($parameter in $use.Parameters) {
                if (-not ($known | Where-Object { $_ -ieq $parameter })) {
                    $problems.Add("$($use.File):$($use.Line) $($use.Name) has no parameter -$parameter")
                }
            }
        }
        $problems -join "`n" | Should -Be ''
    }

    It 'never passes a common parameter to a BcContainerHelper command' {
        $problems = @($script:Uses | Where-Object { Get-RealCommand $_.Name } | ForEach-Object {
                $use = $_
                foreach ($p in $use.Parameters) {
                    if ($script:CommonParameterName -contains $p) { "$($use.File):$($use.Line) $($use.Name) -$p" }
                }
            })
        $problems -join "`n" | Should -Be ''
    }

    It 'every command invoked by the module resolves' {
        $internal = New-Object System.Collections.Generic.List[string]
        foreach ($file in $script:ModuleFiles) {
            $tokens = $null; $errors = $null
            $ast = [System.Management.Automation.Language.Parser]::ParseFile($file, [ref] $tokens, [ref] $errors)
            foreach ($def in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)) { $internal.Add($def.Name) }
        }
        $unresolved = New-Object System.Collections.Generic.List[string]
        foreach ($use in $script:Uses) {
            if ($use.Name -eq 'docker') { continue }            # native command, resolved at run time on the docker host
            if ($internal -contains $use.Name) { continue }     # module-internal function
            if (Get-Command -Name $use.Name -ErrorAction SilentlyContinue) { continue }
            $unresolved.Add("$($use.File):$($use.Line) $($use.Name)")
        }
        $unresolved -join "`n" | Should -Be ''
    }
}
