# Shared helpers for the BcDockyard Pester tests. Must stay Windows PowerShell 5.1 compatible.
# Dot-source from BeforeAll in each test file.

$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$script:ModuleRoot = Join-Path $script:RepoRoot 'src\BcDockyard'
$script:StubFile = Join-Path $PSScriptRoot 'BcContainerHelperStubs.ps1'

function Import-BcDockyardForTest {
    # Loads the BcContainerHelper stubs (global functions) and imports the module fresh.
    . (Join-Path $PSScriptRoot 'BcContainerHelperStubs.ps1')
    Get-Module BcDockyard | Remove-Module -Force
    Import-Module (Join-Path $PSScriptRoot '..\..\src\BcDockyard\BcDockyard.psd1') -Force
}

function Remove-BcDockyardForTest {
    Get-Module BcDockyard | Remove-Module -Force
    foreach ($name in 'Get-BcContainers', 'Get-BcContainerAppInfo', 'Remove-BcContainerSession', 'Get-BcContainerServerConfiguration',
        'Invoke-ScriptInBcContainer', 'Get-BcContainerIpAddress', 'Restart-BcContainer', 'Stop-BcContainer',
        'UnInstall-BcContainerApp', 'UnPublish-BcContainerApp', 'Publish-BcContainerApp', 'Sort-AppFilesByDependencies', 'Get-AppJsonFromAppFile') {
        Remove-Item -Path "Function:\$name" -ErrorAction SilentlyContinue
    }
}

# --- Fake docker -------------------------------------------------------------------------------
# A real docker.cmd on PATH (the module calls plain "docker"), so native-command behaviour is exercised
# for real, including stderr handling and exit codes. Scenario files in a temp folder, per sub-command:
#   <sub>.out  -> written to stdout        <sub>.err -> written to stderr        <sub>.code -> exit code
# Every call's arguments are appended to calls.log.

