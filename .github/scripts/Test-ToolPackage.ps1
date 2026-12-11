# Verifies the packed tool: package types, tool command, MCP metadata, licence, README and the ps\ module folder
# for every target framework. Run after: dotnet pack src/BcDockyard.Mcp -c Release -o <PackageDir>
[CmdletBinding()]
param([Parameter(Mandatory)][string] $PackageDir)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$nupkgs = @(Get-ChildItem -Path $PackageDir -Filter 'BcDockyard.Mcp.*.nupkg' | Where-Object { $_.Name -notlike '*.symbols.nupkg' })
if ($nupkgs.Count -ne 1) { throw "Expected exactly one BcDockyard.Mcp nupkg in $PackageDir, found $($nupkgs.Count): $($nupkgs.Name -join ', ')" }

$zip = [System.IO.Compression.ZipFile]::OpenRead($nupkgs[0].FullName)
try {
    $names = @($zip.Entries | ForEach-Object { $_.FullName })
    Write-Host "Package: $($nupkgs[0].Name)"
    $names | ForEach-Object { Write-Host "  $_" }

    function Read-Entry([string] $Name) {
        $entry = $zip.Entries | Where-Object { $_.FullName -eq $Name } | Select-Object -First 1
        if (-not $entry) { throw "Missing package entry: $Name" }
        $reader = New-Object System.IO.StreamReader($entry.Open())
        try { $reader.ReadToEnd() } finally { $reader.Dispose() }
    }

    $failures = New-Object System.Collections.Generic.List[string]

    # nuspec: package types and version
    $nuspecName = $names | Where-Object { $_ -like '*.nuspec' } | Select-Object -First 1
    [xml] $nuspec = Read-Entry $nuspecName
    $types = @($nuspec.package.metadata.packageTypes.packageType | ForEach-Object { $_.name })
    foreach ($required in 'DotnetTool', 'McpServer') {
        if ($types -notcontains $required) { $failures.Add("Package type '$required' missing (found: $($types -join ', '))") }
    }
    $version = $nuspec.package.metadata.version

    # MCP metadata: present and consistent with the package
    $server = Read-Entry '.mcp/server.json' | ConvertFrom-Json
    if ($server.version -ne $version) { $failures.Add(".mcp/server.json version '$($server.version)' differs from package version '$version'") }
    $nuget = $server.packages | Where-Object { $_.registryType -eq 'nuget' } | Select-Object -First 1
    if (-not $nuget) { $failures.Add('.mcp/server.json has no nuget package entry') }
    elseif ($nuget.identifier -ne $nuspec.package.metadata.id) { $failures.Add(".mcp/server.json identifier '$($nuget.identifier)' differs from package id") }
    elseif ($nuget.version -ne $version) { $failures.Add(".mcp/server.json package version '$($nuget.version)' differs from package version '$version'") }
    if ($nuget -and $nuget.transport.type -ne 'stdio') { $failures.Add('.mcp/server.json transport is not stdio') }

    if ($names -notcontains 'README.md') { $failures.Add('README.md missing') }
    $license = $nuspec.package.metadata.license
    if (-not $license -or $license.type -ne 'expression' -or $license.'#text' -ne 'MIT') { $failures.Add('Package licence is not the MIT expression') }

    # tool layout per target framework
    foreach ($tfm in 'net10.0') {
        $prefix = "tools/$tfm/any/"
        if ($names -notcontains "${prefix}DotnetToolSettings.xml") { $failures.Add("${prefix}DotnetToolSettings.xml missing"); continue }
        [xml] $settings = Read-Entry "${prefix}DotnetToolSettings.xml"
        $command = $settings.DotNetCliTool.Commands.Command
        if ($command.Name -ne 'bc-dockyard') { $failures.Add("[$tfm] tool command is '$($command.Name)', expected 'bc-dockyard'") }
        if ($names -notcontains "${prefix}skills/bc-dockyard/SKILL.md") { $failures.Add("[$tfm] skills/bc-dockyard/SKILL.md missing") }
        foreach ($f in 'BcDockyard.psd1', 'BcDockyard.psm1', 'Invoke-BcDockyardOperation.ps1') {
            if ($names -notcontains "${prefix}ps/$f") { $failures.Add("[$tfm] ps/$f missing") }
        }
    }

    # Test hooks (D60): the BCDOCKYARD_TESTONLY_* variables must not exist in a shipped build. They are compile-time constants, so the
    # names would sit in the DLL's string heap (UTF-16 in C# metadata); ASCII is checked as well.
    foreach ($tfm in 'net10.0') {
        $dll = $zip.Entries | Where-Object { $_.FullName -eq "tools/$tfm/any/BcDockyard.Mcp.dll" } | Select-Object -First 1
        if (-not $dll) { $failures.Add("[$tfm] BcDockyard.Mcp.dll missing"); continue }
        $stream = $dll.Open()
        $memory = New-Object System.IO.MemoryStream
        try { $stream.CopyTo($memory) } finally { $stream.Dispose() }
        $bytes = $memory.ToArray()
        foreach ($encoding in [System.Text.Encoding]::Unicode, [System.Text.Encoding]::ASCII) {
            if ($encoding.GetString($bytes).Contains('BCDOCKYARD_TESTONLY_')) {
                $failures.Add("[$tfm] BcDockyard.Mcp.dll contains a BCDOCKYARD_TESTONLY_ name: it was built with BcDockyardTestHooks (it must be built without it for packing).")
                break
            }
        }
    }

    foreach ($f in $failures) { Write-Host "::error::$f" }
    if ($failures.Count -gt 0) { exit 1 }
    Write-Host 'Tool package verified.'
}
finally {
    $zip.Dispose()
}
