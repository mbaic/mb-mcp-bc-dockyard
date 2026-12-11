# Builds the release assets into -OutDir: the .nupkg, the self-contained win-x64 zip, a CycloneDX SBOM
# and SHA256SUMS.txt. Used by .github/workflows/release.yml (docs/requirements.md section 5.7).
# Fails if -Version does not match the csproj and .mcp/server.json versions.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Version,
    [Parameter(Mandatory)][string] $OutDir
)

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$project = Join-Path $repo 'src\BcDockyard.Mcp\BcDockyard.Mcp.csproj'
$serverJson = Join-Path $repo 'src\BcDockyard.Mcp\.mcp\server.json'

function Invoke-Native([string] $What, [scriptblock] $Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit code $LASTEXITCODE)." }
}

# 1. Versions must agree: tag, csproj, server.json
$csprojVersion = ([xml](Get-Content -Raw $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$serverVersion = (Get-Content -Raw $serverJson | ConvertFrom-Json).version
if ($csprojVersion -ne $Version) { throw "Version '$Version' does not match the csproj version '$csprojVersion'." }
if ($serverVersion -ne $Version) { throw "Version '$Version' does not match .mcp/server.json version '$serverVersion'." }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
if (Get-ChildItem $OutDir -Force) { throw "Output folder '$OutDir' must be empty." }

# 2. Tool package (framework-dependent, net10.0)
Invoke-Native 'dotnet pack' { dotnet pack $project -c Release --no-restore -o $OutDir }
& (Join-Path $PSScriptRoot 'Test-ToolPackage.ps1') -PackageDir $OutDir

# 3. Self-contained zip (fallback when no .NET SDK is installed)
$publish = Join-Path ([IO.Path]::GetTempPath()) ("bcd-publish-" + [guid]::NewGuid().ToString('N'))
Invoke-Native 'dotnet publish' { dotnet publish $project -c Release -f net10.0 -r win-x64 --self-contained true --no-restore -o $publish }
foreach ($f in 'BcDockyard.Mcp.exe', 'ps\BcDockyard.psd1', 'ps\Invoke-BcDockyardOperation.ps1') {
    if (-not (Test-Path (Join-Path $publish $f))) { throw "Publish output is missing $f." }
}
# The Agent Skill ships next to the executable (copy to ~/.copilot/skills/bc-dockyard, see README)
$skillSource = Join-Path $repo 'skills\bc-dockyard'
if (-not (Test-Path (Join-Path $skillSource 'SKILL.md'))) { throw 'skills\bc-dockyard\SKILL.md is missing.' }
Copy-Item $skillSource (Join-Path $publish 'skills\bc-dockyard') -Recurse
Copy-Item (Join-Path $repo 'LICENSE') (Join-Path $publish 'LICENSE')
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath (Join-Path $OutDir 'bc-dockyard-win-x64.zip') -CompressionLevel Optimal
Remove-Item $publish -Recurse -Force

# 4. SBOM: CycloneDX .NET tool from the nupkg pinned and hash-verified in pins.psd1
$pin = (Import-PowerShellDataFile (Join-Path $PSScriptRoot '..\pins.psd1')).CycloneDX
$tools = Join-Path ([IO.Path]::GetTempPath()) ("bcd-cdx-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tools | Out-Null
$nupkg = Join-Path $tools $pin.Asset
Invoke-WebRequest -Uri $pin.Url -OutFile $nupkg -UseBasicParsing
$actual = (Get-FileHash $nupkg -Algorithm SHA256).Hash
if ($actual -ine $pin.Sha256) { throw "CycloneDX package hash mismatch: expected $($pin.Sha256), got $actual." }
# Only the verified local folder is a package source: --add-source would still consult nuget.org, which could serve
# different bytes for the same id and version than the ones just verified.
$nugetConfig = Join-Path $tools 'nuget.config'
Set-Content -Path $nugetConfig -Encoding UTF8 -Value @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="verified" value="$tools" />
  </packageSources>
</configuration>
"@
Invoke-Native 'dotnet tool install' { dotnet tool install CycloneDX --version $pin.Version --configfile $nugetConfig --tool-path (Join-Path $tools 'bin') }
Invoke-Native 'CycloneDX' {
    & (Join-Path $tools 'bin\dotnet-CycloneDX.exe') $project -o $OutDir -fn 'bc-dockyard.cdx.json' -F Json -sn 'BcDockyard.Mcp' -sv $Version -t
}
Remove-Item $tools -Recurse -Force

# 5. Checksums (SHA-256) of everything above
$lines = Get-ChildItem $OutDir -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Name | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
}
[IO.File]::WriteAllText((Join-Path $OutDir 'SHA256SUMS.txt'), (($lines -join "`n") + "`n"), (New-Object Text.UTF8Encoding($false)))
Get-Content (Join-Path $OutDir 'SHA256SUMS.txt')