function Initialize-FakeDocker {
    $dir = Join-Path ([System.IO.Path]::GetTempPath()) ('bcdockyard-fakedocker-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir | Out-Null
    $lines = @(
        '@echo off'
        'setlocal EnableDelayedExpansion'
        'set "ARGS=%*"'
        '>>"%FAKE_DOCKER_DIR%\calls.log" echo !ARGS!'
        'set "SUB=%~1"'
        'if exist "%FAKE_DOCKER_DIR%\%SUB%.out" type "%FAKE_DOCKER_DIR%\%SUB%.out"'
        'if exist "%FAKE_DOCKER_DIR%\%SUB%.err" type "%FAKE_DOCKER_DIR%\%SUB%.err" 1>&2'
        'set "RC=0"'
        'if exist "%FAKE_DOCKER_DIR%\%SUB%.code" set /p RC=<"%FAKE_DOCKER_DIR%\%SUB%.code"'
        'exit /b !RC!'
    )
    [System.IO.File]::WriteAllText((Join-Path $dir 'docker.cmd'), ($lines -join "`r`n") + "`r`n", [System.Text.Encoding]::ASCII)
    # State lives in environment variables only (no dependence on Pester's script scoping).
    $env:FAKE_DOCKER_OLDPATH = $env:PATH
    $env:FAKE_DOCKER_DIR = $dir
    $env:PATH = "$dir;$env:PATH"
}

function Set-FakeDocker {
    param(
        [Parameter(Mandatory)][string] $Sub,
        [string[]] $Out,
        [string[]] $Err,
        [int] $Code = 0
    )
    $ascii = [System.Text.Encoding]::ASCII
    $base = Join-Path $env:FAKE_DOCKER_DIR $Sub
    foreach ($ext in 'out', 'err', 'code') { Remove-Item -Path "$base.$ext" -ErrorAction SilentlyContinue }
    if ($PSBoundParameters.ContainsKey('Out')) { [System.IO.File]::WriteAllText("$base.out", ($Out -join "`r`n") + "`r`n", $ascii) }
    if ($PSBoundParameters.ContainsKey('Err')) { [System.IO.File]::WriteAllText("$base.err", ($Err -join "`r`n") + "`r`n", $ascii) }
    if ($Code -ne 0) { [System.IO.File]::WriteAllText("$base.code", "$Code`r`n", $ascii) }
}

function Get-FakeDockerCall {
    $log = Join-Path $env:FAKE_DOCKER_DIR 'calls.log'
    if (-not (Test-Path $log)) { return , @() }
    , @(Get-Content -Path $log | Where-Object { $_ })
}

function Clear-FakeDockerCall {
    Remove-Item -Path (Join-Path $env:FAKE_DOCKER_DIR 'calls.log') -ErrorAction SilentlyContinue
}

function Remove-FakeDocker {
    if ($env:FAKE_DOCKER_OLDPATH) { $env:PATH = $env:FAKE_DOCKER_OLDPATH }
    if ($env:FAKE_DOCKER_DIR -and (Test-Path $env:FAKE_DOCKER_DIR)) { Remove-Item -Path $env:FAKE_DOCKER_DIR -Recurse -Force -ErrorAction SilentlyContinue }
    Remove-Item Env:\FAKE_DOCKER_DIR -ErrorAction SilentlyContinue
    Remove-Item Env:\FAKE_DOCKER_OLDPATH -ErrorAction SilentlyContinue
}

# --- Static analysis helpers ---------------------------------------------------------------------

# Common parameters (and their usual aliases). None of them may ever be passed to a BcContainerHelper command:
# several of its functions are not advanced functions and reject them; the module stays uniform and never uses any.
$script:CommonParameterName = @(
    'Verbose', 'Debug', 'ErrorAction', 'WarningAction', 'InformationAction', 'ProgressAction',
    'ErrorVariable', 'WarningVariable', 'InformationVariable', 'OutVariable', 'OutBuffer', 'PipelineVariable',
    'WhatIf', 'Confirm', 'vb', 'db', 'ea', 'wa', 'ia', 'ev', 'wv', 'iv', 'ov', 'ob', 'pv', 'infa'
)

function Get-BcDockyardCommandUse {
    <#
    .SYNOPSIS
        Every static command invocation in the given files (or text): { Name; Parameters; Line; File }.
    #>
    param(
        [string[]] $Path,
        [string] $Text
    )

    $asts = New-Object System.Collections.Generic.List[object]
    foreach ($file in $Path) {
        $tokens = $null; $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($file, [ref] $tokens, [ref] $errors)
        $asts.Add(@{ Ast = $ast; File = $file })
    }
    if ($Text) {
        $tokens = $null; $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseInput($Text, [ref] $tokens, [ref] $errors)
        $asts.Add(@{ Ast = $ast; File = '<text>' })
    }

    $uses = New-Object System.Collections.Generic.List[object]
    foreach ($entry in $asts) {
        $commands = $entry.Ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] }, $true)
        foreach ($command in $commands) {
            $name = $command.GetCommandName()
            if (-not $name) { continue }
            $parameters = @($command.CommandElements |
                    Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] } |
                    ForEach-Object { $_.ParameterName })
            $uses.Add([pscustomobject]@{ Name = $name; Parameters = $parameters; Line = $command.Extent.StartLineNumber; File = $entry.File })
        }
    }
    , $uses.ToArray()
}

function Get-BcDockyardModuleFile {
    Get-ChildItem -Path (Join-Path $PSScriptRoot '..\..\src\BcDockyard') -Recurse -File -Include *.ps1, *.psm1 |
        Where-Object { $_.Name -ne 'Invoke-BcDockyardOperation.ps1' } |
        ForEach-Object { $_.FullName }
}

function Get-BcDockyardStubName {
    # Names of the functions defined in the stubs file.
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'BcContainerHelperStubs.ps1'), [ref] $tokens, [ref] $errors)
    $defs = $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)
    , @($defs | ForEach-Object { $_.Name -replace '^global:', '' })
}

function Edit-PlanJson {
    # Round-trips plan JSON through objects so a test can tamper with single fields.
    param(
        [Parameter(Mandatory)][string] $Json,
        [Parameter(Mandatory)][scriptblock] $Edit
    )
    $o = $Json | ConvertFrom-Json
    & $Edit $o
    ConvertTo-Json -InputObject $o -Depth 8
}

$script:ZeroFingerprint = ('0' * 64)

function New-TestJunction {
    # Creates a directory junction; returns $false when that is not possible on this machine.
    param([string] $Link, [string] $Target)
    $null = cmd.exe /c "mklink /J `"$Link`" `"$Target`"" 2>&1
    Test-Path -LiteralPath $Link
}
